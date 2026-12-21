namespace Godbert.Controls;

// At 100%, each source pixel occupies one physical display pixel.
sealed class PictureViewport : Canvas, IDisposable
{
    readonly Image image = new() { IsHitTestVisible = false };
    readonly bool limitInitial;
    Bitmap? bitmap;
    Vector pan;
    Point? drag;
    bool autoFit = true;
    public double Zoom { get; private set; } = 1;
    public event Action<double>? ZoomChanged;

    public PictureViewport(bool limitInitial = false)
    {
        this.limitInitial = limitInitial;
        Background = Brushes.Transparent;
        ClipToBounds = true;
        Cursor = new Cursor(StandardCursorType.Hand);
        Children.Add(image);
        SizeChanged += (_, _) => ArrangeImage();
        PointerPressed += (_, e) =>
        {
            if (bitmap == null || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
                return;
            drag = e.GetPosition(this);
            e.Pointer.Capture(this);
        };
        PointerMoved += (_, e) =>
        {
            if (drag is not Point start)
                return;
            var now = e.GetPosition(this);
            pan += now - start;
            drag = now;
            ArrangeImage();
            e.Handled = true;
        };
        PointerReleased += (_, e) =>
        {
            if (drag != null)
            {
                drag = null;
                e.Pointer.Capture(null);
            }
        };
        PointerCaptureLost += (_, _) => drag = null;
        PointerWheelChanged += (_, e) =>
        {
            if (bitmap == null || e.Delta.Y == 0)
                return;
            Scale(Math.Pow(1.25, e.Delta.Y), e.GetPosition(this));
            e.Handled = true;
        };
    }

    public void Show(Pixels pixels)
    {
        var next = pixels.Bitmap();
        image.Source = next;
        bitmap?.Dispose();
        bitmap = next;
        Reset();
    }

    public void Reset(bool actual = false)
    {
        pan = default;
        autoFit = !actual;
        Zoom = 1;
        ArrangeImage();
    }

    public void Scale(double factor, Point? anchor = null)
    {
        if (bitmap == null)
            return;
        autoFit = false;
        var value = Math.Clamp(Zoom * factor, .001, 16);
        var offset = anchor is Point p ? p - new Point(Bounds.Width / 2, Bounds.Height / 2) : default;
        pan = offset + (pan - offset) * (value / Zoom);
        Zoom = value;
        ArrangeImage();
    }

    void ArrangeImage()
    {
        if (bitmap == null || Bounds.Width <= 0 || Bounds.Height <= 0)
            return;
        var dpi = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
        double w = Bounds.Width,
            h = Bounds.Height;
        var size = bitmap.PixelSize;
        if (autoFit)
        {
            Zoom = Math.Min(w / size.Width, h / size.Height) * dpi;
            if (limitInitial)
                Zoom = Math.Min(1, Zoom);
        }
        image.Width = size.Width * Zoom / dpi;
        image.Height = size.Height * Zoom / dpi;
        double x = (w + image.Width) / 2 - Math.Min(24, image.Width / 2);
        double y = (h + image.Height) / 2 - Math.Min(24, image.Height / 2);
        pan = new(Math.Clamp(pan.X, -x, x), Math.Clamp(pan.Y, -y, y));
        SetLeft(image, (w - image.Width) / 2 + pan.X);
        SetTop(image, (h - image.Height) / 2 + pan.Y);
        ZoomChanged?.Invoke(Zoom);
    }

    public void Dispose()
    {
        drag = null;
        image.Source = null;
        bitmap?.Dispose();
        bitmap = null;
    }
}
