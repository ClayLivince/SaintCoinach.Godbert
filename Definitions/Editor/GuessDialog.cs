using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using SaintCoinach.Schema.Editing;
using SaintCoinach.Schema.GameData;
using SaintCoinach.Schema.Model;

namespace Godbert.Definitions.Editor;

internal static class GuessDialog
{
    // Keep the comparison independent of the editor grid and its column editing state.
    // Only visible rows are materialized. Bound the number of controls for very wide sheets.
    internal static Control DifferenceGrid(CellFormatter formatter, FieldGuess.Comparison data)
    {
        if (data.Headers.Length == 0)
            return Dialogs.Label("No varying properties.");
        const int pageSize = 24;
        var host = new DockPanel();
        var pages = new ComboBox
        {
            ItemsSource = Enumerable
                .Range(0, (data.Headers.Length + pageSize - 1) / pageSize)
                .Select(i =>
                    $"Columns {i * pageSize + 1} – {Math.Min((i + 1) * pageSize, data.Headers.Length)}"
                )
                .ToArray(),
            SelectedIndex = 0,
            IsVisible = data.Headers.Length > pageSize,
        };
        DockPanel.SetDock(pages, Dock.Top);
        host.Children.Add(pages);

        void RenderPage()
        {
            var grid = new DataGrid
            {
                AutoGenerateColumns = false,
                IsReadOnly = true,
                CanUserSortColumns = false,
                CanUserResizeColumns = true,
                RowHeight = 28,
                GridLinesVisibility = DataGridGridLinesVisibility.All,
            };
            void Add(string header, Func<FieldGuess.Comparison.Entry, string> read)
            {
                grid.Columns.Add(
                    new DataGridTemplateColumn
                    {
                        Header = header,
                        MinWidth = 100,
                        MaxWidth = 350,
                        CellTemplate = new FuncDataTemplate<FieldGuess.Comparison.Entry>(
                            (entry, _) =>
                            {
                                string text;
                                try
                                {
                                    text = read(entry);
                                }
                                catch (Exception e)
                                {
                                    text = e.Message;
                                }
                                var cell = new TextBlock
                                {
                                    Text = text,
                                    Margin = new Thickness(6, 3),
                                    TextTrimming = TextTrimming.CharacterEllipsis,
                                };
                                ToolTip.SetTip(cell, text);
                                return cell;
                            }
                        ),
                    }
                );
            }
            Add(
                "Row / object",
                entry =>
                {
                    var t = formatter.Table;
                    var sub = t.SubRowId(entry.Row) is { } id ? $".{id}" : "";
                    return $"{t.RowId(entry.Row)}{sub}  {entry.ObjectPath}";
                }
            );
            var start = Math.Max(0, pages.SelectedIndex) * pageSize;
            for (int c = start; c < Math.Min(start + pageSize, data.Headers.Length); c++)
            {
                var index = c;
                Add(data.Headers[c], entry => formatter.Format(entry.Row, entry.Columns[index]));
            }
            grid.FrozenColumnCount = 1;
            grid.ItemsSource = data.Rows;
            if (host.Children.Count > 1)
                host.Children.RemoveAt(1);
            host.Children.Add(grid);
        }
        RenderPage();
        pages.SelectionChanged += (_, _) => RenderPage();
        return host;
    }

    private sealed record MapOption(string Label, string Hint, string? Proposal)
    {
        public override string ToString() => Label;
    }

    public static async Task Show(
        Window owner,
        SaintCoinach.Schema.Editing.Workspace workspace,
        ExcelLanguage language,
        CellFormatter formatter,
        SheetVersion version,
        FieldDefinition field,
        Action<string>? apply
    )
    {
        var table = formatter.Table;
        var names = workspace.SheetNames.ToList();
        var status = Dialogs.Label("Scanning all rows…");
        var values = new ListBox();
        var detail = new ListBox
        {
            ItemTemplate = new FuncDataTemplate<string>(
                (text, _) => new SelectableTextBlock { Text = text, TextWrapping = TextWrapping.Wrap }
            ),
        };
        var scope = new ComboBox
        {
            ItemsSource = new[] { "Compare objects", "Compare whole rows" },
            SelectedIndex = field.Group == null ? 1 : 0,
            IsEnabled = field.Group != null,
        };
        var summary = Dialogs.Label("");
        var lower = new ContentControl
        {
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Stretch,
        };
        var controls = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            Children = { scope, summary },
        };
        var center = new Grid { RowDefinitions = new RowDefinitions("Auto,2*,Auto,3*"), RowSpacing = 6 };
        var split = new GridSplitter
        {
            Height = 5,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            ResizeDirection = GridResizeDirection.Rows,
        };
        Grid.SetRow(detail, 1);
        Grid.SetRow(split, 2);
        Grid.SetRow(lower, 3);
        center.Children.Add(controls);
        center.Children.Add(detail);
        center.Children.Add(split);
        center.Children.Add(lower);
        var target = new AutoCompleteBox
        {
            ItemsSource = names,
            MinimumPrefixLength = 0,
            PlaceholderText = "Sheet name",
            Width = 195,
        };
        var add = new Button { Content = "Test", IsEnabled = false };
        var skip = new CheckBox
        {
            Content = "Ignore ID 0",
            IsChecked = true,
            IsEnabled = false,
        };
        var hide = new CheckBox { Content = "Only matches" };
        var switches = new AutoCompleteBox
        {
            ItemsSource = version
                .Fields.Where(f => f != field && (f.Group == null || f.Group == field.Group))
                .Select(f => f.Name)
                .Distinct()
                .Order()
                .ToList(),
            MinimumPrefixLength = 0,
            PlaceholderText = "Switch field",
            Width = 158,
            Text = field.Converter.SwitchColumn,
        };
        var targetKey = new TextBox { PlaceholderText = "Target key (blank = Row ID)" };
        var map = new Button { Content = "Guess Map", IsEnabled = false };
        var branches = new ListBox { Height = 150, IsVisible = false };
        var accept = new Button { Content = "Add selected case", IsVisible = false };
        var mapHint = Dialogs.Label("Test a sheet by switch value.", true);
        var results = new StackPanel { Spacing = 6 };
        var links = new StackPanel
        {
            Spacing = 6,
            Children =
            {
                Dialogs.Label("Link candidates · distinct IDs"),
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 6,
                    Children = { target, add },
                },
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 4,
                    Children = { switches, map },
                },
                targetKey,
                mapHint,
                branches,
                accept,
                skip,
                hide,
                Dialogs.Label("A match only confirms that every tested ID exists.", true),
            },
        };
        var right = new StackPanel { Spacing = 6 };
        right.Children.Add(links);
        right.Children.Add(results);
        var sidebar = new ScrollViewer { Content = right };
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("165,*,290"), ColumnSpacing = 12 };
        Grid.SetColumn(center, 1);
        Grid.SetColumn(sidebar, 2);
        grid.Children.Add(values);
        grid.Children.Add(center);
        grid.Children.Add(sidebar);
        var body = new DockPanel { Margin = new Thickness(14) };
        DockPanel.SetDock(status, Dock.Top);
        body.Children.Add(status);
        body.Children.Add(grid);
        var w = new Window
        {
            Title =
                $"GuessType · {field.Group?.Replace('/', '.')}{(field.Group == null ? "" : ".")}{field.Name}",
            Width = 1260,
            Height = 760,
            MinWidth = 780,
            MinHeight = 400,
            Content = body,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
        };
        using var life = new CancellationTokenSource();
        var token = life.Token;
        CancellationTokenSource? selection = null;
        w.Closed += (_, _) => life.Cancel();
        var candidates = new List<string> { "Item", "Action", "Status", "TerritoryType", "Level" };
        var rows = new Dictionary<string, (TextBlock Label, bool Passed)>();
        void Filter()
        {
            foreach (var row in rows.Values)
                row.Label.IsVisible = hide.IsChecked != true || row.Passed;
        }
        hide.IsCheckedChanged += (_, _) => Filter();

        async Task Test(FieldGuess guess, IEnumerable<string> sheets)
        {
            add.IsEnabled = skip.IsEnabled = false;
            var ignore = skip.IsChecked == true;
            try
            {
                foreach (var sheet in sheets)
                {
                    token.ThrowIfCancellationRequested();
                    var label = Dialogs.Label(sheet + " …");
                    results.Children.Add(label);
                    var passed = false;
                    try
                    {
                        var match = await Task.Run(
                            () => guess.Check(workspace.GetTable(sheet, language), ignore, token),
                            token
                        );
                        passed = match.Total > 0 && match.Hits == match.Total;
                        label.Text =
                            match.Total == 0
                                ? $"{sheet} · no IDs"
                                : $"{(passed ? "✓" : "✗")} {sheet}   {match.Hits}/{match.Total}"
                                    + (passed ? "" : $"   missing {match.Missing}");
                        if (match.Total > 0)
                            label.Foreground = passed ? Dialogs.Good : Dialogs.Bad;
                    }
                    catch (Exception e) when (e is not OperationCanceledException)
                    {
                        label.Text = $"{sheet} · {e.Message}";
                    }
                    rows[sheet] = (label, passed);
                    Filter();
                }
            }
            catch (OperationCanceledException) { }
            finally
            {
                add.IsEnabled = skip.IsEnabled = true;
            }
        }

        w.Opened += async (_, _) =>
        {
            try
            {
                var guess = await Task.Run(() => new FieldGuess(table, version, field, token), token);
                token.ThrowIfCancellationRequested();
                status.Text =
                    $"{table.RowCount:N0} rows × {field.ElementCount} per row   ·   {guess.Values.Count:N0} distinct values   ·   Select a value to compare matches";
                async void Refresh(object? sender, SelectionChangedEventArgs args)
                {
                    selection?.Cancel();
                    var i = values.SelectedIndex;
                    if (i < 0)
                        return;
                    using var request = CancellationTokenSource.CreateLinkedTokenSource(token);
                    selection = request;
                    var whole = scope.SelectedIndex == 1;
                    summary.Text = "";
                    lower.IsVisible = false;
                    lower.Content = null;
                    detail.ItemsSource = new[] { "Comparing…" };
                    try
                    {
                        var data = await Task.Run(
                            () => guess.Compare(guess.Values[i], whole, request.Token, formatter),
                            request.Token
                        );
                        if (request.IsCancellationRequested)
                            return;
                        summary.Text =
                            $"{data.Rows.Count:N0} {(whole ? "rows" : "objects")} · {data.Shared.Length} shared · {data.Headers.Length} varying";
                        detail.ItemsSource =
                            data.Shared.Length == 0 ? new[] { "No shared properties." } : data.Shared;
                        detail.ScrollIntoView(0);
                        lower.Content = DifferenceGrid(formatter, data);
                        lower.IsVisible = true;
                    }
                    catch (OperationCanceledException) { }
                    catch (Exception e)
                    {
                        if (!request.IsCancellationRequested)
                            detail.ItemsSource = new[] { e.Message };
                    }
                    finally
                    {
                        if (selection == request)
                            selection = null;
                    }
                }
                values.SelectionChanged += Refresh;
                scope.SelectionChanged += Refresh;
                values.ItemsSource = guess
                    .Values.Select(v => $"{v.Count:N0} ×   {FieldGuess.Text(v.Raw)}")
                    .ToList();
                if (guess.Values.Count > 0)
                    values.SelectedIndex = 0;
                map.IsEnabled = true;
                string? proposal = null;
                accept.Click += (_, _) =>
                {
                    if (proposal == null || apply == null)
                        return;
                    w.Close();
                    apply(proposal);
                };
                void ResetMap()
                {
                    proposal = null;
                    branches.IsVisible = accept.IsVisible = false;
                    mapHint.Text = "Test a sheet by switch value.";
                }
                switches.TextChanged += (_, _) => ResetMap();
                targetKey.TextChanged += (_, _) => ResetMap();
                target.TextChanged += (_, _) => ResetMap();
                skip.IsCheckedChanged += (_, _) => ResetMap();
                branches.SelectionChanged += (_, _) =>
                {
                    proposal = null;
                    accept.IsVisible = false;
                    if (branches.SelectedItem is not MapOption option)
                        return;
                    mapHint.Text = option.Hint;
                    proposal = option.Proposal;
                    accept.IsVisible = proposal != null && apply != null;
                };
                map.Click += async (_, _) =>
                {
                    ResetMap();
                    var key = switches.Text?.Trim();
                    var sheet = names.Find(n =>
                        n.Equals(target.Text?.Trim(), StringComparison.OrdinalIgnoreCase)
                    );
                    if (sheet == null || string.IsNullOrEmpty(key))
                    {
                        mapHint.Text = "Choose a switch field and target sheet.";
                        return;
                    }
                    var ignore = skip.IsChecked == true;
                    var columnName = string.IsNullOrWhiteSpace(targetKey.Text) ? null : targetKey.Text.Trim();
                    map.IsEnabled = targetKey.IsEnabled = target.IsEnabled = switches.IsEnabled = false;
                    mapHint.Text = "Checking branches…";
                    try
                    {
                        var matches = await Task.Run(
                            () =>
                            {
                                int? column = null;
                                if (columnName != null)
                                {
                                    var targetField = workspace
                                        .Analyze(sheet)
                                        .Version?.Fields.FirstOrDefault(f =>
                                            f.Name == columnName && f.Group == null && f.ElementCount == 1
                                        );
                                    if (targetField == null)
                                        throw new ArgumentException(
                                            "Choose a scalar key on the target sheet."
                                        );
                                    column = targetField.Column;
                                }
                                return guess.CheckMap(
                                    key,
                                    workspace.GetTable(sheet, language),
                                    ignore,
                                    token,
                                    column
                                );
                            },
                            token
                        );
                        token.ThrowIfCancellationRequested();
                        if (ignore != (skip.IsChecked == true))
                            return;
                        var existing = field.Converter;
                        var options = matches
                            .Select(b =>
                            {
                                var hit = b.Match.Hits == b.Match.Total && b.Match.Total > 0;
                                var old = existing.Cases.FirstOrDefault(c => c.Value == b.Key);
                                var label =
                                    $"{(hit ? "✓" : "✗")} {b.Key} · {b.Match.Hits}/{b.Match.Total} IDs · {b.Occurrences} occurrences";
                                if (old != null && existing.SwitchColumn == key)
                                    return new MapOption(
                                        label,
                                        "Already mapped to " + string.Join("/", old.Targets),
                                        null
                                    );
                                if (!hit)
                                    return new MapOption(label, $"Missing {b.Match.Missing}", null);
                                if (
                                    apply == null
                                    || existing.Kind != ConverterKind.None
                                        && (
                                            existing.Kind != ConverterKind.Conditional
                                            || existing.SwitchColumn != key
                                        )
                                )
                                    return new MapOption(
                                        label,
                                        "Name the field first or edit its existing converter manually.",
                                        null
                                    );
                                var next = new ConverterInfo
                                {
                                    Kind = ConverterKind.Conditional,
                                    SwitchColumn = key,
                                    Cases =
                                    [
                                        .. existing.Cases.Where(c => c.Value != -1),
                                        new ConditionalCase(b.Key, [sheet], columnName),
                                        .. existing.Cases.Where(c => c.Value == -1),
                                    ],
                                };
                                return new MapOption(
                                    label,
                                    $"Add {key} = {b.Key} → {sheet}? Verify meaning before applying.",
                                    next.ToString()
                                );
                            })
                            .ToList();
                        branches.ItemsSource = options;
                        branches.IsVisible = options.Count > 0;
                        mapHint.Text = $"{options.Count} branches · {sheet} · select to inspect";
                    }
                    catch (OperationCanceledException) { }
                    catch (Exception e)
                    {
                        mapHint.Text = e.Message;
                    }
                    finally
                    {
                        map.IsEnabled = targetKey.IsEnabled = target.IsEnabled = switches.IsEnabled = true;
                    }
                };
                add.Click += async (_, _) =>
                {
                    var sheet = names.Find(n =>
                        n.Equals(target.Text?.Trim(), StringComparison.OrdinalIgnoreCase)
                    );
                    if (sheet == null)
                    {
                        target.Text = "";
                        target.PlaceholderText = "Choose a valid sheet";
                        return;
                    }
                    if (candidates.Contains(sheet))
                        return;
                    candidates.Add(sheet);
                    await Test(guess, [sheet]);
                };
                skip.IsCheckedChanged += async (_, _) =>
                {
                    rows.Clear();
                    results.Children.Clear();
                    await Test(guess, candidates);
                };
                await Test(guess, candidates);
            }
            catch (OperationCanceledException) { }
            catch (Exception e)
            {
                status.Text = e.Message;
            }
        };
        await w.ShowDialog(owner);
    }
}
