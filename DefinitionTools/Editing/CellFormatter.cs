using System.Globalization;
using SaintCoinach.Schema.GameData;
using SaintCoinach.Schema.Model;

namespace SaintCoinach.Schema.Editing;

/// <summary>
/// Turns the cells of one sheet into display text, following links to show what they point to
/// ("4729 · 季节活动"). Built per sheet and language; cheap to call for every visible cell.
/// </summary>
public sealed class CellFormatter
{
    private readonly Workspace _workspace;
    private readonly ExcelTable _table;
    private readonly ConverterInfo?[] _converters;
    private readonly int[] _switchColumns;

    public CellFormatter(Workspace workspace, SheetAnalysis analysis, ExcelTable table)
    {
        _workspace = workspace;
        _table = table;
        var columns = table.ColumnCount;
        _converters = new ConverterInfo?[columns];
        _switchColumns = new int[columns];
        var byName =
            analysis
                .Ours?.Fields.Values.Where(f => f.Name != null)
                .GroupBy(f => f.Name!)
                .ToDictionary(g => g.Key, g => g.First().Column)
            ?? [];
        for (var c = 0; c < columns; c++)
        {
            _switchColumns[c] = -1;
            var conv = analysis.Ours?[c]?.Converter;
            if (conv == null || conv.Kind == ConverterKind.None)
                continue;
            _converters[c] = conv;
            if (conv.Kind == ConverterKind.Conditional && conv.SwitchColumn != null)
                _switchColumns[c] = FindSwitchColumn(conv.SwitchColumn, c, analysis, byName);
        }
    }

    public ExcelTable Table => _table;

    internal bool IsConditional(int column) => _converters[column]?.Kind == ConverterKind.Conditional;

    public readonly record struct Quad(short A, short B, short C, short D);

    public readonly record struct Byte4(byte A, byte B, byte C, byte D);

    public sealed record Reference(string Sheet, uint Id, string Label);

    public sealed record Icon(uint Id, string Path);

    public object? ConvertValue(int row, int column) =>
        Resolve(row, column, _table.Get(row, column)) ?? _table.Get(row, column);

    public string Format(int row, int column)
    {
        var raw = _table.Get(row, column);
        var text = FormatRaw(raw);
        return Resolve(row, column, raw) switch
        {
            null => text,
            System.Drawing.Color color => $"{text} · #{unchecked((uint)color.ToArgb()):X8}",
            Quad q => $"{text} · ({q.A}, {q.B}, {q.C}, {q.D})",
            Byte4 b => $"{text} · ({b.A}, {b.B}, {b.C}, {b.D})",
            Icon icon => $"{text} · {icon.Path}",
            Reference link when _converters[column] is { Kind: ConverterKind.Link, Targets.Count: 1 } =>
                $"{text} · {link.Label}",
            Reference link => $"{text} · {link.Sheet}#{link.Id} {link.Label}",
            var other => $"{text} · {other}",
        };
    }

    private object? Resolve(int row, int column, object? raw)
    {
        if (_converters[column] is not { } conv)
            return null;
        if (conv.Kind is ConverterKind.Quad or ConverterKind.ModelId && raw is ulong or long)
        {
            var n = raw is ulong u ? u : unchecked((ulong)(long)raw);
            return unchecked(new Quad((short)n, (short)(n >> 16), (short)(n >> 32), (short)(n >> 48)));
        }
        if (conv.Kind is ConverterKind.Color or ConverterKind.Byte4 && raw is int or uint)
        {
            var n = raw is uint u ? u : unchecked((uint)(int)raw);
            if (conv.Kind == ConverterKind.Color)
                return System.Drawing.Color.FromArgb(unchecked((int)(n | 0xff000000u)));
            return unchecked(new Byte4((byte)n, (byte)(n >> 8), (byte)(n >> 16), (byte)(n >> 24)));
        }
        if (!TryKey(raw, out var key) || key == 0)
            return null;
        switch (conv.Kind)
        {
            case ConverterKind.Icon:
                return key <= 999999 ? new Icon(key, $"ui/icon/{key / 1000:D3}000/{key:D6}.tex") : null;
            case ConverterKind.Generic:
                return Lookup(_workspace.GenericTargets, key);
            case ConverterKind.Tomestone:
                return Lookup(["TomestonesItem"], key, "Tomestones", "Item") ?? Lookup(["Item"], key);
            case ConverterKind.Link:
                return Lookup(conv.Targets, key);
            case ConverterKind.Conditional:
                var sw = _switchColumns[column];
                uint selector = 0;
                var known = sw >= 0 && TryKey(_table.Get(row, sw), out selector);
                foreach (var c in conv.Cases)
                {
                    if (c.Value != -1 && (!known || c.Value != selector))
                        continue;
                    if (Lookup(c.Targets, key, c.KeyColumn, c.ProjectColumn) is { } found)
                        return found;
                }
                break;
        }
        return null;
    }

    private object? Lookup(
        IEnumerable<string> targets,
        uint key,
        string? index = null,
        string? project = null
    )
    {
        foreach (var target in targets)
        {
            if (!_workspace.Layouts.Sheets.ContainsKey(target))
                continue;
            var id = key;
            if (
                index != null
                && !_workspace.SecondaryIndex(target, index, _table.Language).TryGetValue(key, out id)
            )
                continue;
            if (_workspace.DisplayName(target, id, _table.Language) is not { } label)
                continue;
            if (project == null)
                return new Reference(target, id, label);
            var sheet = _workspace.GetTable(target, _table.Language);
            var field = Workspace.FindColumn(_workspace.Analyze(target), project);
            if (field == null)
                continue;
            var value = sheet.Get(sheet.FindRow(id), field.Column);
            if (field.Converter.Kind == ConverterKind.Link && TryKey(value, out var projected))
                return Lookup(field.Converter.Targets, projected) ?? value;
            return value;
        }
        return null;
    }

    /// <summary>
    /// The switch is named the way the source named it (often a sibling inside the same struct),
    /// so try our names first, then the same name next to this column's alias.
    /// </summary>
    /// <summary>The column a conditional link at <paramref name="column"/> switches on, or -1.</summary>
    public static int SwitchColumnOf(SheetAnalysis analysis, int column)
    {
        if (
            analysis.Ours?[column]?.Converter
            is not { Kind: ConverterKind.Conditional, SwitchColumn: { } name }
        )
            return -1;
        var byName = analysis
            .Ours.Fields.Values.Where(f => f.Name != null)
            .GroupBy(f => f.Name!)
            .ToDictionary(g => g.Key, g => g.First().Column);
        return FindSwitchColumn(name, column, analysis, byName);
    }

    private static int FindSwitchColumn(
        string name,
        int column,
        SheetAnalysis analysis,
        Dictionary<string, int> ours
    )
    {
        if (ours.TryGetValue(name, out var c))
            return c;
        // a sibling in the same object: "Params[2].Kind" for "Kind" at "Params[2].Value"
        var mine = analysis.Ours?[column]?.Name;
        var at = mine?.LastIndexOf('.') ?? -1;
        if (at > 0 && ours.TryGetValue(mine![..(at + 1)] + name, out c))
            return c;
        foreach (var alias in analysis.Aliases.Values)
        {
            var own = alias[column]?.Name;
            var dot = own?.LastIndexOf('.') ?? -1;
            var candidates = new List<string> { name };
            if (dot > 0)
                candidates.Insert(0, own![..(dot + 1)] + name);
            foreach (var candidate in candidates)
            {
                var hit = alias.Fields.Values.FirstOrDefault(f => f.Name == candidate);
                if (hit != null)
                    return hit.Column;
            }
        }
        return -1;
    }

    internal static bool TryKey(object? value, out uint key)
    {
        switch (value)
        {
            case byte b:
                key = b;
                return true;
            case sbyte sb when sb >= 0:
                key = (uint)sb;
                return true;
            case ushort us:
                key = us;
                return true;
            case short s when s >= 0:
                key = (uint)s;
                return true;
            case uint ui:
                key = ui;
                return true;
            case int i when i >= 0:
                key = (uint)i;
                return true;
            default:
                key = 0;
                return false;
        }
    }

    public static string FormatRaw(object? value) =>
        value switch
        {
            null => "",
            string s => s.Replace("\n", "⏎"),
            bool b => b ? "true" : "false",
            float f => f.ToString("G6", CultureInfo.InvariantCulture),
            IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
            _ => value.ToString() ?? "",
        };
}
