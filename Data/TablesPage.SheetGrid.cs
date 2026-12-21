using System.Collections.ObjectModel;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.VisualTree;

namespace Godbert.Data;

sealed partial class TablesPage
{
    sealed record Column(Field Field, string[] Labels, string[] Groups, bool Folded, int Position);

    readonly Canvas groups = new() { Height = 0, ClipToBounds = true };
    readonly HashSet<string> collapsed = new();
    ObservableCollection<GridRow> items = new();
    Column[] columns = [];
    ScrollBar? horizontal;
    bool rawMode,
        queued,
        adding;
    double[] widths = [];
    double lastOffset = -1;

    void InitializeGrid()
    {
        surface.Children.Add(grid);
        surface.Children.Add(sticky);
        InitColumnSelection();
        InitArea();
        grid.GridLinesVisibility = DataGridGridLinesVisibility.All;
        grid.HorizontalGridLinesBrush = grid.VerticalGridLinesBrush = ColorOf("#19FFFFFF");
        grid.CanUserReorderColumns = false;
        grid.LoadingRow += (_, e) =>
        {
            if (e.Row.DataContext is not GridRow r || sheet is not { } model)
                return;
            e.Row.Background = NewRow(r) ? Added : Brushes.Transparent;
            e.Row.ContextMenu = RowMenu(model, r.Key);
            if (items.Count > 0 && items.Count < rows.Length && r.Index >= items.Count - 24)
                QueueMore();
        };
        grid.LayoutUpdated += (_, _) =>
        {
            if (grid.ItemsSource == null || grid.Columns.Count == 0 || grid.Bounds.Width <= 0)
                return;
            horizontal ??= grid.GetVisualDescendants()
                .OfType<ScrollBar>()
                .FirstOrDefault(x => x.Orientation == Orientation.Horizontal);
            var offset = horizontal?.Value ?? 0;
            bool dirty = lastOffset != offset || widths.Length != grid.Columns.Count;
            if (widths.Length != grid.Columns.Count)
                widths = new double[grid.Columns.Count];
            double extent = 0;
            for (int i = 0; i < widths.Length; i++)
            {
                double w = grid.Columns[i].ActualWidth;
                if (w != widths[i])
                    dirty = true;
                widths[i] = w;
                extent += w;
            }
            if (dirty)
                lastOffset = offset;
            if (pins.Count > 0)
                dirty |= UpdatePins();
            if (dirty)
                DrawGroups();
            if (
                extent > 0
                && extent - offset < grid.Bounds.Width + 500
                && grid.Columns.Count - 1 < columns.Length
            )
                QueueMore();
        };
        grid.SizeChanged += (_, _) => lastOffset = -1;
        grid.TemplateApplied += (_, _) => horizontal = null;
    }

    void QueueMore()
    {
        if (queued || adding)
            return;
        queued = true;
        Dispatcher.UIThread.Post(
            () =>
            {
                queued = false;
                if (sheet == null || grid.ItemsSource != items || Lifetime.IsCancellationRequested)
                    return;
                if (
                    grid.Columns.Count - 1 < columns.Length
                    && widths.Sum() - (horizontal?.Value ?? 0) < grid.Bounds.Width + 500
                )
                    AddColumns(grid.Columns.Count - 1 + 16);
                if (
                    items.Count < rows.Length
                    && grid.GetVisualDescendants()
                        .OfType<DataGridRow>()
                        .Any(x => x.DataContext is GridRow r && r.Index >= items.Count - 24)
                )
                {
                    int stop = Math.Min(rows.Length, items.Count + Rows);
                    while (items.Count < stop)
                        items.Add(new(rows[items.Count], items.Count));
                }
            },
            DispatcherPriority.Background
        );
    }

    Task Show(int focus = -1, TableViewState? view = null)
    {
        if (sheet is not { } model)
            return Task.CompletedTask;
        rawMode = raw.IsChecked == true;
        inspect.Text = "";
        area = null;
        grid.Classes.Remove("block");
        if (view == null && focus < 0 && oldRows is { } baseline)
            focus = Array.FindIndex(rows, k => !baseline.Contains(k.ToString()));
        grid.ItemsSource = null;
        // Jump directly to distant links without decoding every preceding cell.
        int take = Math.Min(rows.Length, Math.Max(view?.RowCount ?? Rows, Math.Max(Rows, focus + Rows / 2)));
        items = new(rows.Take(take).Select((k, i) => new GridRow(k, i)));
        BuildColumns(Math.Max(Columns, (view?.ColumnCount ?? 1) - 1));
        grid.ItemsSource = items;
        if (view != null)
            RestoreView(view);
        else if (focus >= 0 && focus < take)
        {
            var target = items[focus];
            grid.SelectedItem = target;
            // Wait until the grid has measured the new source before asking it to scroll.
            Dispatcher.UIThread.Post(
                () =>
                {
                    if (
                        !ReferenceEquals(grid.SelectedItem, target)
                        || grid.Columns.Count == 0
                        || Lifetime.IsCancellationRequested
                    )
                        return;
                    if (focus > 0)
                        grid.ScrollIntoView(
                            items[
                                Math.Min(
                                    items.Count - 1,
                                    focus + Math.Max(1, (int)(grid.Bounds.Height / 33) - 5)
                                )
                            ],
                            grid.Columns[0]
                        );
                    grid.ScrollIntoView(target, grid.Columns[0]);
                },
                DispatcherPriority.Background
            );
        }
        count.Text = string.Format(UiText.Data_Rows, rows.Length);
        fieldCount.Text = string.Format(UiText.Data_Fields, filtered.Length);
        OwnerWindow.SetStatus(model.Name + "   ·   " + model.Status);
        return Task.CompletedTask;
    }

    void BuildColumns(int limit)
    {
        RememberWidths();
        defaultWidths.Clear();
        area = null;
        grid.Classes.Remove("block");
        var result = new List<Column>();
        var hidden = new HashSet<string>();
        // EXH can interleave array members. Preserve the first occurrence order at each depth.
        static IEnumerable<(Field Field, string[] Parts)> Group(
            IEnumerable<(Field Field, string[] Parts)> fields,
            int depth
        )
        {
            foreach (var block in fields.GroupBy(f => (f.Parts[depth], Leaf: f.Parts.Length == depth + 1)))
            {
                if (block.Key.Leaf)
                {
                    foreach (var field in block)
                        yield return field;
                }
                else
                    foreach (var field in Group(block, depth + 1))
                        yield return field;
            }
        }
        var layout = filtered.Select(f => (f, SheetJson.Parts(f.Name)));
        foreach (var (f, labels) in sorted.IsChecked == true ? layout : Group(layout, 0))
        {
            var path = "";
            var parents = new List<string>();
            bool folded = false;
            for (int j = 0; j < labels.Length - 1; j++)
            {
                path += (j == 0 || labels[j].StartsWith('[') ? "" : ".") + labels[j];
                parents.Add(path);
                if (collapsed.Contains(path))
                {
                    folded = true;
                    break;
                }
            }
            if (!folded || hidden.Add(path))
                result.Add(new(f, labels, parents.ToArray(), folded, result.Count + 1));
        }
        ClearPins();
        resetGesture?.Invoke();
        marked.Clear();
        anchor = -1;
        columns = result.ToArray();
        groups.Children.Clear();
        groups.Height = columns.Select(c => c.Groups.Length).DefaultIfEmpty().Max() * 25;
        lastOffset = -1;
        grid.FrozenColumnCount = 0;
        grid.Columns.Clear();
        grid.Columns.Add(
            new DataGridTemplateColumn
            {
                Header = UiText.Data_Key,
                Width = InitialWidth(-1, 92),
                CellTemplate = new FuncDataTemplate<GridRow>((r, _) => r == null ? null : Render(r, null)),
            }
        );
        int boundary = Array.FindIndex(columns, c => c.Field.Column == frozenThrough) + 1;
        AddColumns(Math.Max(limit, boundary + 1));
        grid.FrozenColumnCount = 1 + boundary;
    }

    void AddColumns(int limit)
    {
        adding = true;
        try
        {
            while (grid.Columns.Count - 1 < Math.Min(limit, columns.Length))
            {
                var col = columns[grid.Columns.Count - 1];
                var f = col.Field;
                var title = (f.Name.StartsWith('~') ? "~" : "") + col.Labels[^1];
                if (offsets.IsChecked == true)
                    title += $"  +{f.Offset:X}";
                grid.Columns.Add(
                    new DataGridTemplateColumn
                    {
                        HeaderTemplate = ColumnTitle(grid.Columns.Count - 1),
                        Header = col.Folded ? "…" : title,
                        Width = InitialWidth(
                            col.Folded ? -2 : f.Column,
                            col.Folded ? 136
                                : f.IsIcon && !rawMode ? 96
                                : 170
                        ),
                        CellTemplate = new FuncDataTemplate<GridRow>(
                            (r, _) =>
                                r == null ? null
                                : col.Folded ? WrapCell(new Border(), r, col)
                                : Render(r, f, col)
                        ),
                    }
                );
            }
        }
        finally
        {
            adding = false;
        }
    }

    void DrawGroups()
    {
        groups.Children.Clear();
        if (groups.Height == 0 || widths.Length < 2)
            return;
        int end = Math.Min(columns.Length, widths.Length - 1);
        int fixedFields = grid.FrozenColumnCount - 1;
        double frozenWidth = widths.Take(grid.FrozenColumnCount).Sum() + leftPins;
        for (int depth = 0; depth * 25 < groups.Height; depth++)
        {
            double x = widths[0];
            for (int i = 0; i < end && x < grid.Bounds.Width; )
            {
                bool pinned = i < fixedFields;
                if (i == fixedFields)
                    x -= lastOffset;
                var col = columns[i];
                if (col.Groups.Length <= depth)
                {
                    x += widths[++i];
                    continue;
                }
                string id = col.Groups[depth];
                double left = Math.Max(pinned ? widths[0] : frozenWidth, x);
                do
                {
                    x += widths[++i];
                } while (i < end && i != fixedFields && columns[i].Groups.ElementAtOrDefault(depth) == id);
                double right = Math.Min(grid.Bounds.Width - rightPins, x);
                if (right - left < 12)
                    continue;
                AddGroup(col, depth, id, left, right);
            }
            foreach (var (position, strip) in strips)
            {
                var col = columns[position - 1];
                if (col.Groups.Length <= depth || strip.Header.Width < 12)
                    continue;
                double left = Canvas.GetLeft(strip.Header);
                AddGroup(col, depth, col.Groups[depth], left, left + strip.Header.Width);
            }
        }
        void AddGroup(Column col, int depth, string id, double left, double right)
        {
            var btn = CreateButton(
                (collapsed.Contains(id) ? "▸ " : "▾ ") + col.Labels[depth],
                () =>
                {
                    if (!collapsed.Add(id))
                        collapsed.Remove(id);
                    SaveLayout();
                    int shown = grid.Columns.Count - 1;
                    BuildColumns(shown);
                    int index = Array.FindIndex(columns, c => c.Groups.Contains(id));
                    if (index >= 0 && index + 1 < grid.Columns.Count && items.Count > 0)
                        grid.ScrollIntoView(
                            grid.SelectedItem
                                ?? grid.GetVisualDescendants()
                                    .OfType<DataGridRow>()
                                    .FirstOrDefault()
                                    ?.DataContext
                                ?? items[0],
                            grid.Columns[index + 1]
                        );
                }
            );
            btn.Height = 24;
            btn.Width = right - left - 1;
            btn.Padding = new(6, 0);
            btn.HorizontalContentAlignment = HorizontalAlignment.Left;
            ToolTip.SetTip(btn, id);
            Canvas.SetLeft(btn, left);
            Canvas.SetTop(btn, depth * 25);
            groups.Children.Add(btn);
        }
    }

    Control Render(GridRow row, Field? field, Column? column = null)
    {
        var hit = new Border { Background = Tint(field), Tag = field };
        if (sheet is not { } model)
            return hit;
        bool rawValue = rawMode;
        Cell? current = null;
        void Fill(Cell cell)
        {
            current = cell;
            if (cell.Failed && !rawValue && field != null)
            {
                hit.Background = BrokenField;
                if (!changes.TryGetValue(field.Column, out var existing) || existing != Change.Incompatible)
                {
                    changes[field.Column] = Change.Incompatible;
                    foreach (var visible in grid.GetVisualDescendants().OfType<Border>())
                        if (ReferenceEquals(visible.Tag, field))
                            visible.Background = BrokenField;
                }
            }
            var label = CreateLabel(
                Truncate(cell.Text.ReplaceLineEndings(" "), 180),
                13,
                field == null || cell.Target != null ? Accent : Ink
            );
            label.Margin = new(6, 0);
            if (!rawValue && (field?.IsIcon == true || cell.Icon != null))
            {
                hit.Child =
                    cell.Icon is { Id: > 0 } icon && !ClientSession.TablesOnly ? Thumbnail(icon.Id) : null;
                ToolTip.SetTip(hit, string.Format(UiText.Common_IconNumber, cell.Raw));
            }
            else
            {
                if (cell.Target is string target)
                {
                    ToolTip.SetTip(hit, $"{target} #{cell.Id}");
                    label.Cursor = new Cursor(StandardCursorType.Hand);
                    label.Tapped += (_, e) =>
                    {
                        e.Handled = true;
                        if (!dragged)
                            OwnerWindow.OpenSheet(target, cell.Id);
                    };
                }
                if (
                    !rawValue
                    && (
                        field?.ReserveIcon == true || cell.Target is "Item" or "Action" or "Status" or "Quest"
                    )
                )
                {
                    var slot =
                        cell.Badge is > 0 && !ClientSession.TablesOnly
                            ? Thumbnail(cell.Badge.Value)
                            : new Image();
                    var line = GridWithColumns("34,*", slot, label);
                    line.ColumnSpacing = 0;
                    hit.Child = line;
                }
                else
                    hit.Child = label;
            }
        }
        if (field == null)
            Fill(new(row.Key.ToString(), row.Key.ToString()));
        else
            hit.AttachedToVisualTree += (_, _) =>
            {
                if (current == null)
                    Schedule(model, row.Key, field, rawValue, hit, Fill);
            };
        hit.PointerPressed += (_, _) =>
        {
            if (current == null && field != null)
                Fill(model.Read(row.Key, field, rawValue, true));
            inspect.Text = current?.Text ?? "";
            if (current?.Icon != null && !rawValue)
                inspect.Text = current.Raw;
        };
        hit.Tapped += (_, _) =>
        {
            if (!dragged && current?.Icon is { Id: > 0 } ic && !rawValue)
                RunOperation(() => ShowIcon(ic.Id));
        };
        return WrapCell(hit, row, column);
    }

    readonly List<(Border Host, Func<Cell> Read, Action<Cell> Apply)> pending = [];
    bool reading;

    void Schedule(Sheet model, RowKey key, Field field, bool rawValue, Border host, Action<Cell> apply)
    {
        pending.Add((host, () => model.Read(key, field, rawValue, true), apply));
        if (reading)
            return;
        reading = true;
        RunOperation(async () =>
        {
            try
            {
                await Task.Yield();
                while (pending.Count > 0 && !Lifetime.IsCancellationRequested)
                {
                    var batch = pending.Where(p => p.Host.IsAttachedToVisualTree()).ToArray();
                    pending.Clear();
                    var ct = Lifetime.Token;
                    var cells = await Task.Run(
                        () =>
                            batch
                                .Select(p =>
                                {
                                    ct.ThrowIfCancellationRequested();
                                    return p.Read();
                                })
                                .ToArray(),
                        ct
                    );
                    ct.ThrowIfCancellationRequested();
                    for (int i = 0; i < batch.Length; i++)
                        if (batch[i].Host.IsAttachedToVisualTree())
                            batch[i].Apply(cells[i]);
                }
            }
            finally
            {
                reading = false;
            }
        });
    }
}
