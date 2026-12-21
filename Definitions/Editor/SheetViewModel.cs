using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using SaintCoinach.Schema.Calibration;
using SaintCoinach.Schema.Editing;
using SaintCoinach.Schema.Formats.ExdSchema;
using SaintCoinach.Schema.GameData;
using SaintCoinach.Schema.Model;
using Editing = SaintCoinach.Schema.Editing;

namespace Godbert.Definitions.Editor;

/// <summary>
/// The sheet being looked at: one row per EXH column. After an edit, <see cref="Refresh"/> updates
/// everything in place so the grids keep their scroll position and selection.
/// </summary>
public sealed partial class SheetViewModel : ObservableObject
{
    private readonly IReadOnlyList<ExcelLanguage> _languages;

    public SheetViewModel(
        SheetAnalysis analysis,
        IReadOnlyList<ExcelRow> samples,
        IReadOnlyList<ExcelLanguage> languages,
        CellFormatter? formatter
    )
    {
        _languages = languages;
        Title = analysis.Layout.Name;
        AliasSources = analysis.Aliases.Keys.OrderBy(s => s, StringComparer.Ordinal).ToArray();
        // One sample: the second row (the first is often an empty placeholder).
        var sample = samples.Count > 1 ? samples[1] : samples.FirstOrDefault();
        SampleHeader =
            sample == null ? "Sample"
            : sample.SubRowId is { } sub ? $"#{sample.RowId}.{sub}"
            : $"#{sample.RowId}";
        Rows = analysis
            .Layout.Columns.Select(c => new ColumnRowViewModel(
                c,
                sample == null ? "" : CellFormatter.FormatRaw(sample.Values[c.Index])
            ))
            .ToArray();
        _analysis = analysis;
        JsonSources = [Ours, .. AliasSources];
        _selectedJsonSource = Ours;
        Refresh(analysis, formatter);
    }

    [ObservableProperty]
    private SheetAnalysis _analysis;

    public string Title { get; }

    [ObservableProperty]
    private string _summary = "";

    /// <summary>Alias sources shown as columns; fixed when the sheet is opened.</summary>
    public IReadOnlyList<string> AliasSources { get; }
    public string SampleHeader { get; }

    /// <summary>One row per EXH column, by column index (the rows the data view and edits refer to).</summary>
    public IReadOnlyList<ColumnRowViewModel> Rows { get; }

    /// <summary>
    /// What the definition grid shows: the columns arranged as the objects and arrays they make,
    /// each object or array a foldable header row above its columns.
    /// </summary>
    public ObservableCollection<ColumnRowViewModel> DisplayRows { get; } = [];

    private readonly HashSet<string> _collapsed = new(StringComparer.Ordinal);

    [ObservableProperty]
    private IReadOnlyList<string> _sheetIssues = [];

    [ObservableProperty]
    private string _layoutChanges = "";

    [ObservableProperty]
    private bool _hasLayoutChanges;

    /// <summary>Whole-sheet data for the data view (null if it could not be loaded).</summary>
    [ObservableProperty]
    private CellFormatter? _formatter;

    [ObservableProperty]
    private IReadOnlyList<string?> _headers = [];

    [ObservableProperty]
    private bool _isDirty;

    /// <summary>What migration left for a person to check.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasReview))]
    private IReadOnlyList<string> _reviewNotes = [];

    public bool HasReview => ReviewNotes.Count > 0;

    /// <summary>No version for this layout yet, but earlier ones to migrate from.</summary>
    [ObservableProperty]
    private bool _canMigrate;

    /// <summary>The row's structure as indented lines: "ItemDisposed { Item, Hq }", "Params[8] (i) { Value, Kind }".</summary>
    [ObservableProperty]
    private IReadOnlyList<string> _groupLines = [];

    /// <summary>Whose definition the row JSON follows: "ours" or an alias source.</summary>
    public IReadOnlyList<string> JsonSources { get; private set; } = [];

    [ObservableProperty]
    private string? _selectedJsonSource;

    [ObservableProperty]
    private bool _jsonIncludesUnnamed = true;

    /// <summary>The selected data row as the object the chosen definition makes of it.</summary>
    [ObservableProperty]
    private string _rowJson = "";

    [ObservableProperty]
    private ColumnRowViewModel? _selectedRow;

    /// <summary>All rows selected in the definition grid (for moves); at least <see cref="SelectedRow"/>.</summary>
    public IReadOnlyList<ColumnRowViewModel> SelectedRows { get; set; } = [];

    /// <summary>Column selected in the data view; kept in step with <see cref="SelectedRow"/>.</summary>
    [ObservableProperty]
    private int _selectedDataColumn = -1;

    [ObservableProperty]
    private int _selectedDataRow = -1;

    [ObservableProperty]
    private string _cellText = "";

    public ObservableCollection<DetailLine> Details { get; } = [];

    public void Refresh(SheetAnalysis analysis, CellFormatter? formatter)
    {
        Analysis = analysis;
        var issuesByColumn = analysis
            .Issues.Where(i => i.Column != null)
            .ToLookup(i => i.Column!.Value, i => i.Message);
        var exdNames = analysis.Ours == null ? null : ExportNames.ExdSchema(analysis.Ours, analysis.Layout);
        var yaml =
            analysis.Ours == null || analysis.Version == null || analysis.Issues.Any(i => i.Blocking)
                ? null
                : ExdSchemaReader.ToFlat(
                    SchemaProjection.Build(analysis.Ours, analysis.Layout, analysis.Version),
                    analysis.Layout,
                    "export"
                );
        foreach (var row in Rows)
        {
            row.Update(analysis, AliasSources, issuesByColumn[row.Index].ToArray());
            row.ExdExport = exdNames?[row.Index] ?? "";
            row.YamlName = yaml?[row.Index]?.Name ?? "";
            row.LegacyExport = ExportNames.Legacy(analysis.Ours?[row.Index]) ?? "";
        }
        if (_references.Length > 0)
            RefreshReferences();
        BuildDisplayRows();
        var messages = analysis
            .Issues.Where(i => i.Column == null && analysis.Version != null)
            .Select(i => i.Message)
            .ToList();
        var diff = analysis.Comparison;
        LayoutChanges = string.Join(Environment.NewLine, diff?.Details ?? []);
        HasLayoutChanges = LayoutChanges.Length > 0;
        if (diff != null)
            messages.Insert(0, diff.Summary);
        SheetIssues = messages;
        ReviewNotes = analysis.Version?.Review.ToArray() ?? [];
        CanMigrate = analysis.Version == null && analysis.Definition is { Versions.Count: > 0 };
        // Data view headers: our name, else what the first source calls the column.
        Headers = Rows.Select(r =>
                r.Name.Length > 0 ? r.Name : r.AliasNames.FirstOrDefault(n => n.Length > 0)
            )
            .ToArray();
        Formatter = formatter;
        GroupLines =
            analysis.Version == null
                ? []
                : DescribeGroups(analysis.Version, analysis.Version.Groups, null, 0).ToList();

        var layout = analysis.Layout;
        var versions = analysis.Definition?.Versions.Count ?? 0;
        Summary =
            $"{layout.Columns.Count} columns · variant {(layout.IsSubrow ? 2 : 1)} · fingerprint {layout.Fingerprint} · "
            + (
                analysis.Definition == null ? "no definition file"
                : analysis.Version == null ? $"{versions} versions, none for this layout"
                : $"{versions} version(s), {analysis.Version.Fields.Count} fields, {CountGroups(analysis.Version.Groups)} objects"
            )
            + (analysis.Version?.DefaultColumn is { } d ? $" · default {d}" : "")
            + $" · data: {string.Join('/', _languages)}";
        UpdateDetails();
        UpdateCellText();
        UpdateRowJson();
    }

    public const string Ours = "ours";

    // ---------- tree of objects and arrays ----------

    private List<ColumnRowViewModel> _lastDisplay = [];

    /// <summary>Folds or unfolds a header row.</summary>
    public void Toggle(ColumnRowViewModel header)
    {
        if (!header.IsHeader)
            return;
        if (!_collapsed.Remove(header.Key))
            _collapsed.Add(header.Key);
        BuildDisplayRows();
    }

    [ObservableProperty]
    private bool _onlyUnknown;

    partial void OnOnlyUnknownChanged(bool value) => BuildDisplayRows();

    private bool _unknownFields,
        _objectNames;

    public void FilterNames(bool fields, bool objects)
    {
        if ((_unknownFields, _objectNames) == (fields, objects))
            return;
        (_unknownFields, _objectNames) = (fields, objects);
        BuildDisplayRows();
    }

    private bool KeepPlaceholder(Node node)
    {
        var row = node.Row;
        if (_unknownFields && SheetItemViewModel.Placeholder(row.Field?.Name, "Unknown"))
            return true;
        if (
            _objectNames
            && row.GroupPath is { } path
            && row.Type != "element"
            && SheetItemViewModel.Placeholder(path.Split('/')[^1], "Object")
        )
            return true;
        node.Children.RemoveAll(child => !KeepPlaceholder(child));
        return node.Children.Count != 0;
    }

    private void BuildDisplayRows()
    {
        var items = new List<ColumnRowViewModel>();
        var placed = new HashSet<int>();
        var version = Analysis.Version;
        var nodes = version == null ? [] : Children(version, null, new Dictionary<string, int>(), "", placed);
        // unnamed columns (and any the structure does not reach) stand on their own at the row level
        foreach (var row in Rows.Where(r => !placed.Contains(r.Index)))
            nodes.Add(new Node(row.Index, row, []));
        if (_unknownFields || _objectNames)
            nodes.RemoveAll(n => !KeepPlaceholder(n));
        foreach (var n in nodes.OrderBy(n => n.Order))
            Flatten(n, 0, items);
        if (OnlyUnknown)
            items = Rows.Where(r => r.HasUnknownMark).ToList();
        // same rows (same objects, same order): leave the collection alone so the grid keeps its place
        if (
            items.Count == _lastDisplay.Count
            && items.Zip(_lastDisplay).All(p => ReferenceEquals(p.First, p.Second))
        )
            return;
        _lastDisplay = items;
        // Change only the rows that differ (folding removes or inserts one block), so the grid
        // keeps its scroll position instead of starting over at the top.
        var head = 0;
        while (
            head < DisplayRows.Count && head < items.Count && ReferenceEquals(DisplayRows[head], items[head])
        )
            head++;
        var tail = 0;
        while (
            tail < DisplayRows.Count - head
            && tail < items.Count - head
            && ReferenceEquals(DisplayRows[DisplayRows.Count - 1 - tail], items[items.Count - 1 - tail])
        )
            tail++;
        for (var i = DisplayRows.Count - tail - 1; i >= head; i--)
            DisplayRows.RemoveAt(i);
        for (var i = head; i < items.Count - tail; i++)
            DisplayRows.Insert(i, items[i]);
    }

    private sealed record Node(int Order, ColumnRowViewModel Row, List<Node> Children);

    private readonly Dictionary<string, ColumnRowViewModel> _headerRows = new(StringComparer.Ordinal);

    private ColumnRowViewModel Header(string key, string name, string kind, string? groupPath)
    {
        if (!_headerRows.TryGetValue(key, out var h))
            _headerRows[key] = h = new ColumnRowViewModel(key);
        h.SetHeader(name, kind, groupPath);
        h.Markup = groupPath == null ? "" : Analysis.Version?.FindGroup(groupPath)?.Markup ?? "";
        return h;
    }

    private void Flatten(Node node, int depth, List<ColumnRowViewModel> items)
    {
        node.Row.Depth = depth;
        items.Add(node.Row);
        if (!node.Row.IsHeader)
            return;
        var columns = new List<int>();
        Collect(node, columns);
        node.Row.SetColumns(columns);
        node.Row.IsExpanded = !_collapsed.Contains(node.Row.Key);
        if (node.Row.IsExpanded)
            foreach (var child in node.Children.OrderBy(c => c.Order))
                Flatten(child, depth + 1, items);
    }

    private static void Collect(Node node, List<int> columns)
    {
        if (!node.Row.IsHeader)
            columns.Add(node.Row.Index);
        foreach (var c in node.Children)
            Collect(c, columns);
    }

    /// <summary>What is inside an object (null = the row), with the indices of the arrays of objects around it fixed.</summary>
    private List<Node> Children(
        SheetVersion version,
        string? path,
        Dictionary<string, int> bound,
        string keyPrefix,
        HashSet<int> placed
    )
    {
        var nodes = new List<Node>();
        foreach (var f in version.Fields.Where(f => f.Group == path))
        {
            var elements = f.Elements()
                .Where(e =>
                    f.Repeat.Select(
                            (r, d) => r.Var == null || !bound.TryGetValue(r.Var, out var i) || e.Index[d] == i
                        )
                        .All(b => b)
                )
                .Where(e => e.Column >= 0 && e.Column < Rows.Count && placed.Add(e.Column))
                .ToList();
            if (elements.Count == 0)
                continue;
            var leaves = elements.Select(e => new Node(e.Column, Rows[e.Column], [])).ToList();
            if (elements.Count == 1)
            {
                nodes.Add(leaves[0]);
                continue;
            }
            var free = f
                .Repeat.Where(r => r.Var == null || !bound.ContainsKey(r.Var))
                .Select(r => $"[{r.Count}]");
            var key = $"{keyPrefix}{f.Name}@{f.Column}";
            var header = Header(key, f.Name + string.Concat(free), "array", null);
            header.Field = f;
            header.Markup = f.Markup ?? "";
            nodes.Add(new Node(elements.Min(e => e.Column), header, leaves));
        }
        var groups = path == null ? version.Groups : version.FindGroup(path)?.Groups ?? [];
        foreach (var g in groups)
        {
            var gpath = path == null ? g.Name : $"{path}/{g.Name}";
            var key = keyPrefix + g.Name;
            if (!g.IsArray)
            {
                var inner = Children(version, gpath, bound, key + ".", placed);
                if (inner.Count > 0)
                    nodes.Add(new Node(inner.Min(n => n.Order), Header(key, g.Name, "object", gpath), inner));
                continue;
            }
            var elements = new List<Node>();
            for (var i = 0; i < g.Count; i++)
            {
                var b = new Dictionary<string, int>(bound) { [g.Var!] = i };
                var inner = Children(version, gpath, b, $"{key}[{i}].", placed);
                if (inner.Count > 0)
                    elements.Add(
                        new Node(
                            inner.Min(n => n.Order),
                            Header($"{key}[{i}]", $"[{i}]", "element", gpath),
                            inner
                        )
                    );
            }
            if (elements.Count > 0)
                nodes.Add(
                    new Node(
                        elements.Min(n => n.Order),
                        Header(key, $"{g.Name}[{g.Count}]", $"object[{g.Count}]", gpath),
                        elements
                    )
                );
        }
        return nodes;
    }

    private static int CountGroups(List<GroupDefinition> groups) =>
        groups.Sum(g => 1 + CountGroups(g.Groups));

    private static IEnumerable<string> DescribeGroups(
        SheetVersion version,
        IEnumerable<GroupDefinition> groups,
        string? parent,
        int depth
    )
    {
        foreach (var g in groups)
        {
            var path = parent == null ? g.Name : $"{parent}/{g.Name}";
            var members = version
                .Fields.Where(f => f.Group == path)
                .Select(f =>
                    f.Name
                    + string.Concat(
                        f.Repeat.Where(r => r.Var != g.Var || !g.IsArray).Select(r => $"[{r.Count}]")
                    )
                )
                .Concat(g.Groups.Select(s => s.Name + (s.IsArray ? $"[{s.Count}]" : "") + " {…}"));
            var head = g.IsArray ? $"{g.Name}[{g.Count}] ({g.Var})" : g.Name;
            yield return $"{new string(' ', depth * 3)}{head} {{ {string.Join(", ", members)} }}";
            foreach (var line in DescribeGroups(version, g.Groups, path, depth + 1))
                yield return line;
        }
    }

    partial void OnSelectedJsonSourceChanged(string? value) => UpdateRowJson();

    partial void OnJsonIncludesUnnamedChanged(bool value) => UpdateRowJson();

    private void UpdateRowJson()
    {
        var flat = SelectedJsonSource is null or Ours
            ? Analysis.Ours
            : Analysis.Aliases.GetValueOrDefault(SelectedJsonSource);
        if (Formatter == null || SelectedDataRow < 0 || SelectedDataRow >= Formatter.Table.RowCount)
        {
            // no row: the shape alone, every value null
            var shape = Editing.RowJson.Build(
                Analysis.Layout.Columns.Count,
                c => flat?[c]?.Name,
                _ => null,
                JsonIncludesUnnamed
            );
            RowJson = Editing.RowJson.ToText(shape);
            return;
        }
        var t = Formatter.Table;
        var row = SelectedDataRow;
        var obj = RowJson_Build(flat, t, row);
        RowJson = Editing.RowJson.ToText(obj);
    }

    private System.Text.Json.Nodes.JsonObject RowJson_Build(FlatSheet? flat, ExcelTable t, int row)
    {
        var obj = Editing.RowJson.Build(
            t.ColumnCount,
            c => flat?[c]?.Name,
            c => t.Get(row, c),
            JsonIncludesUnnamed
        );
        // the row id first
        var result = new System.Text.Json.Nodes.JsonObject
        {
            ["#row"] = t.SubRowId(row) is { } sub
                ? $"{t.RowId(row)}.{sub}"
                : t.RowId(row).ToString(CultureInfo.InvariantCulture),
        };
        foreach (var (key, value) in obj.ToList())
        {
            obj.Remove(key);
            result[key] = value;
        }
        return result;
    }

    private bool _syncingRow;

    partial void OnSelectedRowChanged(ColumnRowViewModel? value)
    {
        if (value != null)
        {
            _syncingRow = true;
            try
            {
                SelectedDataColumn = value.Index;
            }
            finally
            {
                _syncingRow = false;
            }
        }
        UpdateDetails();
    }

    private void UpdateDetails()
    {
        Details.Clear();
        if (SelectedRow == null)
            return;
        foreach (var line in SelectedRow.References)
            Details.Add(line);
        foreach (var line in SelectedRow.DescribeDetails())
            Details.Add(line);
    }

    partial void OnSelectedDataColumnChanged(int value)
    {
        if (!_syncingRow && value >= 0 && value < Rows.Count && SelectedRow != Rows[value])
            SelectedRow = Rows[value];
        UpdateCellText();
    }

    partial void OnSelectedDataRowChanged(int value)
    {
        UpdateCellText();
        UpdateRowJson();
    }

    private void UpdateCellText()
    {
        if (
            Formatter == null
            || SelectedDataRow < 0
            || SelectedDataColumn < 0
            || SelectedDataRow >= Formatter.Table.RowCount
        )
        {
            CellText = "";
            return;
        }
        var t = Formatter.Table;
        var id = t.SubRowId(SelectedDataRow) is { } sub
            ? $"{t.RowId(SelectedDataRow)}.{sub}"
            : $"{t.RowId(SelectedDataRow)}";
        var name = Headers[SelectedDataColumn] ?? $"Col {SelectedDataColumn}";
        CellText =
            $"#{id} · {SelectedDataColumn} {name}: {Formatter.Format(SelectedDataRow, SelectedDataColumn)}";
    }
}

/// <summary>A label/value pair in the details panel.</summary>
public sealed record DetailLine(string Label, string Value);

/// <summary>One EXH column: layout, our name, what the other sources call it, sample values.</summary>
public sealed partial class ColumnRowViewModel : ObservableObject
{
    private IReadOnlyList<string> _aliasSources = [];

    public ColumnRowViewModel(ExcelColumn column, string sample)
    {
        Index = column.Index;
        Offset = column.Offset.ToString(CultureInfo.InvariantCulture);
        _type = column.Type.ToName();
        ColumnType = column.Type;
        Sample = sample;
        ColText = column.Index.ToString(CultureInfo.InvariantCulture);
        Columns = [column.Index];
    }

    /// <summary>A header row for an object, array of objects, one element of it, or an array field.</summary>
    public ColumnRowViewModel(string key)
    {
        Key = key;
        IsHeader = true;
        Offset = "";
        Sample = "";
        Columns = [];
    }

    /// <summary>The column, or for a header its first column.</summary>
    public int Index { get; private set; }
    public string ColText { get; private set; } = "";
    public string Offset { get; }
    public ColumnType ColumnType { get; }
    public string Sample { get; }

    [ObservableProperty]
    private string _type = "";

    public bool IsHeader { get; }
    public string Key { get; } = "";

    /// <summary>Object path for object headers (for rename / dissolve), else null.</summary>
    public string? GroupPath { get; private set; }

    /// <summary>The columns this row stands for (a header: all columns under it).</summary>
    public IReadOnlyList<int> Columns { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Indent), nameof(ShownName))]
    private int _depth;

    public Avalonia.Thickness Indent => new(Depth * 16, 0, 0, 0);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Glyph))]
    private bool _isExpanded = true;

    public string Glyph =>
        !IsHeader ? ""
        : IsExpanded ? "▾"
        : "▸";

    /// <summary>The name cell shows a text box (double-click to rename).</summary>
    [ObservableProperty]
    private bool _isEditingName;

    [ObservableProperty]
    private string _editText = "";

    /// <summary>Drop position marker while rows are dragged.</summary>
    [ObservableProperty]
    private bool _isDropTarget;

    internal void SetHeader(string name, string kind, string? groupPath)
    {
        Field = null;
        Name = name;
        Type = kind;
        GroupPath = groupPath;
    }

    internal void SetColumns(List<int> columns)
    {
        Columns = columns.OrderBy(c => c).ToList();
        Index = Columns.Count > 0 ? Columns[0] : 0;
        var contiguous = Columns.Count > 0 && Columns[^1] - Columns[0] == Columns.Count - 1;
        ColText =
            Columns.Count == 0 ? ""
            : Columns.Count == 1 ? $"{Columns[0]}"
            : contiguous ? $"{Columns[0]}–{Columns[^1]}"
            : Columns.Count <= 3 ? string.Join(", ", Columns)
            : $"{Columns[0]}, {Columns[1]} … {Columns[^1]}";
        OnPropertyChanged(nameof(ColText));
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShownName))]
    private string _name = "";

    /// <summary>Under an object only the last part of the name: "Item" for "ItemDisposed.Item".</summary>
    public string ShownName =>
        Depth > 0 && !IsHeader && Name.LastIndexOf('.') is var dot and > 0 ? Name[(dot + 1)..] : Name;

    [ObservableProperty]
    private string _converter = "";

    /// <summary>A plain link shows as text in the grid; every other converter is a button.</summary>
    [ObservableProperty]
    private bool _isLinkConverter;

    [ObservableProperty]
    private bool _hasConverterButton;

    [ObservableProperty]
    private string _converterButton = "";

    /// <summary>What the converter does, in words: which column and value map to which sheet.</summary>
    [ObservableProperty]
    private string _converterDescription = "";

    [ObservableProperty]
    private string _group = "";

    [ObservableProperty]
    private FieldDefinition? _field;

    /// <summary>Name in each alias source, in the order of <see cref="SheetViewModel.AliasSources"/>.</summary>
    [ObservableProperty]
    private IReadOnlyList<string> _aliasNames = [];

    [ObservableProperty]
    private IReadOnlyList<NameDifference> _aliasKinds = [];

    /// <summary>What the grid shows per source: the name, with "✓ " in front once its difference was reviewed.</summary>
    [ObservableProperty]
    private IReadOnlyList<string> _aliasShown = [];

    /// <summary>Per source: the difference here was marked as reviewed (and the source still says the same).</summary>
    [ObservableProperty]
    private IReadOnlyList<bool> _aliasReviewed = [];

    /// <summary>What colors the cell: the difference, or none once it was reviewed.</summary>
    [ObservableProperty]
    private IReadOnlyList<NameDifference> _aliasShownKinds = [];

    /// <summary>Some source differs here in a way worth a look, and nobody marked it reviewed yet.</summary>
    public bool HasOpenDifference =>
        AliasKinds
            .Where(
                (k, i) =>
                    k
                        is not (
                            NameDifference.Same
                            or NameDifference.BothUnnamed
                            or NameDifference.MissingThere
                        )
                    && !(i < AliasReviewed.Count && AliasReviewed[i])
            )
            .Any();

    private bool[] _unknown = [];
    public bool HasUnknownMark => _unknown.Any(x => x);

    public bool HasReviewedMark => AliasReviewed.Any(r => r);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IssueText), nameof(HasIssues))]
    private IReadOnlyList<string> _issues = [];

    public string IssueText => string.Join("; ", Issues);
    public bool HasIssues => Issues.Count > 0;

    /// <summary>The flat name of this very column ("ScriptArg[3]"), which is what a default column refers to.</summary>
    public IReadOnlyList<DetailLine> References { get; set; } = [];

    [ObservableProperty]
    private string _referenceBadge = "";

    public string FlatName => Name;

    [ObservableProperty]
    private string _exdExport = "";

    [ObservableProperty]
    private string _yamlName = "";

    [ObservableProperty]
    private string _legacyExport = "";

    [ObservableProperty]
    private string _legacyRule = "";

    [ObservableProperty]
    private string _markup = "";

    public void Update(SheetAnalysis analysis, IReadOnlyList<string> aliasSources, string[] issues)
    {
        if (IsHeader)
            return;
        _aliasSources = aliasSources;
        var ours = analysis.Ours?[Index];
        Name = ours?.Name ?? "";
        LegacyRule = string.Join(
            " | ",
            analysis
                .Version?.LegacyConverters.Where(r => r.Column == Index)
                .Select(r => $"{r.Name}: {r.Converter}")
                ?? []
        );
        Converter = ours?.Converter.ToString() ?? "";
        var conv = ours?.Converter ?? ConverterInfo.None;
        IsLinkConverter = conv.Kind == ConverterKind.Link;
        HasConverterButton = conv.Kind is not (ConverterKind.None or ConverterKind.Link);
        ConverterButton =
            conv.Kind == ConverterKind.Conditional
                ? $"by {conv.SwitchColumn} · {conv.Cases.Count} case(s)…"
                : conv.Kind.ToString().ToLowerInvariant() + "…";
        var switchColumn =
            conv.Kind == ConverterKind.Conditional ? CellFormatter.SwitchColumnOf(analysis, Index) : -1;
        ConverterDescription =
            conv.Kind == ConverterKind.None
                ? ""
                : ConverterText.Describe(
                    conv,
                    conv.Kind != ConverterKind.Conditional ? null
                        : switchColumn >= 0 ? $"{conv.SwitchColumn} (column {switchColumn})"
                        : $"{conv.SwitchColumn} (column not found)"
                );
        Field = analysis.FieldByColumn.TryGetValue(Index, out var f) ? f : null;
        Markup = Field?.Markup ?? "";
        Group = Field?.Group?.Replace('/', '.') ?? "";
        AliasNames = aliasSources
            .Select(s => analysis.Aliases.TryGetValue(s, out var a) ? a[Index]?.Name ?? "" : "")
            .ToArray();
        AliasKinds = aliasSources
            .Select(s =>
                analysis.Differences.TryGetValue(s, out var d) ? d[Index] : NameDifference.BothUnnamed
            )
            .ToArray();
        _unknown = aliasSources.Select(s => analysis.IsUnknown(s, Index)).ToArray();
        AliasReviewed = aliasSources.Select(s => analysis.IsReviewed(s, Index)).ToArray();
        AliasShown = AliasNames
            .Select(
                (n, i) =>
                    _unknown[i] ? "? " + n
                    : AliasReviewed[i] ? "✓ " + n
                    : n
            )
            .ToArray();
        AliasShownKinds = AliasKinds.Select((k, i) => AliasReviewed[i] ? NameDifference.Same : k).ToArray();
        Issues = issues;
    }

    public IEnumerable<DetailLine> DescribeDetails()
    {
        if (IsHeader)
        {
            yield return new(Type, $"{Name} · columns {ColText}");
            yield break;
        }
        yield return new("EXDSchema · serialized key", YamlName);
        yield return new("Column", $"{Index} · offset {Offset} · {Type}");
        if (Field == null)
        {
            yield return new("Field", "(unnamed column)");
        }
        else
        {
            yield return new("This column", Name);
            if (Field.Repeat.Count > 0)
            {
                var dims = Field.Repeat.Select(r =>
                    $"{r.Count} × stride {r.Stride}" + (r.Var != null ? $" ({r.Var})" : "")
                );
                var last = Field.Elements().Last().Column;
                yield return new(
                    "Array",
                    string.Join(", ", dims)
                        + $" · columns {Field.Column}–{last}, {Field.ElementCount} elements"
                );
            }
            if (Group.Length > 0)
                yield return new("In object", Group);
            foreach (var (source, alias) in Field.Aliases.OrderBy(p => p.Key, StringComparer.Ordinal))
                yield return new(
                    $"Alias {source}",
                    alias.Template ?? $"{alias.Names?.Count} names (no template)"
                );
        }
        for (var i = 0; i < _aliasSources.Count; i++)
            yield return new(
                _aliasSources[i],
                $"{(AliasNames[i].Length > 0 ? AliasNames[i] : "—")}  [{AliasKinds[i]}{(_unknown.Length > i && _unknown[i] ? ", unknown" : AliasReviewed.Count > i && AliasReviewed[i] ? ", reviewed" : "")}]"
            );
        foreach (var issue in Issues)
            yield return new("Issue", issue);
    }
}
