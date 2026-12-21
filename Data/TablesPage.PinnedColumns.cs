using Avalonia.Controls.Primitives;
using Avalonia.VisualTree;
using Godbert.Controls;

namespace Godbert.Data;

sealed partial class TablesPage
{
    readonly Grid surface = new();
    readonly Canvas sticky = new() { ClipToBounds = true };
    readonly Dictionary<int, (Border Header, Canvas Body, Dictionary<int, Border> Cells)> strips = [];
    double leftPins,
        rightPins;
    DataGridRowsPresenter? presenter;

    HashSet<int> EffectivePins()
    {
        var result = new HashSet<int>(pins);
        if (frozenThrough != null)
            foreach (var c in columns.Take(Math.Max(0, grid.FrozenColumnCount - 1)))
                result.Add(c.Field.Column);
        return result;
    }

    void SetPins(HashSet<int> ids, int? through = null, int count = 1)
    {
        ClearPins();
        pins = ids;
        frozenThrough = through;
        grid.FrozenColumnCount = count;
        foreach (var header in grid.GetVisualDescendants().OfType<DataGridColumnHeader>())
        {
            if (HeaderLabel(header)?.Tag is not int i || i >= columns.Length)
                continue;
            var symbol = header
                .GetVisualDescendants()
                .OfType<TextBlock>()
                .FirstOrDefault(t => t.Tag as string == "pin");
            if (symbol != null)
                symbol.IsVisible = pins.Contains(columns[i].Field.Column);
        }
        lastOffset = -1;
        SaveLayout();
        grid.InvalidateArrange();
    }

    void ClearPins()
    {
        sticky.Children.Clear();
        strips.Clear();
        presenter = null;
        leftPins = rightPins = 0;
    }

    // Only materialize the visible rows of columns which have crossed an edge.
    // A column past the loaded page is necessarily off the right edge.
    bool UpdatePins()
    {
        if (sheet is not { } model || widths.Length == 0 || widths[0] <= 0)
            return false;
        if (presenter == null || !presenter.IsAttachedToVisualTree())
            presenter = grid.GetVisualDescendants().OfType<DataGridRowsPresenter>().FirstOrDefault();
        if (
            presenter is not { } body
            || body.TranslatePoint(default, surface) is not Point origin
            || body.Bounds.Width <= 0
        )
            return false;
        double left = widths[0],
            right = body.Bounds.Width;
        var targets = new List<(Column Col, double X, double Width)>();
        double natural = left - lastOffset;
        foreach (var col in columns)
        {
            int pos = col.Position;
            bool loaded = pos < widths.Length;
            double w = loaded
                ? widths[pos]
                : savedWidths.GetValueOrDefault(col.Field.Column, col.Field.IsIcon && !rawMode ? 96 : 170);
            if (!col.Folded && pins.Contains(col.Field.Column) && w > 0)
                targets.Add((col, loaded ? natural : double.PositiveInfinity, w));
            natural += w;
        }
        var edges = new Dictionary<int, (double X, double Width)>();
        double budget = Math.Max(0, right - left - 72);
        // Keep the first and last pins readable when a large array exceeds the viewport.
        int capacity = Math.Max(1, (int)(budget / 92));
        if (targets.Count > capacity)
        {
            int head = (capacity + 1) / 2;
            targets.RemoveRange(head, targets.Count - capacity);
        }
        int remaining = targets.Count;
        double cap = budget / Math.Max(1, remaining);
        // Redistribute spare space from narrower columns before constraining wide ones.
        foreach (var t in targets.OrderBy(t => t.Width))
        {
            if (remaining <= 1 || t.Width >= cap)
                break;
            budget -= t.Width;
            cap = budget / --remaining;
        }
        foreach (var (col, x, w) in targets)
        {
            if (x >= left - .5)
                break;
            var width = Math.Min(w, cap);
            edges[col.Position] = (left, width);
            left += width;
        }
        foreach (var (col, x, w) in targets.AsEnumerable().Reverse())
        {
            if (x + w <= right + .5 || edges.ContainsKey(col.Position))
                break;
            var width = Math.Min(w, cap);
            right -= width;
            edges[col.Position] = (right, width);
        }
        var changed = leftPins != left - widths[0] || rightPins != grid.Bounds.Width - right;
        leftPins = left - widths[0];
        rightPins = grid.Bounds.Width - right;
        foreach (int pos in strips.Keys.Except(edges.Keys).ToArray())
        {
            sticky.Children.Remove(strips[pos].Header);
            sticky.Children.Remove(strips[pos].Body);
            strips.Remove(pos);
            changed = true;
        }
        if (edges.Count == 0)
            return changed;
        var visible = new Dictionary<int, (GridRow Row, double Y, double Height)>();
        foreach (var visual in body.GetVisualChildren().OfType<DataGridRow>())
        {
            if (
                !visual.IsVisible
                || visual.DataContext is not GridRow row
                || visual.TranslatePoint(default, body) is not Point p
                || p.Y >= body.Bounds.Height
                || p.Y + visual.Bounds.Height <= 0
            )
                continue;
            visible[row.Index] = (row, p.Y, visual.Bounds.Height);
        }
        foreach (var (pos, (x, w)) in edges)
        {
            var col = columns[pos - 1];
            if (!strips.TryGetValue(pos, out var strip))
            {
                var field = col.Field;
                var name = col.Labels[^1] + (offsets.IsChecked == true ? $"  +{field.Offset:X}" : "");
                var snow = Glyph.Button(
                    "\uF2DC",
                    string.Format(UiText.Data_Unfreeze, field.Name),
                    () => SetPins(pins.Where(id => id != field.Column).ToHashSet())
                );
                snow.Foreground = Gold;
                snow.Background = Brushes.Transparent;
                var header = new Border
                {
                    Background = PanelBg,
                    ClipToBounds = true,
                    Child = GridWithColumns("Auto,*", snow, CreateLabel(name, 12)),
                    Tag = field,
                };
                ToolTip.SetTip(header, field.Name);
                var release = new MenuItem { Header = UiText.Data_UnfreezeThisColumn };
                release.Click += (_, _) => SetPins(pins.Where(id => id != field.Column).ToHashSet());
                var all = new MenuItem { Header = UiText.Data_UnfreezeColumns };
                all.Click += (_, _) => SetPins([]);
                header.ContextMenu = new ContextMenu { ItemsSource = new[] { release, all } };
                var layer = new Canvas { ClipToBounds = true, Background = CanvasBg };
                layer.PointerWheelChanged += (_, e) =>
                {
                    var bar = FindScrollBar(
                        e.KeyModifiers.HasFlag(KeyModifiers.Shift)
                            ? Orientation.Horizontal
                            : Orientation.Vertical
                    );
                    if (bar == null || !bar.IsVisible)
                        return;
                    bar.Value = Math.Clamp(
                        bar.Value - e.Delta.Y * grid.RowHeight * 3,
                        bar.Minimum,
                        bar.Maximum
                    );
                    NotifyScroll(bar, ScrollEventType.ThumbTrack);
                    e.Handled = true;
                };
                sticky.Children.Add(header);
                sticky.Children.Add(layer);
                strips[pos] = strip = (header, layer, []);
                changed = true;
            }
            Canvas.SetLeft(strip.Header, x);
            Canvas.SetLeft(strip.Body, x);
            strip.Header.Height = origin.Y;
            strip.Header.Width = strip.Body.Width = w;
            Canvas.SetTop(strip.Body, origin.Y);
            strip.Body.Height = body.Bounds.Height;
            foreach (int old in strip.Cells.Keys.Except(visible.Keys).ToArray())
            {
                strip.Body.Children.Remove(strip.Cells[old]);
                strip.Cells.Remove(old);
            }
            foreach (var (index, (row, y, height)) in visible)
            {
                if (!strip.Cells.TryGetValue(index, out var cell))
                {
                    cell = new Border
                    {
                        Child = Render(row, col.Field, col),
                        ClipToBounds = true,
                        BorderBrush = grid.VerticalGridLinesBrush,
                        BorderThickness = new(0, 0, 1, 1),
                        ContextMenu = RowMenu(model, row.Key),
                    };
                    cell.PointerPressed += (_, _) =>
                    {
                        grid.Focus();
                        grid.SelectedItem = row;
                    };
                    strip.Body.Children.Add(cell);
                    strip.Cells[index] = cell;
                }
                cell.Background =
                    ReferenceEquals(grid.SelectedItem, row) ? NavActive
                    : NewRow(row) ? Added
                    : CanvasBg;
                cell.Width = w;
                cell.Height = height;
                Canvas.SetTop(cell, y);
            }
        }
        return changed;
    }
}
