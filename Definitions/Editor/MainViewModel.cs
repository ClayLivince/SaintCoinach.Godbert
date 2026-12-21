using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SaintCoinach.Schema.Calibration;
using SaintCoinach.Schema.Editing;
using SaintCoinach.Schema.GameData;
using SaintCoinach.Schema.Layout;
using SaintCoinach.Schema.Migration;
using SaintCoinach.Schema.Model;
using SchemaWorkspace = SaintCoinach.Schema.Editing.Workspace;

namespace Godbert.Definitions.Editor;

public sealed partial class MainViewModel : ObservableObject, IDisposable
{
    private const int SampleCount = 8;
    private SchemaWorkspace? _workspace;
    private EditSession? _session;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasEditError))]
    private string _editError = "";

    public bool HasEditError => EditError.Length != 0;

    [RelayCommand]
    private void DismissError() => EditError = "";

    public event Action? FinishInlineEdit;

    public bool FinishNames()
    {
        FinishInlineEdit?.Invoke();
        if (ShowEditPanel && Sheet?.SelectedRow is { IsHeader: false } row)
        {
            var comment = EditComment;
            var exd = EditExdComment;
            if (EditName != (row.Field?.Name ?? "") && !ApplyFieldName())
                return false;
            if (comment != (row.Field?.Comment ?? "") || exd != (row.Field?.ExdComment ?? ""))
            {
                EditComment = comment;
                EditExdComment = exd;
                if (!ApplyComments())
                    return false;
            }
        }
        return true;
    }

    private List<SheetItemViewModel> _allSheets = [];
    private CancellationTokenSource? _sheetLoad;

    internal MainViewModel(DefinitionOptions settings)
    {
        var path = settings.ReferencePath;
        var pointer = Path.Combine(AppContext.BaseDirectory, "references.path");
        if (path == null && File.Exists(pointer))
        {
            try
            {
                path = File.ReadAllText(pointer).Trim();
            }
            catch (IOException)
            {
                ReferenceStatus = "Choose reference index…";
            }
            catch (UnauthorizedAccessException)
            {
                ReferenceStatus = "Choose reference index…";
            }
        }
        if (!string.IsNullOrEmpty(path))
            LoadReferences(path);
        _exdPath = settings.ExdPath ?? "";
        _clientPath = settings.ClientPath ?? "";
        _definitionsPath = settings.DefinitionsPath ?? "";
        _oldDataPath = settings.OldDataPath ?? "";
        _selectedLanguage = Enum.TryParse<ExcelLanguage>(settings.Language, out var l)
            ? l
            : ExcelLanguage.ChineseSimplified;
    }

    [ObservableProperty]
    private string _clientPath;

    [ObservableProperty]
    private string _definitionsPath;

    /// <summary>Sample file (SCSchema sample) or old client folder used by Migrate.</summary>
    [ObservableProperty]
    private string _oldDataPath;

    [ObservableProperty]
    private string _status = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(LoadCommand))]
    private bool _isBusy;

    [ObservableProperty]
    private string _filter = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSheetFilters))]
    private bool _onlyNeedingAttention;

    [ObservableProperty]
    private SheetItemViewModel? _selectedSheetItem;

    [ObservableProperty]
    private SheetViewModel? _sheet;

    [ObservableProperty]
    private ExcelLanguage _selectedLanguage;

    public ObservableCollection<SheetItemViewModel> Sheets { get; } = [];

    public IReadOnlyList<ExcelLanguage> AllLanguages { get; } = Enum.GetValues<ExcelLanguage>();

    private bool CanLoad() => !IsBusy;

    [RelayCommand(CanExecute = nameof(CanLoad))]
    private async Task LoadAsync()
    {
        if (HasUnsavedChanges)
            return;
        IsBusy = true;
        Status = "Loading client and definitions...";
        try
        {
            var client = ClientPath.Trim().Trim('"');
            var defs = DefinitionsPath.Trim().Trim('"');
            var (workspace, items) = await Task.Run(() =>
            {
                var ws = SchemaWorkspace.Open(client, defs, true);
                var list = ws.SheetNames.Select(n => new SheetItemViewModel(ws.Analyze(n))).ToList();
                return (ws, list);
            });
            _workspace?.Dispose();
            _workspace = workspace;
            _session = new EditSession(workspace);
            _allSheets = items;
            Sheet = null;
            ApplyFilter();
            Updates = [];
            SelectedUpdate = null;

            var missing = items.Count(i => !i.HasVersion);
            Status =
                $"{items.Count(i => i.HeaderChanged && !i.NewSheet)} EXH changes · {items.Count(i => i.NewSheet)} new · Game {workspace.GameVersion ?? "?"}: {items.Count} sheets, "
                + $"{missing} sheets without a version for this client, {items.Count(i => i.HasVersion && i.IssueCount > 0)} with issues.";
            if (workspace.Warnings.Count > 0)
                Status += $" {workspace.Warnings.Count} read errors: {workspace.Warnings[0]}";
        }
        catch (Exception e)
        {
            Status = "Load failed: " + e.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    partial void OnFilterChanged(string value) => ApplyFilter();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSheetFilters))]
    private bool _onlyUnknown;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSheetFilters))]
    private bool _unknownFields;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSheetFilters))]
    private bool _objectNames;

    partial void OnUnknownFieldsChanged(bool value) => FilterNames();

    partial void OnObjectNamesChanged(bool value) => FilterNames();

    private void FilterNames()
    {
        if (UnknownFields || ObjectNames)
            OnlyExh = OnlyUnknown = OnlyNeedingAttention = false;
        Sheet?.FilterNames(UnknownFields, ObjectNames);
        ApplyFilter();
    }

    partial void OnOnlyUnknownChanged(bool value)
    {
        if (value)
            OnlyExh = UnknownFields = ObjectNames = OnlyNeedingAttention = false;
        if (Sheet != null)
            Sheet.OnlyUnknown = value;
        ApplyFilter();
    }

    partial void OnOnlyNeedingAttentionChanged(bool value)
    {
        if (value)
            OnlyExh = UnknownFields = ObjectNames = OnlyUnknown = false;
        ApplyFilter();
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSheetFilters))]
    private bool _onlyExh;

    partial void OnOnlyExhChanged(bool value)
    {
        if (value)
            OnlyUnknown = UnknownFields = ObjectNames = OnlyNeedingAttention = false;
        ApplyFilter();
    }

    public bool HasSheetFilters =>
        OnlyExh || OnlyNeedingAttention || OnlyUnknown || UnknownFields || ObjectNames;

    private void ApplyFilter()
    {
        var selected = SelectedSheetItem;
        Sheets.Clear();
        // exact name first, then names starting with the filter, then the rest
        int Rank(SheetItemViewModel s) =>
            s.Name.Equals(Filter, StringComparison.OrdinalIgnoreCase) ? 0
            : s.Name.StartsWith(Filter, StringComparison.OrdinalIgnoreCase) ? 1
            : 2;
        var matches = _allSheets
            .Where(s => Filter.Length == 0 || s.Name.Contains(Filter, StringComparison.OrdinalIgnoreCase))
            .Where(s =>
                (!UnknownFields && !ObjectNames)
                || (UnknownFields && s.PlaceholderFields > 0)
                || (ObjectNames && s.PlaceholderObjects > 0)
            )
            .Where(s => !OnlyExh || s.HeaderChanged)
            .Where(s => !OnlyUnknown || s.UnknownCount > 0)
            .Where(s => !OnlyNeedingAttention || s.NeedsAttention)
            .OrderBy(s => Filter.Length == 0 ? 0 : Rank(s));
        foreach (var s in matches)
            Sheets.Add(s);
        if (selected != null && Sheets.Contains(selected))
            SelectedSheetItem = selected;
    }

    partial void OnSelectedSheetItemChanged(SheetItemViewModel? value) => _ = ShowSheetAsync(value);

    partial void OnSelectedLanguageChanged(ExcelLanguage value)
    {
        _ = ShowSheetAsync(SelectedSheetItem);
    }

    private async Task ShowSheetAsync(SheetItemViewModel? item)
    {
        _sheetLoad?.Cancel();
        if (item == null || _workspace == null)
        {
            Sheet = null;
            return;
        }
        Sheet = null;
        var cts = _sheetLoad = new CancellationTokenSource();
        var ws = _workspace;
        var language = SelectedLanguage;
        try
        {
            var sheet = await Task.Run(
                () =>
                {
                    var analysis = ws.Analyze(item.Name);
                    List<ExcelRow> samples = [];
                    CellFormatter? formatter = null;
                    try
                    {
                        samples = ws.SampleRows(item.Name, language, SampleCount);
                        var table = ws.GetTable(item.Name, language);
                        ws.PreloadLinkTargets(analysis, language);
                        formatter = new CellFormatter(ws, analysis, table);
                    }
                    catch (Exception e) when (e is not (OperationCanceledException or OutOfMemoryException))
                    {
                        // the definition view still works without data
                    }
                    return new SheetViewModel(analysis, samples, ws.Languages(item.Name), formatter);
                },
                cts.Token
            );
            if (!cts.IsCancellationRequested)
            {
                sheet.SetReferences(_references.GetValueOrDefault(sheet.Title) ?? []);
                sheet.OnlyUnknown = OnlyUnknown;
                sheet.FilterNames(UnknownFields, ObjectNames);
                Sheet = sheet;
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception e)
        {
            Status = $"{item.Name}: {e.Message}";
        }
    }

    // ---------- editing ----------

    public bool HasUnsavedChanges => _session?.DirtySheets.Count > 0;

    public string ConverterHelp => ConverterText.Help;

    /// <summary>Text boxes of the edit panel, filled from the selected column.</summary>
    [ObservableProperty]
    private string _editName = "";

    [ObservableProperty]
    private string _editConverter = "";

    [ObservableProperty]
    private string _editComment = "";

    [ObservableProperty]
    private string _editExdComment = "";

    [ObservableProperty]
    private string _editTarget = "";

    /// <summary>The edit panel on the right; hidden until "Edit" in the context menu.</summary>
    [ObservableProperty]
    private bool _showEditPanel;

    [RelayCommand]
    private void OpenEditPanel() => ShowEditPanel = true;

    [RelayCommand]
    private void CloseEditPanel() => ShowEditPanel = false;

    /// <summary>Name box for new structure: "New array", "New object", "New object array", "Cut array here".</summary>
    [ObservableProperty]
    private string _newName = "";

    /// <summary>Name box of the object the selected field is in: "Rename object".</summary>
    [ObservableProperty]
    private string _editGroupName = "";

    /// <summary>Which object the selected field is in, as text.</summary>
    [ObservableProperty]
    private string _currentGroup = "";

    [ObservableProperty]
    private bool _isInGroup;

    [ObservableProperty]
    private string? _selectedAliasSource;

    /// <summary>Raised after a move so the view can move the grid selection along with the fields.</summary>
    public event Action<int>? SelectionMoved;

    partial void OnSheetChanged(SheetViewModel? oldValue, SheetViewModel? newValue)
    {
        EditError = "";
        if (oldValue != null)
            oldValue.PropertyChanged -= OnSheetPropertyChanged;
        if (newValue != null)
            newValue.PropertyChanged += OnSheetPropertyChanged;
        LoadEditFields();
    }

    private void OnSheetPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SheetViewModel.SelectedRow))
            LoadEditFields();
    }

    private void LoadEditFields()
    {
        var row = Sheet?.SelectedRow;
        var field = row?.Field;
        EditName = field?.Name ?? "";
        EditConverter = row?.Converter ?? "";
        ConverterDescription =
            row == null || row.IsHeader ? ""
            : row.Field == null ? "(name the column first)"
            : row.ConverterDescription.Length == 0 ? "(none)"
            : row.ConverterDescription;
        EditComment = field?.Comment ?? "";
        EditExdComment = field?.ExdComment ?? "";
        var path = row is { IsHeader: true } ? row.GroupPath : field?.Group;
        IsInGroup = path != null;
        var group = path == null ? null : Sheet?.Analysis.Version?.FindGroup(path);
        CurrentGroup =
            field == null && path == null ? ""
            : path == null ? "The field is a property of the row itself."
            : group?.IsArray == true
                ? $"In the array of objects '{path.Replace("/", ".")}' ({group.Count} elements, index {group.Var})."
            : $"In the object '{path.Replace("/", ".")}'.";
        EditGroupName = path == null ? "" : path[(path.LastIndexOf('/') + 1)..];
        if (
            Sheet != null
            && (SelectedAliasSource == null || !Sheet.AliasSources.Contains(SelectedAliasSource))
        )
            SelectedAliasSource = Sheet.AliasSources.Contains("exdschema")
                ? "exdschema"
                : Sheet.AliasSources.FirstOrDefault();
        EditTarget =
            row is { IsHeader: true } ? $"{row.Type} '{row.Name}' (columns {row.ColText})"
            : field == null
                ? (
                    row == null
                        ? "No column selected"
                        : $"Column {row.Index} is unnamed: Apply name creates a field for it"
                )
            : field.ElementCount > 1
                ? $"Field '{field.Name}' ({field.ElementCount} columns from {field.Column}); edits apply to all of them"
            : $"Field '{field.Name}' (column {field.Column})";
    }

    private int SelectedColumn => Sheet?.SelectedRow?.Index ?? -1;

    public void SetLegacyNames(IReadOnlyList<int> columns, string? name) =>
        Edit(
            "Legacy names",
            v => DefinitionEdits.SetLegacyNames(v, columns, name, ColumnCount),
            keepAliases: true
        );

    public void CopyToLegacy(IReadOnlyList<int> columns, bool fromExd)
    {
        if (Sheet is not { } sheet)
            return;
        var source = fromExd ? sheet.Analysis.Aliases.GetValueOrDefault("exdschema") : sheet.Analysis.Ours;
        if (source == null)
            return;
        // Copy the actual alias, never the review glyph or a generated placeholder.
        string? NameAt(int c) => fromExd ? source[c]?.Name : ExportNames.Legacy(source[c]);
        var changed = columns
            .Where(c =>
                !string.IsNullOrEmpty(NameAt(c)) && NameAt(c) != sheet.Analysis.Aliases["legacy"][c]?.Name
            )
            .ToArray();
        if (changed.Length == 0)
        {
            Status = "No legacy changes: source names are empty or already match.";
            return;
        }
        if (
            Edit(
                "Copy to legacy",
                v => DefinitionEdits.ReplaceLegacyNames(v, changed, NameAt, ColumnCount),
                keepAliases: true
            )
        )
            Status =
                $"Updated {changed.Length} legacy name(s). Skipped {columns.Count - changed.Length} empty or matching names. Ctrl+Z to undo.";
    }

    private int ColumnCount => Sheet?.Rows.Count ?? 0;

    /// <summary>Runs one edit on the current sheet and refreshes the views; failures go to the status line.</summary>
    private bool Edit(string what, Func<SheetVersion, string?> edit, bool keepAliases = false)
    {
        if (_session == null || Sheet == null)
            return false;
        var error = _session.Apply(Sheet.Title, edit, keepAliases);
        if (error != null)
        {
            // A rejected edit restores the version from JSON. Rebind to that restored instance.
            var draft = EditName;
            RefreshSheet();
            EditName = draft;
            Status = EditError = $"{Sheet.Title} · {what}: {error}";
            return false;
        }
        EditError = "";
        RefreshSheet();
        Status = $"{what}: done (Ctrl+Z undoes it).";
        return true;
    }

    private void RefreshSheet()
    {
        if (_workspace == null || _session == null || Sheet == null)
            return;
        var name = Sheet.Title;
        var analysis = _workspace.Analyze(name);
        CellFormatter? formatter = null;
        if (Sheet.Formatter is { } old)
        {
            _workspace.PreloadLinkTargets(analysis, old.Table.Language);
            formatter = new CellFormatter(_workspace, analysis, old.Table);
        }
        Sheet.Refresh(analysis, formatter);
        Sheet.IsDirty = _session.IsDirty(name);
        _allSheets.FirstOrDefault(s => s.Name == name)?.Update(analysis, Sheet.IsDirty);
        LoadEditFields();
        OnPropertyChanged(nameof(HasUnsavedChanges));
    }

    [RelayCommand]
    private void ApplyName() => ApplyFieldName();

    private bool ApplyFieldName()
    {
        var column = SelectedColumn;
        if (column < 0)
            return false;
        return Edit(
            $"Rename #{column}",
            v =>
                DefinitionEdits.FieldAt(v, column) is { } f
                    ? DefinitionEdits.RenameField(v, f, EditName)
                    : DefinitionEdits.NameColumn(v, column, EditName, ColumnCount)
        );
    }

    [RelayCommand]
    private void ApplyConverter()
    {
        var column = SelectedColumn;
        if (column < 0 || _workspace == null)
            return;
        var known = _workspace.Layouts.Sheets.Keys.ToHashSet(StringComparer.Ordinal);
        Edit(
            "Converter",
            v =>
                DefinitionEdits.FieldAt(v, column) is { } f
                    ? DefinitionEdits.SetConverter(v, f, EditConverter, known)
                    : "Name the column first."
        );
    }

    [RelayCommand]
    private void ApplyComment() => ApplyComments();

    public void SetMarkup(int column, string? group, string text) =>
        Edit(
            "Markup",
            v =>
            {
                var note = string.IsNullOrWhiteSpace(text) ? null : text.Trim();
                if (group != null && v.FindGroup(group) is { } g)
                    g.Markup = note;
                else if (group == null && DefinitionEdits.FieldAt(v, column) is { } f)
                    f.Markup = note;
                else
                    return "Define the field or object first.";
                return null;
            }
        );

    private bool ApplyComments()
    {
        var column = SelectedColumn;
        if (column < 0)
            return false;
        return Edit(
            "Comment",
            v =>
            {
                if (DefinitionEdits.FieldAt(v, column) is not { } field)
                    return "Name the column first.";
                field.ExdComment = string.IsNullOrWhiteSpace(EditExdComment) ? null : EditExdComment.Trim();
                return DefinitionEdits.SetComment(field, EditComment);
            }
        );
    }

    [RelayCommand]
    private void SetDefaultColumn()
    {
        var row = Sheet?.SelectedRow;
        if (row == null || row.Name.Length == 0)
        {
            Status = "Default column: select a named column first.";
            return;
        }
        Edit("Default column", v => DefinitionEdits.SetDefaultColumn(v, row.FlatName));
    }

    [RelayCommand]
    private void DeleteField()
    {
        var column = SelectedColumn;
        if (column < 0)
            return;
        Edit(
            "Delete field",
            v =>
                DefinitionEdits.FieldAt(v, column) is { } f
                    ? DefinitionEdits.DeleteField(v, f)
                    : "This column has no field."
        );
    }

    [RelayCommand]
    private void MoveUp() => Move(-1);

    [RelayCommand]
    private void MoveDown() => Move(1);

    /// <summary>Moves the definitions of the selected columns one column up or down (the column there takes their place).</summary>
    private void Move(int delta)
    {
        var columns = SelectedColumns;
        if (columns.Count == 0)
            return;
        var target = delta < 0 ? columns[0] - 1 : columns[^1] + 1;
        if (target < 0 || target >= ColumnCount)
            return;
        if (
            Edit(
                delta < 0 ? "Move up" : "Move down",
                v => DefinitionEdits.MoveColumns(v, columns, target, ColumnCount)
            )
        )
            SelectionMoved?.Invoke(delta);
    }

    /// <summary>Drag and drop: the definitions of <paramref name="columns"/> land on <paramref name="target"/>.</summary>
    public bool MoveColumnsTo(IReadOnlyList<int> columns, int target)
    {
        var count = columns.Count;
        return count > 0
            && Edit(
                $"Move {count} column(s) to {target}",
                v => DefinitionEdits.MoveColumns(v, columns, target, ColumnCount)
            );
    }

    /// <summary>
    /// Rows dropped onto <paramref name="target"/>: onto an object's header they join the object;
    /// onto an array's (or array of objects') header they become its next elements; onto a column
    /// row they move there (joining that row's object if it is another one). <paramref name="to"/>
    /// is where the block lands for a move.
    /// </summary>
    public bool Drop(IReadOnlyList<int> columns, ColumnRowViewModel target, int to)
    {
        if (CurrentLayout is not { } layout || columns.Count == 0)
            return false;
        if (target.IsHeader)
        {
            var path = target.GroupPath;
            if (target.Type == "object" && path != null)
                return Edit(
                    $"Into '{path.Replace('/', '.')}'",
                    v => DefinitionEdits.MoveIntoObject(v, FieldsAt(v, columns), path)
                );
            if (path != null)
                return Edit(
                    $"Grow '{path.Replace('/', '.')}'",
                    v => DefinitionEdits.ExtendObjectArray(v, layout, path, columns)
                );
            var column = target.Index;
            return Edit(
                "Grow array",
                v =>
                    DefinitionEdits.FieldAt(v, column) is { } f
                        ? DefinitionEdits.ExtendArray(v, layout, f, columns)
                        : "The array is gone."
            );
        }
        var targetColumn = target.Index;
        return Edit(
            $"Move {columns.Count} column(s) to {to}",
            v =>
            {
                var container = DefinitionEdits.FieldAt(v, targetColumn)?.Group;
                var fields = FieldsAt(v, columns);
                if (
                    fields.Any(f => f.Group != container)
                    && DefinitionEdits.MoveIntoObject(v, fields, container) is { } error
                )
                    return error;
                return DefinitionEdits.MoveColumns(v, columns, to, ColumnCount);
            }
        );
    }

    /// <summary>
    /// Finds arrays that form arrays of objects (a repeating cycle of columns first, then arrays
    /// that follow each other) among the selected rows, or in the whole sheet if none is selected.
    /// Each object made gets a review note, since its names are guessed.
    /// </summary>
    [RelayCommand]
    private void AutoDetect()
    {
        if (Sheet == null)
            return;
        var columns = Sheet.SelectedRows.Count > 0 ? SelectedColumns : null;
        var made = new List<string>();
        var where = columns == null ? "the sheet" : $"{columns.Count} selected column(s)";
        if (
            Edit(
                "Auto-detect",
                v =>
                {
                    made = ObjectInference.Apply(v, columns == null ? null : FieldsAt(v, columns));
                    if (made.Count == 0)
                        return $"no arrays of objects found in {where}.";
                    v.Review.AddRange(made);
                    return null;
                }
            )
        )
            Status =
                $"Auto-detect: {made.Count} array(s) of objects made in {where}; names are guesses, see the review notes (Ctrl+Z undoes it).";
    }

    /// <summary>What the name box starts with when a row's name is edited in place (null: not renamable).</summary>
    public string? RenameText(ColumnRowViewModel row)
    {
        if (row.IsHeader)
            return row.Type == "element" ? null
                : row.GroupPath is { } path ? path[(path.LastIndexOf('/') + 1)..]
                : row.Field?.Name;
        return CurrentVersion is { } v && DefinitionEdits.FieldAt(v, row.Index) is { } f ? f.Name : "";
    }

    /// <summary>Applies an in-place rename of a row: object, array or field (an unnamed column gets a field).</summary>
    public void RenameRow(ColumnRowViewModel row, string name)
    {
        name = name.Trim();
        if (name.Length == 0 || name == RenameText(row))
            return;
        if (row.IsHeader && row.GroupPath is { } path)
            Edit("Rename object", v => DefinitionEdits.RenameGroup(v, path, name));
        else
            RenameField(row.Index, name);
    }

    /// <summary>Shifts what an alias source calls the columns from <paramref name="column"/> on (+1 down, -1 up).</summary>
    /// <summary>
    /// Marks the differences from every alias source at <paramref name="columns"/> (all columns if
    /// null) as reviewed, so they stop asking for attention while that source says the same.
    /// </summary>
    public void MarkReviewed(IReadOnlyList<int>? columns, bool unknown = false, string? onlySource = null)
    {
        if (Sheet?.Analysis is not { } analysis)
            return;
        var marked = 0;
        var where = columns == null ? "the sheet" : $"{columns.Count} column(s)";
        var state = unknown ? "unknown" : "reviewed";
        if (
            Edit(
                $"Mark as {state}",
                v =>
                {
                    foreach (var (source, kinds) in analysis.Differences)
                    {
                        if (onlySource != null && source != onlySource)
                            continue;
                        var open = Enumerable
                            .Range(0, kinds.Length)
                            .Where(c =>
                                (columns == null || columns.Contains(c))
                                && kinds[c]
                                    is not (
                                        NameDifference.Same
                                        or NameDifference.BothUnnamed
                                        or NameDifference.MissingThere
                                    )
                                && (
                                    !analysis.IsReviewed(source, c)
                                    || columns != null && analysis.IsUnknown(source, c) != unknown
                                )
                            )
                            .ToList();
                        if (open.Count == 0)
                            continue;
                        DefinitionEdits.MarkReviewed(
                            v,
                            source,
                            open,
                            c => analysis.Aliases[source][c]?.Name,
                            unknown
                        );
                        marked += open.Count;
                    }
                    return marked == 0 ? $"no open differences in {where}." : null;
                },
                keepAliases: true
            )
        )
            Status = $"Marked {marked} difference(s) as {state} (Ctrl+Z undoes it).";
    }

    public void ClearReviewed(IReadOnlyList<int> columns)
    {
        if (
            Edit(
                "Clear reviewed mark",
                v => DefinitionEdits.ClearReviewed(v, null, columns),
                keepAliases: true
            )
        )
            Status = "Reviewed mark cleared: the differences show again.";
    }

    public bool SetProperties(
        string? path,
        int column,
        string name,
        string? comment,
        int? count,
        int? stride,
        int dimension
    ) =>
        CurrentLayout is { } layout
        && Edit(
            "Properties",
            v =>
                DefinitionEdits.SetProperties(
                    v,
                    layout,
                    path,
                    column,
                    name,
                    comment,
                    count,
                    stride,
                    dimension
                )
        );

    public void Dissolve(string path) => Edit("Dissolve object", v => DefinitionEdits.Ungroup(v, path));

    public void ShiftAliasNames(string source, int column, int delta) =>
        Edit(
            delta > 0 ? $"{source}: empty slot at {column}" : $"{source}: name at {column} removed",
            v => DefinitionEdits.ShiftAliasNames(v, source, column, delta, ColumnCount),
            keepAliases: true
        );

    // ---------- for the dialogs ----------

    public SheetVersion? CurrentVersion => Sheet?.Analysis.Version;
    public SheetLayout? CurrentLayout => Sheet?.Analysis.Layout;
    internal SchemaWorkspace? GuessWorkspace => _workspace;
    public IReadOnlyList<string> KnownSheets => _workspace?.SheetNames.ToList() ?? [];

    /// <summary>A version to try edits on: the current one, or an empty one if the sheet has none yet.</summary>
    public SheetVersion ProbeVersion() => CurrentVersion is { } v ? v : new SheetVersion();

    /// <summary>Our flat names of this sheet, for picking a switch column.</summary>
    [ObservableProperty]
    private string _converterDescription = "";

    /// <summary>
    /// The values a column holds in the data, most common first, for filling in conditional cases.
    /// Empty if there is no data or the column does not hold numbers.
    /// </summary>
    public IReadOnlyList<(long Value, int Count)> ValuesOf(string flatName)
    {
        if (Sheet?.Formatter is not { } formatter || Sheet.Analysis.Ours is not { } ours)
            return [];
        var column = ours.Fields.Values.FirstOrDefault(f => f.Name == flatName)?.Column ?? -1;
        if (column < 0)
            return [];
        var t = formatter.Table;
        var counts = new Dictionary<long, int>();
        for (var r = 0; r < t.RowCount; r++)
        {
            switch (t.Get(r, column))
            {
                case bool b:
                    counts[b ? 1 : 0] = counts.GetValueOrDefault(b ? 1 : 0) + 1;
                    break;
                case IConvertible c when c is not string:
                    var v = c.ToInt64(System.Globalization.CultureInfo.InvariantCulture);
                    counts[v] = counts.GetValueOrDefault(v) + 1;
                    break;
            }
        }
        return counts
            .OrderByDescending(p => p.Value)
            .ThenBy(p => p.Key)
            .Select(p => (p.Key, p.Value))
            .ToList();
    }

    public IReadOnlyList<string> FlatNames =>
        Sheet
            ?.Analysis.Ours?.Fields.Values.OrderBy(f => f.Column)
            .Select(f => f.Name)
            .OfType<string>()
            .ToList()
        ?? [];

    public void MapArray(int column, string path, int[] dimensions, string name) =>
        Edit(
            $"Map '{name}' into '{path}'",
            v =>
                DefinitionEdits.FieldAt(v, column) is { } f
                    ? DefinitionEdits.MapArray(v, f, path, dimensions, name)
                    : "The array is gone."
        );

    public void DetachArray(int column, string name) =>
        Edit(
            $"Detach '{name}'",
            v =>
                DefinitionEdits.FieldAt(v, column) is { } f
                    ? DefinitionEdits.RemoveFromGroup(v, f, name)
                    : "The field is gone."
        );

    public void NewObject(IReadOnlyList<int> columns, string name) =>
        Edit($"New object '{name}'", v => DefinitionEdits.CreateObject(v, FieldsAt(v, columns), name));

    public void NewObjectArrayFromArrays(IReadOnlyList<int> columns, string name) =>
        Edit(
            $"New array of objects '{name}'",
            v => DefinitionEdits.CreateObjectArray(v, FieldsAt(v, columns), name)
        );

    public void NewObjectArray(
        IReadOnlyList<int> firstColumns,
        string name,
        int count,
        int stride,
        bool contiguous
    )
    {
        if (CurrentLayout is not { } layout)
            return;
        Edit(
            $"New array of objects '{name}'",
            v => DefinitionEdits.MakeObjectArray(v, layout, firstColumns, name, count, stride, contiguous)
        );
    }

    public void NewArray(int start, int count, int stride, string name)
    {
        if (CurrentLayout is not { } layout)
            return;
        Edit($"New array '{name}'", v => DefinitionEdits.MakeArray(v, layout, start, count, stride, name));
    }

    /// <summary>Stacks whole arrays into one with an extra dimension.</summary>
    public void StackArrays(IReadOnlyList<int> columns, string name) =>
        Edit($"New array '{name}'", v => DefinitionEdits.MakeRepeat(v, columns, name, ColumnCount));

    public void SetConverterText(IReadOnlyList<int> columns, string text)
    {
        if (_workspace == null)
            return;
        var known = _workspace.Layouts.Sheets.Keys.ToHashSet(StringComparer.Ordinal);
        Edit(
            "Converter",
            v =>
            {
                var fields = FieldsAt(v, columns);
                if (fields.Count == 0)
                    return "Name the column first.";
                foreach (var f in fields)
                    if (DefinitionEdits.SetConverter(v, f, text, known) is { } error)
                        return error;
                return null;
            }
        );
    }

    public void RenameField(int column, string name) =>
        Edit(
            $"Rename #{column}",
            v =>
                DefinitionEdits.FieldAt(v, column) is { } f
                    ? DefinitionEdits.RenameField(v, f, name)
                    : DefinitionEdits.NameColumn(v, column, name, ColumnCount)
        );

    public void RenameObject(string name)
    {
        EditGroupName = name;
        RenameGroup();
    }

    public void CutArrayHere(string secondName)
    {
        NewName = secondName;
        CutRepeatHere();
    }

    [RelayCommand]
    private void InsertSlot()
    {
        var column = SelectedColumn;
        if (column >= 0)
            Edit($"Insert slot at {column}", v => DefinitionEdits.InsertSlot(v, column, ColumnCount));
    }

    [RelayCommand]
    private void DeleteSlot()
    {
        var column = SelectedColumn;
        if (column >= 0)
            Edit($"Delete slot at {column}", v => DefinitionEdits.DeleteSlot(v, column, ColumnCount));
    }

    // ---------- structure (E3) ----------

    /// <summary>Columns of the selected rows; a header row stands for every column under it.</summary>
    public IReadOnlyList<int> SelectedColumns => Sheet == null ? [] : (
                Sheet.SelectedRows.Count > 0 ? Sheet.SelectedRows
                : Sheet.SelectedRow != null ? [Sheet.SelectedRow]
                : []
            ).SelectMany(r => r.Columns).Distinct().OrderBy(i => i).ToList();

    private static List<FieldDefinition> FieldsAt(SheetVersion v, IEnumerable<int> columns) =>
        columns.Select(c => DefinitionEdits.FieldAt(v, c)).OfType<FieldDefinition>().Distinct().ToList();

    private static string WithoutTrailingDigits(string name) =>
        name.TrimEnd('0', '1', '2', '3', '4', '5', '6', '7', '8', '9', '_');

    private string? TakeNewName(string what)
    {
        var name = NewName.Trim();
        if (name.Length > 0)
            return name;
        Status = $"{what}: type its name in the 'New name' box first.";
        return null;
    }

    [RelayCommand]
    private void SplitRepeat()
    {
        var column = SelectedColumn;
        if (column >= 0)
            Edit(
                "Split array",
                v =>
                    DefinitionEdits.FieldAt(v, column) is { } f
                        ? DefinitionEdits.SplitRepeat(v, f)
                        : "This column has no field."
            );
    }

    /// <summary>Cuts a 1-D array before the selected element; the second part takes the New name box (or Name2).</summary>
    [RelayCommand]
    private void CutRepeatHere()
    {
        var column = SelectedColumn;
        if (column < 0)
            return;
        var typed = NewName.Trim();
        Edit(
            "Cut array",
            v =>
            {
                if (DefinitionEdits.FieldAt(v, column) is not { } f)
                    return "This column has no field.";
                var second = typed.Length > 0 && typed != f.Name ? typed : f.Name + "2";
                return DefinitionEdits.SplitRepeatAt(v, f, column, second);
            }
        );
    }

    private string? SelectedGroupPath(SheetVersion v) =>
        Sheet?.SelectedRow is { IsHeader: true, GroupPath: { } path }
            ? path
            : DefinitionEdits.FieldAt(v, SelectedColumn)?.Group;

    [RelayCommand]
    private void Ungroup() =>
        Edit(
            "Dissolve object",
            v =>
                SelectedGroupPath(v) is { } p
                    ? DefinitionEdits.Ungroup(v, p)
                    : "The selected field is not in an object."
        );

    [RelayCommand]
    private void RenameGroup()
    {
        var name = EditGroupName;
        Edit(
            "Rename object",
            v =>
                SelectedGroupPath(v) is { } p
                    ? DefinitionEdits.RenameGroup(v, p, name)
                    : "The selected field is not in an object."
        );
    }

    [RelayCommand]
    private void RemoveFromGroup()
    {
        var columns = SelectedColumns;
        Edit(
            "Move out of object",
            v =>
            {
                var fields = FieldsAt(v, columns);
                if (fields.Count == 0)
                    return "No field selected.";
                foreach (var f in fields)
                    if (DefinitionEdits.RemoveFromGroup(v, f) is { } error)
                        return error;
                return null;
            }
        );
    }

    /// <summary>Renames every selected field to what the chosen source calls it (Ctrl+A first for the whole sheet).</summary>
    [RelayCommand]
    private void UseAliasName()
    {
        var source = SelectedAliasSource;
        if (source == null)
            return;
        var columns = SelectedColumns;
        var skipped = new List<string>();
        if (
            Edit(
                $"Use {source} names",
                v => DefinitionEdits.UseAliasNames(v, FieldsAt(v, columns), source, skipped)
            )
            && skipped.Count > 0
        )
            Status = EditError =
                $"Use {source} names: done, {skipped.Count} skipped: "
                + string.Join("; ", skipped.Take(3))
                + (skipped.Count > 3 ? " ..." : "");
    }

    // ---------- migration (E4) ----------

    private string? _oldDataLoaded;
    private Dictionary<string, DataSample>? _oldSamples;
    private GameExcel? _oldClient;

    /// <summary>Old data for one sheet from the configured sample file or old client, if any.</summary>
    private DataSample? OldSample(string sheet)
    {
        var path = OldDataPath.Trim().Trim('"');
        if (path.Length == 0)
            return null;
        if (_oldDataLoaded != path)
        {
            _oldClient?.Dispose();
            (_oldClient, _oldSamples) = (null, null);
            if (File.Exists(path))
                _oldSamples = DataSample.ReadFile(path).Samples;
            else if (Directory.Exists(path))
                _oldClient = new GameExcel(path);
            else
                throw new IOException($"Old data '{path}' is neither a sample file nor a client folder.");
            _oldDataLoaded = path;
        }
        if (_oldSamples != null)
            return _oldSamples.GetValueOrDefault(sheet);
        var header = _oldClient?.GetHeader(sheet);
        return header == null
            ? null
            : DataSample.FromGame(_oldClient!, sheet, (ExcelLanguage)header.Languages.FirstOrDefault());
    }

    /// <summary>Creates this layout's version from the best earlier one; what to check lands in the review list.</summary>
    [RelayCommand]
    private async Task MigrateAsync()
    {
        if (_workspace == null || _session == null || Sheet == null)
            return;
        var name = Sheet.Title;
        var analysis = _workspace.Analyze(name);
        if (analysis.Version != null || analysis.Definition == null)
        {
            Status =
                "Migrate: this sheet already has a version for this client, or no definition to migrate from.";
            return;
        }
        var original = Sheet;
        Status = $"Migrating {name}...";
        MigrationResult? result;
        try
        {
            var workspace = _workspace;
            result = await Task.Run(() =>
            {
                var old = OldSample(name);
                return VersionMigrator.MigrateSheet(
                    analysis.Definition,
                    Path.Combine(workspace.DefinitionsDirectory, "layouts"),
                    analysis.Layout,
                    old == null ? null : new Dictionary<uint, DataSample> { [old.Fingerprint] = old },
                    o => DataSample.FromGame(workspace.Excel, name, o.Language, o.Keys)
                );
            });
        }
        catch (Exception e)
            when (e is IOException or InvalidDataException or ArgumentException or UnauthorizedAccessException
            )
        {
            Status = "Migrate: " + e.Message;
            return;
        }
        if (Sheet != original)
            return;
        if (result == null)
        {
            Status =
                "Migrate: no earlier version has a layout snapshot (layouts/"
                + name
                + ".<fingerprint>.json).";
            return;
        }
        if (result.Version.Fields.Count == 0 && analysis.Definition.Versions.Any(v => v.Fields.Count > 0))
        {
            Status =
                "No fields aligned. Check the previous client or clear Old data to preview a type-only alignment.";
            return;
        }
        var migrated = result.Version;
        if (
            Edit(
                "Migrate",
                v =>
                {
                    v.DefaultColumn = migrated.DefaultColumn;
                    v.AliasSources = migrated.AliasSources;
                    v.ColumnAliases = migrated.ColumnAliases;
                    v.Fields = migrated.Fields;
                    v.Groups = migrated.Groups;
                    v.Review = migrated.Review;
                    return null;
                },
                keepAliases: true
            )
        )
        {
            Status =
                $"Migrated {name} from {result.FromFingerprint} ("
                + (
                    result.Mapping.RowsCompared > 0
                        ? $"{result.Mapping.RowsCompared} rows compared"
                        : "types only: set Old data for a better match"
                )
                + $"): {result.FieldsKept} fields kept, {result.FieldsSplit} split, {result.FieldsRemoved} removed, {result.NewColumnsUnnamed} new columns; "
                + $"{migrated.Review.Count} notes to review. Ctrl+Z undoes it.";
        }
    }

    [RelayCommand]
    private void MarkReviewed() =>
        Edit(
            "Mark reviewed",
            v =>
            {
                if (v.Review.Count == 0)
                    return "Nothing to review.";
                DefinitionEdits.RememberInferredNames(v);
                v.Review.Clear();
                return null;
            }
        );

    [RelayCommand]
    private void Undo()
    {
        if (_session != null && Sheet != null && _session.Undo(Sheet.Title))
        {
            RefreshSheet();
            Status = "Undone.";
        }
    }

    [RelayCommand]
    private void Redo()
    {
        if (_session != null && Sheet != null && _session.Redo(Sheet.Title))
        {
            RefreshSheet();
            Status = "Redone.";
        }
    }

    [RelayCommand]
    private void Save()
    {
        if (_session == null || Sheet == null)
            return;
        if (!FinishNames())
            return;
        if (!_session.IsDirty(Sheet.Title))
        {
            Status = HasUnsavedChanges
                ? $"No changes in {Sheet.Title}. {_session.DirtySheets.Count} other sheet(s) unsaved. Use Save all (Ctrl+Shift+S)."
                : "Nothing to save.";
            return;
        }
        var error = _session.Save(Sheet.Title);
        if (error != null)
            EditError = error;
        Status =
            error
            ?? $"Saved {Sheet.Title}."
                + (
                    HasUnsavedChanges
                        ? $" {_session.DirtySheets.Count} other sheet(s) unsaved. Use Save all (Ctrl+Shift+S)."
                        : ""
                );
        RefreshSheet();
    }

    [RelayCommand]
    private void SaveAll()
    {
        if (_session == null || _workspace == null)
            return;
        if (!FinishNames())
            return;
        var dirty = _session.DirtySheets.ToList();
        var errors = _session.SaveAll();
        if (errors.Count > 0)
            EditError = string.Join(" | ", errors);
        foreach (var name in dirty)
            _allSheets
                .FirstOrDefault(s => s.Name == name)
                ?.Update(_workspace.Analyze(name), _session.IsDirty(name));
        if (Sheet != null)
            Sheet.IsDirty = _session.IsDirty(Sheet.Title);
        OnPropertyChanged(nameof(HasUnsavedChanges));
        Status =
            errors.Count == 0
                ? $"Saved {dirty.Count} sheet(s)."
                : $"{dirty.Count - errors.Count} saved; " + string.Join(" | ", errors);
    }

    public void Dispose()
    {
        _sheetLoad?.Cancel();
        _workspace?.Dispose();
        _oldClient?.Dispose();
    }
}
