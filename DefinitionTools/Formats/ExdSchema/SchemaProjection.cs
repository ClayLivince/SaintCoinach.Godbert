using System.Text.RegularExpressions;
using SaintCoinach.Schema.Layout;
using SaintCoinach.Schema.Model;

namespace SaintCoinach.Schema.Formats.ExdSchema;

/// <summary>Project logical paths onto legal YAML identifiers in offset order.</summary>
public static class SchemaProjection
{
    private static readonly Regex Identifier = new(@"^[A-Za-z0-9_]+$");
    private static readonly Regex First = new(@"^([A-Za-z0-9_]+)\[0\](?:\.([A-Za-z0-9_]+))?$");

    public static SchemaSheet Build(
        FlatSheet flat,
        SheetLayout layout,
        SheetVersion version,
        Action<string>? warn = null
    )
    {
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        var columns = ExportNames.ExdSchema(flat, layout);
        var members = version
            .FlatElements()
            .GroupBy(e => e.Column)
            .ToDictionary(g => g.Key, g => g.First().Field);
        foreach (var col in layout.OffsetOrder)
            if (flat[col]?.Name is { } original)
                names[original] = columns[col];
        var sheet = new SchemaSheet
        {
            Name = flat.Sheet,
            DisplayField = flat.DefaultColumn == null ? null : names.GetValueOrDefault(flat.DefaultColumn),
        };
        foreach (var col in layout.OffsetOrder)
        {
            var f = flat[col];
            var c = f?.Converter ?? ConverterInfo.None;
            var member = members.GetValueOrDefault(col);
            var notes = version
                .GroupChain(member?.Group)
                .Select(g => g.Comment)
                .Append(member?.ExdComment ?? f?.Comment)
                .Where(s => !string.IsNullOrWhiteSpace(s));
            var note = string.Join("\n", notes);
            var field = new SchemaField { Name = columns[col], Comment = note.Length == 0 ? null : note };
            switch (c.Kind)
            {
                case ConverterKind.None:
                    break;
                case ConverterKind.Icon:
                    field.Type = "icon";
                    break;
                case ConverterKind.Color:
                    field.Type = "color";
                    break;
                case ConverterKind.ModelId:
                    field.Type = "modelId";
                    break;
                case ConverterKind.Link when c.Targets.Count > 0:
                    field.Type = "link";
                    field.Targets = [.. c.Targets];
                    break;
                case ConverterKind.Conditional
                    when c.SwitchColumn != null
                        && names.ContainsKey(c.SwitchColumn)
                        && c.Cases.All(k => k.Value >= 0 && k.KeyColumn == null && k.ProjectColumn == null)
                        && c.Cases.DistinctBy(k => k.Value).Count() == c.Cases.Count:
                    field.Type = "link";
                    field.Condition = new SchemaCondition
                    {
                        Switch = names[c.SwitchColumn],
                        Cases = c.Cases.ToDictionary(k => k.Value, k => k.Targets.ToList()),
                    };
                    break;
                default:
                    warn?.Invoke($"{flat.Sheet} #{col}: {c} exported as scalar.");
                    break;
            }
            sheet.Fields.Add(field);
        }
        SchemaProjection.Normalize(sheet);
        return sheet;
    }

    private static void Normalize(SchemaSheet sheet)
    {
        var fields = sheet.Fields;
        var pinned = fields.Where(f => f.Condition != null).Select(f => f.Condition!.Switch).ToHashSet();
        if (sheet.DisplayField != null)
            pinned.Add(sheet.DisplayField);
        var names = new Dictionary<string, string>();
        var used = fields.Select(f => f.Name!).Where(n => Identifier.IsMatch(n)).ToHashSet();
        string Unique(string stem)
        {
            var name = stem;
            for (int i = 2; !used.Add(name); i++)
                name = stem + "_" + i;
            return name;
        }
        var output = new List<SchemaField>();
        var relations = new Dictionary<(string Name, int Count), List<string>>();
        for (int i = 0; i < fields.Count; )
        {
            var field = fields[i];
            var path = field.Name!;
            var match = First.Match(path);
            if (match.Success)
            {
                var root = match.Groups[1].Value;
                var block = fields
                    .Skip(i)
                    .TakeWhile(f =>
                        First.Match(f.Name!) is { Success: true } m
                        && m.Groups[1].Value == root
                        && !pinned.Contains(f.Name!)
                    )
                    .ToList();
                int count = 1;
                bool Matches(int index)
                {
                    if (block.Count == 0 || i + (index + 1) * block.Count > fields.Count)
                        return false;
                    for (int j = 0; j < block.Count; j++)
                    {
                        var a = block[j];
                        var b = fields[i + index * block.Count + j];
                        if (
                            a.Name!.Replace("[0]", $"[{index}]") != b.Name
                            || pinned.Contains(b.Name!)
                            || a.Type != b.Type
                            || a.Comment != b.Comment
                            || a.Condition != null
                            || !(a.Targets ?? []).SequenceEqual(b.Targets ?? [])
                        )
                            return false;
                    }
                    return true;
                }
                while (Matches(count))
                    count++;
                if (count > 1 && (block.Count == 1 || block.All(f => f.Name!.Contains('.'))))
                {
                    var member = match.Groups[2].Value;
                    var parallel = block.Count == 1 && member.Length > 0;
                    var name = Unique(parallel ? root + "_" + member : root);
                    if (parallel)
                    {
                        if (!relations.TryGetValue((root, count), out var list))
                            relations[(root, count)] = list = [];
                        list.Add(name);
                    }
                    foreach (var child in block)
                        child.Name = block.Count == 1 ? null : First.Match(child.Name!).Groups[2].Value;
                    var array = new SchemaField
                    {
                        Type = "array",
                        Count = count,
                        Name = name,
                        Fields = block,
                    };
                    if (parallel || name != root)
                        array.Comment = "v2: " + path.Replace("[0]", "[i]");
                    output.Add(array);
                    i += block.Count * count;
                    continue;
                }
            }
            if (!Identifier.IsMatch(path))
            {
                field.Name = Unique(Regex.Replace(path, @"[^a-zA-Z0-9_]+", "_"));
                field.Comment = "v2: " + path + (field.Comment == null ? "" : "\n" + field.Comment);
            }
            names[path] = field.Name!;
            output.Add(field);
            i++;
        }
        foreach (var pair in relations.Where(p => p.Value.Count >= 2))
            (sheet.Relations ??= [])[Unique(pair.Key.Name)] = pair.Value;
        sheet.Fields = output;
        if (sheet.DisplayField != null)
            sheet.DisplayField = names[sheet.DisplayField];
        foreach (var f in output)
            if (f.Condition != null)
                f.Condition.Switch = names[f.Condition.Switch];
    }
}
