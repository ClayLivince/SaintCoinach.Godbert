using SaintCoinach.Schema.Calibration;
using SaintCoinach.Schema.Formats.V2;
using SaintCoinach.Schema.GameData;
using SaintCoinach.Schema.Layout;
using SaintCoinach.Schema.Model;

namespace SaintCoinach.Schema.Editing;

/// <summary>A client plus a directory of v2 definitions: what the editor works on.</summary>
public sealed class Workspace : IDisposable
{
    private readonly System.Collections.Concurrent.ConcurrentDictionary<
        string,
        Lazy<LayoutComparison?>
    > _comparisons = new();
    public GameExcel Excel { get; }
    public LayoutSet Layouts { get; }
    public IReadOnlyList<string> Warnings { get; private init; } = [];
    public string DefinitionsDirectory { get; }
    public Dictionary<string, SheetDefinition> Definitions { get; }

    private Workspace(
        GameExcel excel,
        LayoutSet layouts,
        string definitionsDirectory,
        Dictionary<string, SheetDefinition> definitions
    )
    {
        Excel = excel;
        Layouts = layouts;
        DefinitionsDirectory = definitionsDirectory;
        Definitions = definitions;
    }

    public static Workspace Open(string clientPath, string definitionsDirectory, bool clientView = false)
    {
        var excel = new GameExcel(clientPath);
        try
        {
            var warnings = new List<string>();
            Action<string>? warn = clientView ? warnings.Add : null;
            var layouts = LayoutSet.FromGame(excel, clientView, warn);
            var definitions = Directory.Exists(definitionsDirectory)
                ? DefinitionJson.ReadDirectory(definitionsDirectory, warn)
                : new Dictionary<string, SheetDefinition>(StringComparer.Ordinal);
            return new Workspace(excel, layouts, definitionsDirectory, definitions) { Warnings = warnings };
        }
        catch
        {
            excel.Dispose();
            throw;
        }
    }

    public string? GameVersion => Excel.GameVersion;

    public IEnumerable<string> SheetNames => Layouts.Sheets.Keys.OrderBy(n => n, StringComparer.Ordinal);

    public SheetAnalysis Analyze(string sheet)
    {
        var layout = Layouts.Sheets[sheet];
        Definitions.TryGetValue(sheet, out var definition);
        var comparison = _comparisons
            .GetOrAdd(
                sheet,
                _ => new Lazy<LayoutComparison?>(() =>
                    LayoutComparison.Check(DefinitionsDirectory, layout, definition)
                )
            )
            .Value;
        return new SheetAnalysis(layout, definition, comparison);
    }

    /// <summary>Languages the sheet has data in (just None for language-neutral sheets).</summary>
    public IReadOnlyList<ExcelLanguage> Languages(string sheet) =>
        Excel.GetHeader(sheet)?.Languages.Select(l => (ExcelLanguage)l).ToArray() ?? [];

    /// <summary>
    /// Rows worth looking at: the first <paramref name="count"/> rows that are not all default
    /// values, scanning at most <paramref name="scanLimit"/> rows.
    /// </summary>
    public List<ExcelRow> SampleRows(string sheet, ExcelLanguage language, int count, int scanLimit = 5000)
    {
        var result = new List<ExcelRow>();
        foreach (var row in Excel.ReadRows(sheet, language).Take(scanLimit))
        {
            if (row.Values.All(IsDefault))
                continue;
            result.Add(row);
            if (result.Count >= count)
                break;
        }
        return result;
    }

    private static bool IsDefault(object? v) =>
        v switch
        {
            null => true,
            string s => s.Length == 0,
            bool b => !b,
            float f => f == 0,
            IConvertible c => c.ToDecimal(null) == 0,
            _ => false,
        };

    // ---------- whole tables and link targets ----------

    private readonly Dictionary<
        (string Sheet, string Key, ExcelLanguage Language),
        Dictionary<uint, uint>
    > _indexes = new();
    private string[]? _genericTargets;
    internal IReadOnlyList<string> GenericTargets
    {
        get
        {
            lock (_tableLock)
                return _genericTargets ??= SheetNames
                    .Where(s =>
                        Definitions
                            .GetValueOrDefault(s)
                            ?.FindVersion(Layouts.Sheets[s].Fingerprint)
                            ?.IsGenericReferenceTarget == true
                    )
                    .ToArray();
        }
    }

    internal static FlatField? FindColumn(SheetAnalysis analysis, string name)
    {
        var direct = analysis.Ours?.Fields.Values.FirstOrDefault(f =>
            f.Name == name || ExportNames.Legacy(f) == name
        );
        if (direct != null)
            return direct;
        var alias = analysis
            .Aliases.GetValueOrDefault("legacy")
            ?.Fields.Values.FirstOrDefault(f => f.Name == name);
        return alias == null ? null : analysis.Ours?[alias.Column];
    }

    internal IReadOnlyDictionary<uint, uint> SecondaryIndex(string sheet, string key, ExcelLanguage language)
    {
        lock (_tableLock)
        {
            var id = (sheet, key, language);
            if (_indexes.TryGetValue(id, out var existing))
                return existing;
            var index = new Dictionary<uint, uint>();
            if (FindColumn(Analyze(sheet), key) is { } field)
            {
                var table = GetTable(sheet, language);
                for (var i = 0; i < table.RowCount; i++)
                    if (CellFormatter.TryKey(table.Get(i, field.Column), out var k) && k > 0)
                        index[k] = table.RowId(i);
            }
            return _indexes[id] = index;
        }
    }

    private readonly object _tableLock = new();
    private readonly Dictionary<(string, ExcelLanguage), ExcelTable> _tables = new();
    private readonly Dictionary<(string, ExcelLanguage), int> _displayColumns = new();

    /// <summary>All rows of a sheet, cached per language. Thread-safe.</summary>
    public ExcelTable GetTable(string sheet, ExcelLanguage language)
    {
        lock (_tableLock)
        {
            if (!_tables.TryGetValue((sheet, language), out var table))
            {
                table = Excel.LoadTable(sheet, language);
                _tables[(sheet, language)] = table;
            }
            return table;
        }
    }

    /// <summary>
    /// What a link to <paramref name="sheet"/> row <paramref name="key"/> should show: the target's
    /// default column (from its definition), or its first string column. Null if the row does not exist.
    /// </summary>
    public string? DisplayName(string sheet, uint key, ExcelLanguage language)
    {
        if (!Layouts.Sheets.ContainsKey(sheet))
            return null;
        var table = GetTable(sheet, language);
        var row = table.FindRow(key);
        if (row < 0)
            return null;
        var column = DisplayColumn(sheet, language, table);
        if (column < 0)
            return "#" + key.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var text = CellFormatter.FormatRaw(table.Get(row, column));
        return text.Length == 0
            ? "#" + key.ToString(System.Globalization.CultureInfo.InvariantCulture)
            : text;
    }

    private int DisplayColumn(string sheet, ExcelLanguage language, ExcelTable table)
    {
        lock (_tableLock)
        {
            if (_displayColumns.TryGetValue((sheet, language), out var c))
                return c;
            c = -1;
            var analysis = Analyze(sheet);
            if (analysis.Version?.DefaultColumn is { } name && analysis.Ours != null)
                c = analysis.Ours.Fields.Values.FirstOrDefault(f => f.Name == name)?.Column ?? -1;
            if (c < 0)
                c = table.Header.Columns.FirstOrDefault(col => col.Type == ColumnType.String)
                    is { Type: ColumnType.String } s
                    ? s.Index
                    : -1;
            _displayColumns[(sheet, language)] = c;
            return c;
        }
    }

    /// <summary>Loads every sheet the given analysis links to, so formatting cells later does not stall.</summary>
    public void PreloadLinkTargets(SheetAnalysis analysis, ExcelLanguage language)
    {
        var targets =
            analysis
                .Ours?.Fields.Values.SelectMany(f => f.Converter.AllTargets ?? (IEnumerable<string>)[])
                .Distinct()
                .Where(Layouts.Sheets.ContainsKey)
            ?? [];
        foreach (var t in targets)
            GetTable(t, language);
    }

    /// <summary>Forgets what was derived from a sheet's definition (its display column for links).</summary>
    public void InvalidateSheet(string sheet)
    {
        _comparisons.TryRemove(sheet, out _);
        lock (_tableLock)
        {
            _genericTargets = null;
            foreach (var key in _indexes.Keys.Where(k => k.Sheet == sheet).ToArray())
                _indexes.Remove(key);
            foreach (var key in _displayColumns.Keys.Where(k => k.Item1 == sheet).ToList())
                _displayColumns.Remove(key);
        }
    }

    /// <summary>Drops cached tables (after the definitions or the language changed a lot).</summary>
    public void ClearTables()
    {
        lock (_tableLock)
        {
            _tables.Clear();
            _displayColumns.Clear();
        }
    }

    public void Dispose() => Excel.Dispose();
}

/// <summary>Everything the editor shows about one sheet's definition on the current layout.</summary>
public sealed class SheetAnalysis
{
    /// <summary>Differences that need a human: the other side says something different, or knows more.</summary>
    public static bool NeedsAttention(NameDifference d) =>
        d
            is NameDifference.Renamed
                or NameDifference.RestructuredRenamed
                or NameDifference.IndexShifted
                or NameDifference.UnknownHere
                or NameDifference.MissingHere;

    public SheetLayout Layout { get; }
    public SheetDefinition? Definition { get; }

    /// <summary>The version for this layout's fingerprint, if there is one.</summary>
    public SheetVersion? Version { get; }

    public FlatSheet? Ours { get; }

    /// <summary>Per-column names of each alias source ("exdschema", "legacy"...).</summary>
    public IReadOnlyDictionary<string, FlatSheet> Aliases { get; }

    /// <summary>How each alias source's name differs from ours, per column.</summary>
    public IReadOnlyDictionary<string, NameDifference[]> Differences { get; }

    /// <summary>Per source and column: a person marked this difference as reviewed, and the source still says the same.</summary>
    public IReadOnlyDictionary<string, bool[]> Reviewed { get; }

    public bool IsUnknown(string source, int column) =>
        Version?.Unknown.GetValueOrDefault(source)?.TryGetValue(column, out var name) == true
        && Aliases.TryGetValue(source, out var flat)
        && name == (flat[column]?.Name ?? "");

    public bool IsReviewed(string source, int column) =>
        Reviewed.TryGetValue(source, out var r) && column < r.Length && r[column];

    public IReadOnlyList<DefinitionIssue> Issues { get; }

    /// <summary>Field covering each column.</summary>
    public IReadOnlyDictionary<int, FieldDefinition> FieldByColumn { get; }

    public LayoutComparison? Comparison { get; }

    public SheetAnalysis(SheetLayout layout, SheetDefinition? definition, LayoutComparison? comparison = null)
    {
        Layout = layout;
        Comparison = comparison;
        Definition = definition;
        Version = definition?.FindVersion(layout.Fingerprint);
        var aliases = new Dictionary<string, FlatSheet>(StringComparer.Ordinal);
        var differences = new Dictionary<string, NameDifference[]>(StringComparer.Ordinal);
        var reviewed = new Dictionary<string, bool[]>(StringComparer.Ordinal);
        var fieldByColumn = new Dictionary<int, FieldDefinition>();
        if (Version == null)
        {
            Issues =
                definition == null
                    ? []
                    : [new DefinitionIssue(null, $"no version for layout {layout.Fingerprint}")];
        }
        else
        {
            Ours = DefinitionResolver.ToFlat(layout.Name, Version, "v2");
            Issues = DefinitionResolver.ValidateDetailed(layout.Name, Version, layout);
            if (comparison != null)
                Issues =
                [
                    .. Issues,
                    new DefinitionIssue(
                        null,
                        "Same fingerprint with conflicting physical layout. Check the baseline before saving.",
                        true
                    ),
                ];
            foreach (var f in Version.Fields)
            foreach (var (_, column) in f.Elements())
                fieldByColumn.TryAdd(column, f);
            foreach (var source in Version.AliasSources)
            {
                var flat = DefinitionResolver.AliasFlat(layout.Name, Version, source);
                aliases[source] = flat;
                differences[source] = layout
                    .Columns.Select(c => NameComparer.Classify(Ours[c.Index]?.Name, flat[c.Index]?.Name))
                    .ToArray();
                var marks = Version.Reviewed.GetValueOrDefault(source);
                var unknown = Version.Unknown.GetValueOrDefault(source);
                reviewed[source] = layout
                    .Columns.Select(c =>
                        marks != null
                            && marks.TryGetValue(c.Index, out var seen)
                            && seen == (flat[c.Index]?.Name ?? "")
                        || unknown != null
                            && unknown.TryGetValue(c.Index, out var pending)
                            && pending == (flat[c.Index]?.Name ?? "")
                    )
                    .ToArray();
            }
        }
        Aliases = aliases;
        Differences = differences;
        Reviewed = reviewed;
        FieldByColumn = fieldByColumn;
    }

    public int AttentionCount(string source) =>
        Differences.TryGetValue(source, out var d)
            ? d.Where((x, c) => NeedsAttention(x) && !IsReviewed(source, c)).Count()
            : 0;
}
