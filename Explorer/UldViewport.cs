using Godbert.Controls;

namespace Godbert.Explorer;

abstract class UldSurface : Control
{
    protected abstract Size NaturalSize { get; }
    public double Zoom { get; private set; }

    public void ScaleTo(double factor)
    {
        Zoom = factor;
        Width = Math.Ceiling(NaturalSize.Width * factor);
        Height = Math.Ceiling(NaturalSize.Height * factor);
        InvalidateVisual();
    }
}

sealed class UldViewport : Canvas
{
    static readonly double[] scales = [0.25, 0.5, 0.75, 1, 1.5, 2, 3, 4, 6, 8, 12, 16];
    const double DragThreshold = 4;
    UldSurface? surface;
    IPointer? pointer;
    Point previousPosition;
    bool dragging;
    Point? wheelAnchor;
    Vector offset;

    public ComboBox ZoomSelector { get; } =
        CreateComboBox(scales.Select(scale => $"{scale:g}x"), Array.IndexOf(scales, 1d));
    public event Action<Point>? SurfaceClicked;

    public UldViewport()
    {
        ClipToBounds = true;
        Cursor = new Cursor(StandardCursorType.Hand);
        ZoomSelector.SelectionChanged += (_, _) =>
        {
            if (surface == null || ZoomSelector.SelectedIndex < 0)
                return;
            var anchor = wheelAnchor ?? new Point(Bounds.Width / 2, Bounds.Height / 2);
            var scale = scales[ZoomSelector.SelectedIndex];
            var ratio = scale / surface.Zoom;
            surface.ScaleTo(scale);
            MoveTo(offset + (anchor - new Point(offset.X, offset.Y)) * (1 - ratio));
        };
        SizeChanged += (_, _) => MoveTo(offset);
        PointerWheelChanged += (_, e) =>
        {
            if (surface == null || e.Delta.Y == 0)
                return;
            wheelAnchor = e.GetPosition(this);
            ZoomSelector.SelectedIndex = Math.Clamp(
                ZoomSelector.SelectedIndex + Math.Sign(e.Delta.Y),
                0,
                scales.Length - 1
            );
            wheelAnchor = null;
            e.Handled = true;
        };
        PointerPressed += (_, e) =>
        {
            if (
                surface == null
                || e.GetCurrentPoint(this).Properties.PointerUpdateKind != PointerUpdateKind.LeftButtonPressed
            )
                return;
            previousPosition = e.GetPosition(this);
            dragging = false;
            pointer = e.Pointer;
            // Keep atlas double-taps on the slice, even when the pointer is captured.
            pointer.Capture(e.Source as IInputElement ?? this);
        };
        PointerMoved += (_, e) =>
        {
            if (e.Pointer != pointer)
                return;
            var current = e.GetPosition(this);
            Vector delta = current - previousPosition;
            if (!dragging && delta.Length < DragThreshold)
                return;
            dragging = true;
            MoveTo(offset + delta);
            previousPosition = current;
            e.Handled = true;
        };
        PointerReleased += (_, e) =>
        {
            if (e.Pointer != pointer || e.InitialPressMouseButton != MouseButton.Left)
                return;
            pointer = null;
            e.Pointer.Capture(null);
            if (!dragging && surface != null && e.Source == surface)
                SurfaceClicked?.Invoke(e.GetPosition(surface));
        };
        PointerCaptureLost += OnCaptureLost;
    }

    void OnCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        if (e.Pointer == pointer)
            pointer = null;
    }

    public void SetSurface(UldSurface content)
    {
        ClearSurface();
        surface = content;
        content.ScaleTo(scales[ZoomSelector.SelectedIndex]);
        content.PointerCaptureLost += OnCaptureLost;
        Children.Add(content);
        MoveTo(default);
    }

    public void ClearSurface()
    {
        pointer?.Capture(null);
        pointer = null;
        if (surface != null)
            surface.PointerCaptureLost -= OnCaptureLost;
        Children.Clear();
        surface = null;
    }

    void MoveTo(Vector position)
    {
        if (surface == null)
            return;
        static double Limit(double requested, double extent, double viewport)
        {
            double edge = Math.Min(24, Math.Min(extent, viewport) / 2);
            return Math.Clamp(requested, edge - extent, viewport - edge);
        }
        offset = new(
            Limit(position.X, surface.Width, Bounds.Width),
            Limit(position.Y, surface.Height, Bounds.Height)
        );
        SetLeft(surface, offset.X);
        SetTop(surface, offset.Y);
    }
}
