using System.Globalization;
using SaintCoinach.Schema.Model;

namespace SaintCoinach.Schema.Editing;

/// <summary>
/// Text form of a converter, the same as <see cref="ConverterInfo.ToString"/> prints:
/// <c>link(Item)</c>, <c>link(EObjName/ENpcResident)</c>, <c>icon</c>, <c>color</c>, <c>modelid</c>,
/// <c>generic</c>, <c>tomestone</c>, and
/// <c>cond(Type:1=Item;2=Action,key=Id,project=Name;-1=Fallback)</c>. Empty text means no converter.
/// </summary>
public static class ConverterText
{
    public const string Help =
        "link(Sheet) · link(A/B) · icon · color · modelid · quad · byte4 · generic · tomestone · "
        + "cond(Switch:1=A;2=B/C,key=Col,project=Col;-1=Fallback) · empty = none";

    public static bool TryParse(string? text, out ConverterInfo converter, out string? error)
    {
        converter = ConverterInfo.None;
        error = null;
        var t = (text ?? "").Trim();
        if (t.Length == 0 || t.Equals("none", StringComparison.OrdinalIgnoreCase))
            return true;
        switch (t.ToLowerInvariant())
        {
            case "icon":
                converter = new ConverterInfo { Kind = ConverterKind.Icon };
                return true;
            case "quad":
                converter = new ConverterInfo { Kind = ConverterKind.Quad };
                return true;
            case "byte4":
                converter = new ConverterInfo { Kind = ConverterKind.Byte4 };
                return true;
            case "color":
                converter = new ConverterInfo { Kind = ConverterKind.Color };
                return true;
            case "modelid":
                converter = new ConverterInfo { Kind = ConverterKind.ModelId };
                return true;
            case "generic":
                converter = new ConverterInfo { Kind = ConverterKind.Generic };
                return true;
            case "tomestone":
                converter = new ConverterInfo { Kind = ConverterKind.Tomestone };
                return true;
        }
        var open = t.IndexOf('(');
        if (open < 0 || !t.EndsWith(')'))
        {
            error = $"Not a converter: '{t}'. Use {Help}";
            return false;
        }
        var kind = t[..open].Trim().ToLowerInvariant();
        var body = t[(open + 1)..^1].Trim();
        if (kind == "link")
        {
            var targets = SplitTargets(body);
            if (targets.Length == 0)
            {
                error = "link() needs at least one sheet";
                return false;
            }
            converter = new ConverterInfo { Kind = ConverterKind.Link, Targets = targets };
            return true;
        }
        if (kind == "cond")
        {
            var colon = body.IndexOf(':');
            if (colon < 0)
            {
                error = "cond needs 'Switch:' before its cases";
                return false;
            }
            var cases = new List<ConditionalCase>();
            foreach (
                var part in body[(colon + 1)..]
                    .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            )
            {
                var eq = part.IndexOf('=');
                if (
                    eq <= 0
                    || !int.TryParse(
                        part[..eq],
                        NumberStyles.Integer,
                        CultureInfo.InvariantCulture,
                        out var value
                    )
                )
                {
                    error = $"cond case '{part}' should look like 1=Sheet";
                    return false;
                }
                var items = part[(eq + 1)..].Split(',', StringSplitOptions.TrimEntries);
                string? key = null,
                    project = null;
                foreach (var extra in items.Skip(1))
                {
                    if (extra.StartsWith("key=", StringComparison.Ordinal))
                        key = extra[4..];
                    else if (extra.StartsWith("project=", StringComparison.Ordinal))
                        project = extra[8..];
                    else
                    {
                        error = $"unknown option '{extra}' in cond case";
                        return false;
                    }
                }
                var targets = SplitTargets(items[0]);
                if (targets.Length == 0)
                {
                    error = $"cond case {value} has no sheet";
                    return false;
                }
                cases.Add(new ConditionalCase(value, targets, key, project));
            }
            if (cases.Count == 0)
            {
                error = "cond needs at least one case";
                return false;
            }
            var keyName = body[..colon].Trim();
            if (keyName.Length == 0 && cases.Any(c => c.Value != -1))
            {
                error = "A conditional case needs a switch column.";
                return false;
            }
            converter = new ConverterInfo
            {
                Kind = ConverterKind.Conditional,
                SwitchColumn = keyName.Length == 0 ? null : keyName,
                Cases = cases,
            };
            return true;
        }
        error = $"Unknown converter '{kind}'. Use {Help}";
        return false;
    }

    /// <summary>
    /// Plain-language description, one line per case: "→ Item", or for a conditional link
    /// "By Type (column 3):" then "  1 → Item", "  other → Fallback". <paramref name="switchLabel"/>
    /// names the switch column as the caller can best describe it.
    /// </summary>
    public static string Describe(ConverterInfo converter, string? switchLabel = null)
    {
        switch (converter.Kind)
        {
            case ConverterKind.None:
                return "(none)";
            case ConverterKind.Link:
                return converter.Targets.Count == 1
                    ? $"→ {converter.Targets[0]}"
                    : $"→ {string.Join(", then ", converter.Targets)} (first sheet that has the key)";
            case ConverterKind.Conditional:
                var lines = new List<string> { $"By {switchLabel ?? converter.SwitchColumn}:" };
                foreach (var c in converter.Cases.OrderBy(c => c.Value == -1 ? int.MaxValue : c.Value))
                {
                    var extra = new List<string>();
                    if (c.KeyColumn != null)
                        extra.Add($"key {c.KeyColumn}");
                    if (c.ProjectColumn != null)
                        extra.Add($"show {c.ProjectColumn}");
                    lines.Add(
                        $"  {(c.Value == -1 ? "other" : c.Value.ToString(CultureInfo.InvariantCulture))} → {string.Join(" / ", c.Targets)}"
                            + (extra.Count > 0 ? $" ({string.Join(", ", extra)})" : "")
                    );
                }
                return string.Join('\n', lines);
            case ConverterKind.Icon:
                return "icon id";
            case ConverterKind.Quad:
                return "Four signed 16-bit values, low word first";
            case ConverterKind.Byte4:
                return "Four unsigned bytes, low byte first";
            case ConverterKind.Color:
                return "color (ARGB)";
            case ConverterKind.ModelId:
                return "model id";
            case ConverterKind.Generic:
                return "generic (key ranges decide the sheet)";
            case ConverterKind.Tomestone:
                return "tomestone (index or item id)";
            default:
                return converter.ToString();
        }
    }

    private static string[] SplitTargets(string s) =>
        s.Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}
