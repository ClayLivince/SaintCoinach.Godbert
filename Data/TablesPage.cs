using Avalonia.Controls.Templates;
using Godbert.Controls;
using Godbert.Desktop;
using Godbert.Versions;
using Godbert.Workspace;

namespace Godbert.Data;

sealed partial class TablesPage : PageBase
{
    const int Rows = 128,
        Columns = 32;
    readonly ListBox list = new();
    readonly DataGrid grid = new()
    {
        IsReadOnly = true,
        AutoGenerateColumns = false,
        CanUserResizeColumns = true,
        CanUserSortColumns = false,
        RowHeight = 33,
        FrozenColumnCount = 0,
    };
    readonly TextBox query = CreateTextBox(UiText.Data_FindValueOrRow),
        sheets = CreateTextBox(UiText.Data_FindSheet);
    readonly CheckBox raw = new() { Content = UiText.Data_Raw },
        offsets = new() { Content = UiText.Data_Offsets },
        sorted = new() { Content = UiText.Data_ByOffset };
    readonly TextBlock count = CreateLabel("", 13, Muted),
        fieldCount = CreateLabel("", 13, Muted);
    readonly TextBox inspect = CreateOutputBox();
    readonly string[] names;
    readonly InlineDiff diff;
    HashSet<string>? oldSheets,
        oldRows;
    bool relisting;

    Sheet? sheet;
    RowKey[] rows = [];
    Field[] filtered = [];

    public (string, int?) Location => (sheet?.Name ?? "Item", (grid.SelectedItem as GridRow)?.Key.Row);

    public TablesPage(Shell w, string target, int? key, TableViewState? previousView = null)
        : base(w)
    {
        resume = previousView;
        diff = new InlineDiff(w, "data", UiText.Data_AllData, UiText.Data_NewSheets, UiText.Data_NewRows);
        if (key != null && diff.Mode is 1 or 2 && !w.IsNavigatingHistory)
            diff.ShowAll();
        names = ClientSession
            .Excel.InstalledSheets.OrderBy(n => n.Contains('/') || n.Contains('\\'))
            .ThenBy(n => n, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (!names.Contains(target))
        {
            target = names.FirstOrDefault() ?? "";
            key = null;
        }
        bool starOnly = false;
        Dictionary<string, long> additions = new();
        void List()
        {
            relisting = true;
            try
            {
                var active = list.SelectedItem as string ?? sheet?.Name ?? target;
                var stars = OwnerWindow.Preferences.Bookmarks.ToHashSet(StringComparer.OrdinalIgnoreCase);
                list.ItemsSource = names
                    .Where(n =>
                        (
                            diff.Mode switch
                            {
                                1 => oldSheets != null && !oldSheets.Contains(n),
                                2 => additions.GetValueOrDefault(n) > 0,
                                _ => true,
                            }
                        )
                        && Included(VersionKind.Sheets, "EXH", n)
                        && (!starOnly || stars.Contains(n))
                        && n.Contains(sheets.Text ?? "", StringComparison.OrdinalIgnoreCase)
                    )
                    .OrderByDescending(stars.Contains)
                    .ToArray();
                if (list.Items.Contains(active))
                    list.SelectedItem = active;
            }
            finally
            {
                relisting = false;
            }
        }
        var favorites = new Button();
        Glyph.Set(favorites, "\uF005", UiText.Data_ShowStarredSheets);
        favorites.Foreground = Muted;
        favorites.Click += (_, _) =>
        {
            starOnly = !starOnly;
            favorites.Foreground = starOnly ? Gold : Muted;
            favorites.Background = starOnly ? NavActive : Brushes.Transparent;
            ToolTip.SetTip(favorites, starOnly ? UiText.Data_ShowAllSheets : UiText.Data_ShowStarredSheets);
            List();
        };
        sheets.TextChanged += (_, _) => List();
        list.SelectionChanged += (_, _) =>
        {
            if (!relisting && list.SelectedItem is string name)
                RunOperation(() => Load(name, null));
        };
        list.Classes.Add("sheets");
        ScrollViewer.SetAllowAutoHide(list, false);
        list.ItemTemplate = new FuncDataTemplate<string>(
            (name, _) =>
            {
                if (name == null)
                    return null;
                bool saved = OwnerWindow.Preferences.Bookmarks.Contains(name);
                var star = new Button();
                void UpdateStar()
                {
                    Glyph.Set(star, "\uF005", saved ? UiText.Data_RemoveStar : UiText.Data_StarSheet);
                    star.Content = Glyph.Symbol("\uF005", 12);
                    star.Width = 18;
                    star.Height = 20;
                    star.MinHeight = star.MinWidth = 0;
                    star.Background = Brushes.Transparent;
                    star.Foreground = saved ? Gold : Muted;
                    star.IsVisible = saved;
                }
                UpdateStar();
                var n = additions.GetValueOrDefault(name);
                bool fresh = oldSheets != null && !oldSheets.Contains(name);
                var line = GridWithColumns(
                    "Auto,*,Auto",
                    star,
                    CreateLabel(name, 13),
                    CreateLabel(n > 0 ? $"+{n:N0}" : "", 12, ColorOf("#77E5AC"))
                );
                line.ColumnSpacing = 4;
                var bg = new Border
                {
                    Child = line,
                    Padding = new(4, 0, 6, 0),
                    Background = fresh ? Added : Brushes.Transparent,
                };
                bg.PointerEntered += (_, _) => star.IsVisible = true;
                bg.PointerExited += (_, _) => star.IsVisible = saved;
                star.Click += (_, e) =>
                {
                    e.Handled = true;
                    if (!OwnerWindow.Preferences.Bookmarks.Remove(name))
                        OwnerWindow.Preferences.Bookmarks.Add(name);
                    OwnerWindow.Preferences.Save();
                    saved = OwnerWindow.Preferences.Bookmarks.Contains(name);
                    UpdateStar();
                    star.IsVisible = true;
                    List();
                };
                ToolTip.SetTip(
                    line.Children[1],
                    name
                        + (fresh ? UiText.Data_NewSheet : "")
                        + (n > 0 ? string.Format(UiText.Data_NewRowCount, n) : "")
                );
                return bg;
            }
        );
        var left = CreateCard(GridWithRows("Auto,*", GridWithColumns("*,Auto", sheets, favorites), list), 8);
        ToolTip.SetTip(query, UiText.Data_SearchValuesInTheDisplayedColumnsOr);
        Glyph.Set(choose, "\uF06E", UiText.Data_ChooseColumnsToDisplayAndSearch);
        OnEnterPressed(query, () => RunOperation(Search));
        choose.Click += (_, _) => RunOperation(ChooseColumns);
        void Refresh()
        {
            if (!restoring)
                RunOperation(Search);
        }
        raw.IsCheckedChanged += (_, _) => Refresh();
        sorted.IsCheckedChanged += (_, _) => Refresh();
        offsets.IsCheckedChanged += (_, _) =>
        {
            if (!restoring)
                RunOperation(() => Show());
        };
        var actions = CreateActionMenu(
            UiText.Common_Table,
            (UiText.Data_InspectRow, () => RunOperation(InspectRow)),
            (UiText.Common_EditSchema, () => OwnerWindow.OpenEditor(sheet?.Name)),
            (UiText.Data_ExportFilteredCsv, () => RunOperation(Export)),
            (
                UiText.Data_ExportCsv,
                () =>
                {
                    if (sheet is { } m)
                        RunOperation(() => SaveCsv(m));
                }
            ),
            (
                UiText.Data_ExportJson,
                () =>
                {
                    if (sheet is { } m)
                        RunOperation(() => SaveJson(m));
                }
            )
        );
        var tools = GridWithColumns(
            "*,Auto,Auto,Auto",
            query,
            choose,
            Glyph.Button("\uF002", UiText.Common_Search, Refresh),
            actions
        );
        var options = GridWithColumns(
            "*,Auto",
            HorizontalStack(raw, offsets, sorted),
            HorizontalStack(count, fieldCount)
        );
        var copy = Glyph.Button("\uF0C5", UiText.Data_CopyCellValue, () => OwnerWindow.Copy(inspect.Text));
        var info = GridWithColumns("*,Auto", inspect, copy);
        var side = new GridSplitter
        {
            ResizeDirection = GridResizeDirection.Columns,
            Width = 5,
            Background = PanelBg,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        var bottom = new GridSplitter
        {
            ResizeDirection = GridResizeDirection.Rows,
            Height = 5,
            Background = PanelBg,
            VerticalAlignment = VerticalAlignment.Stretch,
        };
        var right = GridWithRows(
            "Auto,Auto,*,5,55",
            tools,
            options,
            GridWithRows("Auto,*", groups, surface),
            bottom,
            info
        );
        right.RowSpacing = 3;
        right.RowDefinitions[2].MinHeight = 100;
        right.RowDefinitions[4].MinHeight = 36;
        var body = GridWithColumns("218,5,*", left, side, right);
        body.ColumnSpacing = 4;
        body.ColumnDefinitions[0].MinWidth = 165;
        body.ColumnDefinitions[2].MinWidth = 420;
        View = body;
        InitializeGrid();
        string? countingFile = null;
        string lastTarget = target;
        bool pendingCounts = false;
        CancellationTokenSource? counting = null;
        void Compare()
        {
            var previous = sheet?.Name ?? list.SelectedItem as string ?? lastTarget;
            var before = diff.Baseline;
            if (before != null && before.File != countingFile)
            {
                countingFile = before.File;
                counting?.Cancel();
                counting?.Dispose();
                counting = CancellationTokenSource.CreateLinkedTokenSource(Lifetime.Token);
                var token = counting.Token;
                additions = new();
                oldSheets = VersionStore.ReadIds(before, VersionKind.Sheets, "EXH", token, out _);
                if (
                    OwnerWindow.RowCounts is { } cached
                    && cached.Current == diff.Current?.File
                    && cached.Prior == before.File
                )
                {
                    additions = cached.Counts;
                    pendingCounts = false;
                }
                else
                {
                    pendingCounts = true;
                    RunOperation(CountRows);
                }
                async Task CountRows()
                {
                    Dictionary<string, long> result;
                    try
                    {
                        result = await Task.Run(
                            () =>
                                diff.Current is { } current
                                    ? VersionStore.Counts(current, before, VersionKind.Rows, token)
                                    : LiveCounts(before, token),
                            token
                        );
                    }
                    catch (Exception) when (token.IsCancellationRequested)
                    {
                        return;
                    }
                    if (token.IsCancellationRequested)
                        return;
                    if (diff.Current is { } source)
                        OwnerWindow.RowCounts = (source.File, before.File, result);
                    pendingCounts = false;
                    additions = result;
                    if (diff.Mode == 2)
                        Compare();
                    else
                        List();
                    if (list.SelectedItem is { } active)
                        list.ScrollIntoView(active);
                }
            }
            if (diff.Mode == 2 && pendingCounts)
            {
                lastTarget = previous;
                List();
                OwnerWindow.SetStatus(UiText.Data_CountingNewRows);
                return;
            }
            List();
            relisting = true;
            try
            {
                list.SelectedItem = list.Items.Contains(previous)
                    ? previous
                    : list.Items.Cast<string>().FirstOrDefault();
                if (list.SelectedItem is { } active)
                    list.ScrollIntoView(active);
            }
            finally
            {
                relisting = false;
            }
            if (list.SelectedItem is not string name)
            {
                SaveLayout();
                Work.Cancel();
                ClearPins();
                sheet = null;
                grid.ItemsSource = null;
                grid.Columns.Clear();
                count.Text = fieldCount.Text = "";
                inspect.Text = "";
                groups.Children.Clear();
                groups.Height = 0;
                return;
            }
            lastTarget = name;
            var focus = name == target ? key : null;
            key = null;
            if (sheet?.Name == name)
            {
                if (compared?.File != before?.File)
                    RunOperation(Search);
                else
                    OwnerWindow.SetStatus(name + "   ·   " + sheet.Status);
            }
            else
                RunOperation(() => Load(name, focus));
        }
        diff.Changed += Compare;
        Compare();
    }

    Dictionary<string, long> LiveCounts(Snapshot before, CancellationToken token)
    {
        var result = new Dictionary<string, long>();
        foreach (var name in names)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var prior = VersionStore.ReadIds(before, VersionKind.Rows, name, token, out _);
                result[name] = ClientInventory
                    .Keys(ClientSession.GameData.GetRawSheet(name), token)
                    .LongCount(k => !prior.Contains(new RowKey(k.Row, k.Sub).ToString()));
            }
            catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException))
            {
                Settings.Log($"{name}: {ex.Message}");
            }
        }
        return result;
    }

    (string File, string Name)? compared;

    async Task CompareRows(Sheet model, CancellationToken ct)
    {
        if (diff.Baseline is not { } before)
        {
            oldRows = null;
            compared = null;
            changes.Clear();
            return;
        }
        if (compared == (before.File, model.Name))
            return;
        bool incomplete = false;
        var clients = OwnerWindow.Preferences.Clients.ToArray();
        var (keys, fields) = await Task.Run(
            () =>
                (
                    VersionStore.ReadIds(before, VersionKind.Rows, model.Name, ct, out incomplete),
                    CompareColumns(before, model, clients, ct)
                ),
            ct
        );
        ct.ThrowIfCancellationRequested();
        compared = (before.File, model.Name);
        oldRows = keys;
        changes = fields;
        diff.Status(model.Name, incomplete);
    }

    async Task Load(string name, int? id)
    {
        var ct = BeginOperation(string.Format(UiText.Data_Opening, name));
        SaveLayout();
        sheet = null;
        grid.ItemsSource = null;
        inspect.Text = "";
        var model = await Task.Run(() => new Sheet(ClientSession, name, ct), ct);
        ct.ThrowIfCancellationRequested();
        await CompareRows(model, ct);
        ct.ThrowIfCancellationRequested();
        sheet = model;
        rows = Restrict(model.Name, model.Keys);
        filtered = model.Fields;
        var view = resume;
        resume = null;
        LoadLayout(model);
        query.Text = view?.Query ?? "";
        if (view != null)
        {
            restoring = true;
            try
            {
                raw.IsChecked = view.Raw;
                offsets.IsChecked = view.Offsets;
                sorted.IsChecked = view.Sorted;
            }
            finally
            {
                restoring = false;
            }
        }
        filtered = VisibleFields(model);
        if (view != null && view.Query.Length > 0)
        {
            var fs = filtered;
            var matches = await Task.Run(() => model.Search(view.Query, fs, view.Raw, ct), ct);
            ct.ThrowIfCancellationRequested();
            rows = Restrict(name, matches);
        }
        int index =
            Initial is { Kind: VersionKind.Rows } row && row.Scope == name
                ? Array.FindIndex(rows, r => r.ToString() == row.Id)
            : id == null ? -1
            : Array.FindIndex(rows, r => r.Row == id);

        await Show(index, view);
    }

    RowKey[] Restrict(string sheetName, RowKey[] keys) =>
        VersionFilter is { Kind: VersionKind.Rows } f && f.Scope == sheetName
            ? keys.Where(k => f.Keys.Contains(k.ToString())).ToArray()
            : keys;

    internal override Task<VersionKey?> VersionItem() =>
        Task.FromResult<VersionKey?>(
            sheet == null ? null
            : grid.SelectedItem is GridRow row ? new(VersionKind.Rows, sheet.Name, row.Key.ToString())
            : new(VersionKind.Sheets, "EXH", sheet.Name)
        );

    async Task Search()
    {
        if (sheet is not { } model)
            return;
        var ct = BeginOperation(string.Format(UiText.Data_Searching, model.Name));
        string q = query.Text?.Trim() ?? "";
        var fs = VisibleFields(model);
        bool physical = raw.IsChecked == true;
        await CompareRows(model, ct);
        ct.ThrowIfCancellationRequested();
        var result = await Task.Run(() => Restrict(model.Name, model.Search(q, fs, physical, ct)), ct);
        ct.ThrowIfCancellationRequested();
        filtered = fs;
        rows = result;
        await Show();
    }

    readonly SemaphoreSlim thumbs = new(2, 2);

    Image Thumbnail(int id)
    {
        var img = new Image
        {
            Width = 27,
            Height = 27,
            Stretch = Stretch.Uniform,
            Margin = new(4, 0),
        };
        Bitmap? visible = null;
        CancellationTokenSource? work = null;
        img.DetachedFromVisualTree += (_, _) =>
        {
            work?.Cancel();
            img.Source = null;
            visible?.Dispose();
            visible = null;
        };
        img.AttachedToVisualTree += async (_, _) =>
        {
            using var own = work = CancellationTokenSource.CreateLinkedTokenSource(Lifetime.Token);
            var token = own.Token;
            try
            {
                await Task.Delay(90, token);
                await thumbs.WaitAsync(token);
                try
                {
                    bool hr = OwnerWindow.Preferences.HighRes,
                        hq = OwnerWindow.Preferences.Hq;
                    var p = await Task.Run(
                        () => Pictures.LoadIcon(ClientSession, id, hr, hq, 40, token),
                        token
                    );
                    if (!token.IsCancellationRequested)
                        img.Source = visible = p.Bitmap();
                }
                finally
                {
                    thumbs.Release();
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            { /* Leave missing icons blank. */
            }
            finally
            {
                if (ReferenceEquals(work, own))
                    work = null;
            }
        };
        return img;
    }

    sealed record Entry(Field Field, Cell Value);

    async Task InspectRow()
    {
        if (sheet is not { } model || grid.SelectedItem is not GridRow row)
        {
            OwnerWindow.SetStatus(UiText.Data_SelectARowFirst);
            return;
        }
        var ct = BeginOperation(UiText.Data_ResolvingAllFields);
        var entries = await Task.Run(
            () =>
                model
                    .Fields.Select(f =>
                    {
                        ct.ThrowIfCancellationRequested();
                        return new Entry(f, model.Read(row.Key, f, false));
                    })
                    .ToArray(),
            ct
        );
        ct.ThrowIfCancellationRequested();
        var search = CreateTextBox(UiText.Data_FilterByFieldRawValueOrResolved);
        var details = CreateOutputBox();
        var values = new ListBox
        {
            ItemTemplate = new FuncDataTemplate<Entry>(
                (e, _) =>
                    e == null
                        ? null
                        : GridWithColumns(
                            "78,2*,*,2*",
                            CreateLabel($"{e.Field.Column}  +{e.Field.Offset:X}", 12, Muted),
                            CreateLabel(e.Field.Name, 13),
                            CreateLabel(Truncate(e.Value.Raw, 120), 13, Muted),
                            CreateLabel(
                                Truncate(e.Value.Text, 180),
                                13,
                                e.Value.Target != null || e.Value.Icon != null ? Accent : Ink
                            )
                        )
            ),
        };
        var dialog = new Window
        {
            Title = string.Format(UiText.Data_RowFieldCount, model.Name, row.Key, entries.Length),
            Width = 990,
            Height = 720,
            MinWidth = 650,
            MinHeight = 420,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
        };
        void Follow()
        {
            if (values.SelectedItem is not Entry e)
                return;
            if (e.Value.Target is string name)
            {
                dialog.Close();
                OwnerWindow.OpenSheet(name, e.Value.Id);
            }
            else if (e.Value.Icon is { } ic)
            {
                dialog.Close();
                OwnerWindow.Navigate(PageId.Icons, ic.Id.ToString());
            }
        }
        values.DoubleTapped += (_, _) => Follow();
        values.SelectionChanged += (_, _) =>
        {
            details.Text = values.SelectedItem is Entry e
                ? string.Format(
                    UiText.Data_FieldDetails,
                    e.Field.Name,
                    e.Field.Type,
                    e.Field.Column,
                    e.Field.Offset,
                    e.Value.Raw,
                    e.Value.Text
                )
                : "";
        };
        search.TextChanged += (_, _) =>
        {
            bool Match(string text) => text.Contains(search.Text ?? "", StringComparison.OrdinalIgnoreCase);
            values.ItemsSource = entries
                .Where(e => Match(e.Field.Name) || Match(e.Value.Raw) || Match(e.Value.Text))
                .ToArray();
        };
        values.ItemsSource = entries;
        dialog.Content = CreateCard(
            GridWithRows(
                "Auto,Auto,*,108",
                GridWithColumns(
                    "*,Auto,Auto",
                    search,
                    CreateButton(
                        UiText.Data_CopyRaw,
                        () => OwnerWindow.Copy((values.SelectedItem as Entry)?.Value.Raw)
                    ),
                    CreateButton(
                        UiText.Data_CopyResolved,
                        () => OwnerWindow.Copy((values.SelectedItem as Entry)?.Value.Text)
                    )
                ),
                GridWithColumns(
                    "78,2*,*,2*",
                    CreateLabel(UiText.Data_ColumnAndOffset, 12, Accent),
                    CreateLabel(UiText.Data_Field),
                    CreateLabel(UiText.Data_Raw),
                    CreateLabel(UiText.Data_Resolved)
                ),
                values,
                details
            )
        );
        OwnerWindow.SetStatus($"{model.Name}   #{row.Key}");
        await dialog.ShowDialog(OwnerWindow);
    }

    async Task Export()
    {
        if (
            sheet is not { } model
            || await OwnerWindow.ChooseSavePath(model.Name + ".csv") is not string path
        )
            return;
        var ct = BeginOperation(UiText.Data_ExportingFilteredRowsAndFields);
        bool physical = raw.IsChecked == true;
        var keys = rows;
        var fs = filtered;
        await Task.Run(() => model.Export(path, keys, fs, physical, ct), ct);
        OwnerWindow.SetStatus(string.Format(UiText.Common_FileSaved, path));
    }

    public override void Dispose()
    {
        SaveLayout();
        resetGesture?.Invoke();
        base.Dispose();
        grid.ItemsSource = null;
    }
}
