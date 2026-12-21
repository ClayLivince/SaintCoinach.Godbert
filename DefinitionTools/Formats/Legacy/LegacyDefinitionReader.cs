using System.Text.Json;
using System.Text.Json.Nodes;
using SaintCoinach.Schema.Model;

namespace SaintCoinach.Schema.Formats.Legacy;

/// <summary>
/// Reads SaintCoinach's original JSON sheet definitions (Definitions/*.json) into <see cref="FlatSheet"/>.
/// Naming follows SC exactly: a repeat appends "[n]" to whatever its inner definition produces,
/// a group concatenates its members.
/// </summary>
public static class LegacyDefinitionReader
{
    private static readonly JsonDocumentOptions JsonOptions = new()
    {
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip,
    };

    public static Dictionary<string, FlatSheet> ReadDirectory(string directory)
    {
        var result = new Dictionary<string, FlatSheet>(StringComparer.Ordinal);
        foreach (var file in Directory.EnumerateFiles(directory, "*.json"))
        {
            var sheet = ReadFile(file);
            result[sheet.Sheet] = sheet;
        }
        return result;
    }

    public static FlatSheet ReadFile(string path)
    {
        var text = File.ReadAllText(path);
        var root = JsonNode.Parse(text, documentOptions: JsonOptions)!.AsObject();
        return Read(root, $"legacy:{Path.GetFileName(path)}");
    }

    public static FlatSheet Read(JsonObject root, string source)
    {
        var fields = new Dictionary<int, FlatField>();
        var warnings = new List<string>();
        var maxColumn = -1;
        foreach (var def in root["definitions"]?.AsArray() ?? [])
        {
            var obj = def!.AsObject();
            var start = (int?)obj["index"] ?? 0;
            var length = Length(obj);
            for (var i = 0; i < length; i++)
            {
                var (name, conv) = NameAt(obj, i, warnings);
                var column = start + i;
                if (
                    !fields.TryAdd(
                        column,
                        new FlatField(column, name, conv) { Comment = (string?)obj["comment"] }
                    )
                )
                    warnings.Add($"column {column} defined more than once");
                maxColumn = Math.Max(maxColumn, column);
            }
        }
        return new FlatSheet
        {
            Sheet = (string)root["sheet"]!,
            Source = source,
            IsGenericReferenceTarget = (bool?)root["isGenericReferenceTarget"] ?? false,
            DefaultColumn = (string?)root["defaultColumn"],
            DefinedColumnCount = maxColumn + 1,
            Fields = fields,
            Warnings = warnings,
        };
    }

    private static int Length(JsonObject def) =>
        (string?)def["type"] switch
        {
            "repeat" => (int)def["count"]! * Length(def["definition"]!.AsObject()),
            "group" => def["members"]!.AsArray().Sum(m => Length(m!.AsObject())),
            _ => 1,
        };

    private static (string? Name, ConverterInfo Converter) NameAt(
        JsonObject def,
        int index,
        List<string> warnings
    )
    {
        switch ((string?)def["type"])
        {
            case "repeat":
            {
                var inner = def["definition"]!.AsObject();
                var innerLength = Length(inner);
                var (name, conv) = NameAt(inner, index % innerLength, warnings);
                return ($"{name}[{index / innerLength}]", conv);
            }
            case "group":
                foreach (var m in def["members"]!.AsArray())
                {
                    var member = m!.AsObject();
                    var len = Length(member);
                    if (index < len)
                        return NameAt(member, index, warnings);
                    index -= len;
                }
                throw new InvalidOperationException("Group index out of range.");
            default:
                return ((string?)def["name"], ReadConverter(def["converter"] as JsonObject, warnings));
        }
    }

    private static ConverterInfo ReadConverter(JsonObject? c, List<string> warnings)
    {
        if (c == null)
            return ConverterInfo.None;
        var type = (string?)c["type"];
        switch (type)
        {
            case "link":
                return new ConverterInfo { Kind = ConverterKind.Link, Targets = [(string)c["target"]!] };
            case "multiref":
                return new ConverterInfo
                {
                    Kind = ConverterKind.Link,
                    Targets = c["targets"]!.AsArray().Select(t => (string)t!).ToArray(),
                };
            case "icon":
                return new ConverterInfo { Kind = ConverterKind.Icon };
            case "quad":
                return new ConverterInfo { Kind = ConverterKind.Quad };
            case "color":
                return new ConverterInfo { Kind = ConverterKind.Color };
            case "generic":
                return new ConverterInfo { Kind = ConverterKind.Generic };
            case "tomestone":
                return new ConverterInfo { Kind = ConverterKind.Tomestone };
            case "complexlink":
            {
                string? switchColumn = null;
                var cases = new List<ConditionalCase>();
                foreach (var l in c["links"]!.AsArray())
                {
                    var link = l!.AsObject();
                    var targets =
                        link["sheet"] != null
                            ? [(string)link["sheet"]!]
                            : link["sheets"]!.AsArray().Select(t => (string)t!).ToArray();
                    var value = -1; // no "when": unconditional fallback
                    if (link["when"] is JsonObject when)
                    {
                        switchColumn ??= (string?)when["key"];
                        value = (int)when["value"]!;
                    }
                    cases.Add(
                        new ConditionalCase(value, targets, (string?)link["key"], (string?)link["project"])
                    );
                }
                return new ConverterInfo
                {
                    Kind = ConverterKind.Conditional,
                    SwitchColumn = switchColumn,
                    Cases = cases,
                };
            }
            default:
                warnings.Add($"unknown converter type '{type}'");
                return ConverterInfo.None;
        }
    }
}
