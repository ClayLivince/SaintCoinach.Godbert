using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Godbert.Controls;

namespace Godbert.Data;

sealed partial class TablesPage
{
    readonly HashSet<int> marked = [];
    int anchor = -1;
    Action? resetGesture;

    FuncDataTemplate<string> ColumnTitle(int index) =>
        new(
            (title, _) =>
            {
                var label = CreateLabel(title ?? "", 12);
                label.Tag = index;
                label.Foreground = marked.Contains(index) ? Gold : Ink;
                var eye = new Button
                {
                    Width = 21,
                    Height = 22,
                    Padding = new(0),
                    Background = Brushes.Transparent,
                    HorizontalContentAlignment = HorizontalAlignment.Center,
                    VerticalContentAlignment = VerticalAlignment.Center,
                    IsVisible = false,
                    Focusable = false,
                    Foreground = Gold,
                };
                bool pending = false;
                void DrawEye()
                {
                    eye.Content = Glyph.Symbol(pending ? "\uF070" : "\uF06E", 13);
                    ToolTip.SetTip(eye, pending ? UiText.Data_CancelHiding : UiText.Data_HideOnLeavingHeader);
                }
                DrawEye();
                eye.Click += (_, e) =>
                {
                    e.Handled = true;
                    pending = !pending;
                    DrawEye();
                };
                void Entered(object? sender, PointerEventArgs e) => eye.IsVisible = true;
                void Left(object? sender, PointerEventArgs e)
                {
                    eye.IsVisible = false;
                    if (!pending)
                        return;
                    pending = false;
                    DrawEye();
                    if (index >= columns.Length || sheet is not { } model)
                        return;
                    var remaining = RemainingColumns([index]);
                    if (remaining.Count == 0)
                    {
                        OwnerWindow.SetStatus(UiText.Data_KeepAtLeastOneColumnVisible);
                        return;
                    }
                    RunOperation(() => ApplyColumns(model, remaining));
                }
                DataGridColumnHeader? owner = null;
                label.AttachedToVisualTree += (_, _) =>
                {
                    owner = label.FindAncestorOfType<DataGridColumnHeader>();
                    if (owner == null)
                        return;
                    owner.PointerEntered += Entered;
                    owner.PointerExited += Left;
                    eye.IsVisible = owner.IsPointerOver;
                    PaintHeader(owner, index);
                };
                label.DetachedFromVisualTree += (_, _) =>
                {
                    if (owner == null)
                        return;
                    owner.PointerEntered -= Entered;
                    owner.PointerExited -= Left;
                    owner = null;
                };
                ToolTip.SetTip(label, UiText.Data_CtrlOrHoldToToggleShiftOr);
                var status = Glyph.Symbol("\uF2DC", 12);
                status.Foreground = Gold;
                status.IsVisible = index < columns.Length && pins.Contains(columns[index].Field.Column);
                status.Tag = "pin";
                var content = GridWithColumns("Auto,Auto,*", eye, status, label);
                content.ColumnSpacing = 2;
                return content;
            }
        );

    void PaintHeader(DataGridColumnHeader header, int index)
    {
        if (marked.Contains(index))
            header.Background = NavActive;
        else
            header.ClearValue(TemplatedControl.BackgroundProperty);
    }

    void MarkColumns(int first, int last, IEnumerable<int> keep, bool toggle)
    {
        marked.Clear();
        marked.UnionWith(keep);
        for (int i = Math.Min(first, last); i <= Math.Max(first, last); i++)
            if (!marked.Add(i) && toggle)
                marked.Remove(i);
        foreach (var header in grid.GetVisualDescendants().OfType<DataGridColumnHeader>())
        {
            if (HeaderLabel(header) is not { Tag: int index } label)
                continue;
            label.Foreground = marked.Contains(index) ? Gold : Ink;
            PaintHeader(header, index);
        }
    }

    static TextBlock? HeaderLabel(DataGridColumnHeader header) =>
        header.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault(t => t.Tag is int);

    static DataGridColumnHeader? HeaderAt(object? source) =>
        source as DataGridColumnHeader ?? (source as Visual)?.FindAncestorOfType<DataGridColumnHeader>();

    void InitColumnSelection()
    {
        int down = -1,
            end = -1,
            start = -1;
        int[] prior = [];
        bool additive = false;
        var hold = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(420) };
        hold.Tick += (_, _) =>
        {
            hold.Stop();
            if (down < 0)
                return;
            additive = true;
            MarkColumns(down, down, prior, true);
        };
        void Reset()
        {
            hold.Stop();
            down = -1;
        }
        resetGesture = Reset;
        grid.AddHandler(
            InputElement.PointerPressedEvent,
            (_, e) =>
            {
                if (HeaderAt(e.Source) is not { } h)
                    return;
                int index = HeaderLabel(h)?.Tag is int position ? position : -1;
                var point = e.GetCurrentPoint(h);
                if (
                    e.ClickCount == 2
                    && point.Properties.IsLeftButtonPressed
                    && (point.Position.X <= 5 || point.Position.X >= h.Bounds.Width - 5)
                )
                {
                    int divider = point.Position.X <= 5 ? index : index + 1;
                    if (divider >= 0 && divider < grid.Columns.Count)
                    {
                        e.Handled = true;
                        Reset();
                        RunOperation(() => FitColumn(divider));
                    }
                    return;
                }
                if (index < 0)
                    return;
                if (e.Source is Button || e.Source is Visual v && v.FindAncestorOfType<Button>() != null)
                    return;
                if (point.Properties.IsRightButtonPressed)
                {
                    if (!marked.Contains(index))
                        MarkColumns(anchor = index, index, [], false);
                    ColumnMenu(h, index);
                    e.Handled = true;
                    return;
                }
                if (
                    !point.Properties.IsLeftButtonPressed
                    || point.Position.X < 5
                    || point.Position.X > h.Bounds.Width - 5
                )
                    return;
                bool range = e.KeyModifiers.HasFlag(KeyModifiers.Shift) && anchor >= 0;
                additive = e.KeyModifiers.HasFlag(KeyModifiers.Control);
                prior = marked.ToArray();
                down = end = index;
                if (!range)
                    anchor = index;
                start = anchor;
                MarkColumns(start, index, additive ? prior : [], additive && !range);
                if (!range && !additive)
                    hold.Start();
                e.Pointer.Capture(grid);
                e.Handled = true;
            },
            RoutingStrategies.Tunnel,
            true
        );
        grid.PointerMoved += (_, e) =>
        {
            if (
                down < 0
                || HeaderAt(grid.InputHitTest(e.GetPosition(grid))) is not { } h
                || HeaderLabel(h)?.Tag is not int index
                || index == end
            )
                return;
            hold.Stop();
            end = index;
            MarkColumns(start, end, additive ? prior : [], false);
        };
        grid.AddHandler(
            InputElement.PointerReleasedEvent,
            (_, e) =>
            {
                if (down < 0)
                    return;
                Reset();
                e.Pointer.Capture(null);
                e.Handled = true;
            },
            RoutingStrategies.Tunnel,
            true
        );
        grid.PointerCaptureLost += (_, e) =>
        {
            if (e.Source == grid)
                Reset();
        };
    }

    HashSet<int> RemainingColumns(int[] indices)
    {
        var hide = indices.Select(i => columns[i]).Select(c => c.Field.Column).ToHashSet();
        foreach (var i in indices.Where(i => columns[i].Folded))
        {
            var path = columns[i].Groups.Last();
            foreach (
                var field in filtered.Where(f =>
                    f.Name.TrimStart('~').StartsWith(path + ".", StringComparison.Ordinal)
                    || f.Name.TrimStart('~').StartsWith(path + "[", StringComparison.Ordinal)
                )
            )
                hide.Add(field.Column);
        }
        return filtered.Select(f => f.Column).Except(hide).ToHashSet();
    }

    async Task FitColumn(int index)
    {
        if (sheet is not { } model)
            return;
        var target = grid.Columns[index];
        var col = index == 0 ? null : columns[index - 1];
        if (col?.Folded == true)
            return;
        var source = rows;
        var physical = rawMode;
        var token = Lifetime.Token;
        var probe = CreateLabel("", 13);
        probe.TextTrimming = TextTrimming.None;
        double Measure(string text)
        {
            probe.Text = text;
            probe.Measure(Size.Infinity);
            return Math.Ceiling(probe.DesiredSize.Width);
        }
        double width = Math.Max(60, Measure(target.Header?.ToString() ?? "") + 52);
        double limit = Math.Max(220, grid.Bounds.Width * 0.8);
        var seen = new HashSet<(string, int)>();
        for (int start = 0; start < source.Length && width < limit; start += 512)
        {
            int first = start;
            var values = await Task.Run(
                () =>
                {
                    var batch = new List<(string Text, int Padding)>();
                    for (int i = first; i < Math.Min(first + 512, source.Length); i++)
                    {
                        token.ThrowIfCancellationRequested();
                        if (col == null)
                        {
                            batch.Add((source[i].ToString(), 20));
                            continue;
                        }
                        var cell = model.Read(source[i], col.Field, physical);
                        if (!physical && (col.Field.IsIcon || cell.Icon != null))
                            continue;
                        bool badge =
                            !physical
                            && (
                                col.Field.ReserveIcon
                                || cell.Target is "Item" or "Action" or "Status" or "Quest"
                            );
                        batch.Add((Truncate(cell.Text.ReplaceLineEndings(" "), 180), badge ? 54 : 20));
                    }
                    return batch;
                },
                token
            );
            if (token.IsCancellationRequested || source != rows || !grid.Columns.Contains(target))
                return;
            foreach (var (value, padding) in values)
                if (seen.Add((value, padding)))
                    width = Math.Max(width, Measure(value) + padding);
        }
        target.Width = new DataGridLength(Math.Min(width, limit));
        SaveLayout();
    }

    void ColumnMenu(DataGridColumnHeader header, int index)
    {
        if (sheet is not { } model)
            return;
        var remaining = RemainingColumns(marked.ToArray());
        var remove = new MenuItem
        {
            Header = string.Format(UiText.Data_HideSelectedColumns, filtered.Length - remaining.Count),
            IsEnabled = remaining.Count > 0,
        };
        var restore = new MenuItem { Header = UiText.Data_ShowAllColumns, IsEnabled = chosen != null };
        remove.Click += (_, _) =>
        {
            if (sheet == model)
                RunOperation(() => ApplyColumns(model, remaining));
        };
        restore.Click += (_, _) =>
        {
            if (sheet == model)
                RunOperation(() => ApplyColumns(model, model.Fields.Select(f => f.Column).ToHashSet()));
        };
        var freeze = new MenuItem { Header = UiText.Data_FreezeThroughThisColumn };
        var unfreeze = new MenuItem
        {
            Header = UiText.Data_UnfreezeColumns,
            IsEnabled = frozenThrough != null || pins.Count != 0,
        };
        void Freeze(int? field, int count)
        {
            if (sheet != model)
                return;
            SetPins([], field, count);
        }
        freeze.Click += (_, _) => Freeze(columns[index].Field.Column, index + 2);
        unfreeze.Click += (_, _) => Freeze(null, 1);
        var fields = filtered.Select(f => f.Column).Except(remaining).ToArray();
        var active = EffectivePins();
        bool release = fields.All(active.Contains);
        var toggle = new MenuItem
        {
            Header = release ? UiText.Data_UnfreezeSelectedColumns : UiText.Data_FreezeSelectedColumns,
        };
        toggle.Click += (_, _) =>
        {
            if (sheet != model)
                return;
            if (release)
                active.ExceptWith(fields);
            else
                active.UnionWith(fields);
            SetPins(active);
        };
        var menu = new ContextMenu { ItemsSource = new[] { remove, restore, freeze, unfreeze, toggle } };
        header.ContextMenu = menu;
        menu.Closed += (_, _) => header.ContextMenu = null;
        menu.Open(header);
    }
}
