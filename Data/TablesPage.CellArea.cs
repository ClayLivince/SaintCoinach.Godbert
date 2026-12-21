using System.Text;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace Godbert.Data;

sealed partial class TablesPage
{
    CellArea? area;
    bool dragged;
    readonly Dictionary<Border, CellPoint> onScreen = new();
    static readonly IBrush wash = ColorOf("#26F3D995");

    Control WrapCell(Control content, GridRow row, Column? column)
    {
        var address = new CellPoint(row.Index, column?.Position ?? 0);
        var overlay = new Border { IsHitTestVisible = false, Background = wash };
        var host = new Grid
        {
            Tag = address,
            Background = Brushes.Transparent,
            Children = { content, overlay },
        };
        host.AttachedToVisualTree += (_, _) =>
        {
            onScreen[overlay] = address;
            overlay.IsVisible = area?.Contains(address) == true;
        };
        host.DetachedFromVisualTree += (_, _) => onScreen.Remove(overlay);
        return host;
    }

    void PaintArea()
    {
        grid.Classes.Set("block", area != null);
        foreach (var (overlay, address) in onScreen)
            overlay.IsVisible = area?.Contains(address) == true;
    }

    static CellPoint? Address(object? source)
    {
        for (var node = source as Visual; node != null; node = node.GetVisualParent())
            if (node is Grid { Tag: CellPoint p })
                return p;
        return null;
    }

    void InitArea()
    {
        IPointer? active = null;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(40) };
        Point cursor = default,
            origin = default;
        DataGridRowsPresenter? body = null;
        ScrollBar? vertical = null;
        void Stop()
        {
            timer.Stop();
            active = null;
        }
        static double Step(double position, double extent)
        {
            const double zone = 24;
            if (position < zone)
                return -Math.Clamp((zone - position) / zone, 0.25, 3);
            return position > extent - zone ? Math.Clamp((position - extent + zone) / zone, 0.25, 3) : 0;
        }
        static void Scroll(ScrollBar? bar, double delta)
        {
            if (bar == null || delta == 0 || !bar.IsVisible)
                return;
            double value = Math.Clamp(bar.Value + delta, bar.Minimum, bar.Maximum);
            if (value == bar.Value)
                return;
            bar.Value = value;
            NotifyScroll(bar, ScrollEventType.ThumbTrack);
        }
        void Extend(bool scroll)
        {
            if (area == null || body == null || active == null || Lifetime.IsCancellationRequested)
            {
                Stop();
                return;
            }
            double w = body.Bounds.Width,
                h = body.Bounds.Height;
            if (w < 12 || h < 12)
                return;
            double dx = Step(cursor.X, w),
                dy = Step(cursor.Y, h);
            if (dx == 0 && dy == 0)
                timer.Stop();
            else if (!timer.IsEnabled)
                timer.Start();
            if (scroll)
            {
                Scroll(horizontal, dx * 42);
                Scroll(vertical, dy * grid.RowHeight);
            }
            var point = new Point(Math.Clamp(cursor.X, 4, w - 4), Math.Clamp(cursor.Y, 4, h - 4));
            var p =
                Address(surface.InputHitTest(body.TranslatePoint(point, surface) ?? point))
                ?? Address(body.InputHitTest(point + new Point(2, 2)));
            if (p == null || p == area.End)
                return;
            area = area with { End = p.Value };
            PaintArea();
        }
        timer.Tick += (_, _) => Extend(true);
        grid.DetachedFromVisualTree += (_, _) => Stop();
        grid.PointerCaptureLost += (_, e) =>
        {
            if (e.Source == grid && dragged)
                Stop();
        };
        surface.AddHandler(
            InputElement.PointerPressedEvent,
            (_, e) =>
            {
                if (!e.GetCurrentPoint(grid).Properties.IsLeftButtonPressed)
                    return;
                Stop();
                dragged = false;
                if (Address(e.Source) is not { } p)
                    return;
                body = grid.GetVisualDescendants().OfType<DataGridRowsPresenter>().FirstOrDefault();
                if (body == null)
                    return;
                vertical = FindScrollBar(Orientation.Vertical);
                origin = e.GetPosition(body);
                active = e.Pointer;
                area = new(e.KeyModifiers.HasFlag(KeyModifiers.Shift) && area != null ? area.Start : p, p);
                PaintArea();
            },
            RoutingStrategies.Tunnel,
            true
        );
        surface.AddHandler(
            InputElement.PointerMovedEvent,
            (_, e) =>
            {
                if (
                    active != e.Pointer
                    || area == null
                    || !e.GetCurrentPoint(grid).Properties.IsLeftButtonPressed
                )
                    return;
                if (body == null)
                    return;
                cursor = e.GetPosition(body);
                if (!dragged)
                {
                    if (Math.Abs(cursor.X - origin.X) + Math.Abs(cursor.Y - origin.Y) < 5)
                        return;
                    dragged = true;
                    e.Pointer.Capture(grid);
                }
                Extend(false);
                e.Handled = true;
            },
            RoutingStrategies.Tunnel,
            true
        );
        surface.AddHandler(
            InputElement.PointerReleasedEvent,
            (_, e) =>
            {
                if (active != e.Pointer)
                    return;
                Stop();
                if (dragged)
                {
                    e.Pointer.Capture(null);
                    e.Handled = true;
                }
            },
            RoutingStrategies.Tunnel,
            true
        );
        surface.AddHandler(
            InputElement.KeyDownEvent,
            (_, e) =>
            {
                if (e.Key == Key.Escape)
                {
                    if (dragged)
                        active?.Capture(null);
                    Stop();
                    area = null;
                    PaintArea();
                    return;
                }
                if (
                    e.Key != Key.C
                    || !e.KeyModifiers.HasFlag(KeyModifiers.Control)
                    || area == null
                    || sheet == null
                )
                    return;
                e.Handled = true;
                RunOperation(async () =>
                {
                    var text = await SelectedText();
                    if (!Lifetime.IsCancellationRequested)
                        OwnerWindow.Copy(text);
                });
            },
            RoutingStrategies.Tunnel,
            true
        );
    }

    internal Task<string> SelectedText()
    {
        if (area is not { } selection || sheet is not { } model)
            return Task.FromResult("");
        var fields = columns;
        var source = rows;
        var raw = rawMode;
        var ct = Lifetime.Token;
        return Task.Run(() => CopyBlock(model, source, fields, selection, raw, ct), ct);
    }

    static string CopyBlock(
        Sheet model,
        RowKey[] source,
        Column[] fields,
        CellArea selection,
        bool raw,
        CancellationToken ct
    )
    {
        var output = new StringBuilder();
        for (int i = selection.Top; i <= selection.Bottom && i < source.Length; i++)
        {
            ct.ThrowIfCancellationRequested();
            if (i > selection.Top)
                output.Append("\r\n");
            for (int j = selection.Left; j <= selection.Right && j <= fields.Length; j++)
            {
                if (j > selection.Left)
                    output.Append('\t');
                if (j == 0)
                {
                    output.Append(source[i]);
                    continue;
                }
                var col = fields[j - 1];
                if (col.Folded)
                    continue;
                var cell = model.Read(source[i], col.Field, raw);
                var value = raw || cell.Icon != null ? cell.Raw : cell.Text;
                if (value.IndexOfAny(['\t', '\r', '\n', '"']) < 0)
                    output.Append(value);
                else
                    output.Append('"').Append(value.Replace("\"", "\"\"")).Append('"');
            }
        }
        return output.ToString();
    }
}
