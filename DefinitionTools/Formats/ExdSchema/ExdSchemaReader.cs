using SaintCoinach.Schema.Layout;
using SaintCoinach.Schema.Model;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace SaintCoinach.Schema.Formats.ExdSchema;

/// <summary>EXDSchema YAML object model (https://github.com/xivdev/EXDSchema, schema.json).</summary>
public sealed class SchemaSheet
{
    public string Name { get; set; } = "";
    public string? DisplayField { get; set; }
    public List<SchemaField> Fields { get; set; } = [];
    public Dictionary<string, List<string>>? Relations { get; set; }
}

public sealed class SchemaField
{
    public string? Name { get; set; }
    public string? Comment { get; set; }
    public string Type { get; set; } = "scalar";
    public int? Count { get; set; }
    public List<SchemaField>? Fields { get; set; }
    public SchemaCondition? Condition { get; set; }
    public List<string>? Targets { get; set; }
    public Dictionary<string, List<string>>? Relations { get; set; }
}

public sealed class SchemaCondition
{
    public string Switch { get; set; } = "";
    public Dictionary<int, List<string>> Cases { get; set; } = [];
}

/// <summary>
/// Reads EXDSchema sheets and flattens them onto EXH columns. EXDSchema lists fields in byte-offset
/// order, so the n-th flattened field belongs to column <see cref="SheetLayout.OffsetOrder"/>[n].
/// Names follow the usual flattening: "Parent[i].Child", and "Parent[i]" for unnamed elements.
/// </summary>
public static class ExdSchemaReader
{
    private static readonly IDeserializer Deserializer = new DeserializerBuilder()
        .WithNamingConvention(CamelCaseNamingConvention.Instance)
        // Upstream files occasionally carry keys outside schema.json (e.g. a stray "displayName").
        .IgnoreUnmatchedProperties()
        .Build();

    public static SchemaSheet Parse(string yaml) => Deserializer.Deserialize<SchemaSheet>(yaml);

    public static SchemaSheet ReadFile(string path)
    {
        using var reader = File.OpenText(path);
        return Deserializer.Deserialize<SchemaSheet>(reader);
    }

    public static Dictionary<string, SchemaSheet> ReadDirectory(string directory)
    {
        var result = new Dictionary<string, SchemaSheet>(StringComparer.Ordinal);
        foreach (var file in Directory.EnumerateFiles(directory, "*.yml"))
        {
            var sheet = ReadFile(file);
            result[sheet.Name] = sheet;
        }
        return result;
    }

    /// <summary>Flattened fields in schema (offset) order.</summary>
    public static List<(string? Name, ConverterInfo Converter, string? Comment)> Flatten(SchemaSheet sheet)
    {
        var list = new List<(string?, ConverterInfo, string?)>();
        foreach (var f in sheet.Fields)
            Emit(list, f, null);
        return list;
    }

    public static FlatSheet ToFlat(SchemaSheet sheet, SheetLayout layout, string source)
    {
        var flat = Flatten(sheet);
        var warnings = new List<string>();
        var fields = new Dictionary<int, FlatField>();
        if (flat.Count != layout.Columns.Count)
            warnings.Add(
                $"schema has {flat.Count} fields, client has {layout.Columns.Count} columns; fields not mapped"
            );
        else
        {
            for (var pos = 0; pos < flat.Count; pos++)
            {
                var column = layout.OffsetOrder[pos];
                var (name, conv, comment) = flat[pos];
                fields[column] = new FlatField(column, name, conv) { Comment = comment };
            }
        }
        return new FlatSheet
        {
            Sheet = sheet.Name,
            Source = source,
            DefaultColumn = sheet.DisplayField,
            DefinedColumnCount = flat.Count,
            Fields = fields,
            Warnings = warnings,
        };
    }

    private static void Emit(
        List<(string?, ConverterInfo, string?)> list,
        SchemaField field,
        string? prefix,
        string? inherited = null
    )
    {
        string Join(string? name) =>
            prefix == null ? name ?? ""
            : string.IsNullOrEmpty(name) ? prefix
            : $"{prefix}.{name}";

        var comment = field.Comment ?? inherited;
        if (field.Type != "array")
        {
            list.Add((NullIfEmpty(Join(field.Name)), Converter(field), comment));
            return;
        }
        var count = field.Count ?? throw new InvalidDataException($"Array '{field.Name}' has no count.");
        for (var i = 0; i < count; i++)
        {
            var element = Join($"{field.Name}[{i}]");
            if (field.Fields == null || field.Fields.Count == 0)
                list.Add((element, ConverterInfo.None, comment));
            else
                foreach (var sub in field.Fields)
                    Emit(list, sub, element, comment);
        }
    }

    private static string? NullIfEmpty(string s) => s.Length == 0 ? null : s;

    private static ConverterInfo Converter(SchemaField f) =>
        f.Type switch
        {
            "link" when f.Condition != null => new ConverterInfo
            {
                Kind = ConverterKind.Conditional,
                SwitchColumn = f.Condition.Switch,
                Cases = f.Condition.Cases.Select(c => new ConditionalCase(c.Key, c.Value)).ToArray(),
            },
            "link" => new ConverterInfo { Kind = ConverterKind.Link, Targets = f.Targets ?? [] },
            "icon" => new ConverterInfo { Kind = ConverterKind.Icon },
            "color" => new ConverterInfo { Kind = ConverterKind.Color },
            "modelId" => new ConverterInfo { Kind = ConverterKind.ModelId },
            _ => ConverterInfo.None,
        };
}
