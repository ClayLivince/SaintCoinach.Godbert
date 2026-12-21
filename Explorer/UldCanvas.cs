using Godbert.Controls;

namespace Godbert.Explorer;

sealed class UldCanvas : UldSurface, IDisposable
{
    static readonly Pen line = new(ColorOf("#667CC5FA"), 1);
    static readonly Pen[] glow = Enumerable
        .Range(0, 7)
        .Select(i => new Pen(
            new SolidColorBrush(Color.FromArgb((byte)(255 * Math.Pow(.65, i)), 54, 177, 255)),
            1.25
        ))
        .ToArray();
    readonly Bitmap bitmap;
    internal readonly UldSlice[] Slices;
    internal readonly Pixels Source;
    UldSlice? hover;
    protected override Size NaturalSize => new(Source.Width, Source.Height);

    internal UldSlice? FindSliceAt(Point p) =>
        Slices.FirstOrDefault(s =>
            p.X >= s.X * Zoom && p.X < (s.X + s.W) * Zoom && p.Y >= s.Y * Zoom && p.Y < (s.Y + s.H) * Zoom
        );

    public UldCanvas(Pixels source, UldSlice[] parts, Action<UldSlice?> report, Action<UldSlice, bool> open)
    {
        Source = source;
        bitmap = source.Bitmap();
        Slices = parts.Where(s => s.Fits(source)).ToArray();
        HorizontalAlignment = HorizontalAlignment.Left;
        VerticalAlignment = VerticalAlignment.Top;
        RenderOptions.SetBitmapInterpolationMode(this, Avalonia.Media.Imaging.BitmapInterpolationMode.None);
        ScaleTo(1);
        void Hover(UldSlice? part)
        {
            if (part == hover)
                return;
            hover = part;
            report(part);
            InvalidateVisual();
        }
        PointerMoved += (_, e) => Hover(FindSliceAt(e.GetPosition(this)));
        PointerExited += (_, _) => Hover(null);
        DoubleTapped += (_, e) =>
        {
            if (FindSliceAt(e.GetPosition(this)) is { } part)
            {
                open(part, false);
                e.Handled = true;
            }
        };
        RightTapped += (_, e) =>
        {
            if (FindSliceAt(e.GetPosition(this)) is not { } part)
                return;
            var save = new MenuItem { Header = UiText.Explorer_ExportSliceAsPNG };
            var details = new MenuItem { Header = string.Format(UiText.Explorer_Details, part) };
            save.Click += (_, _) => open(part, true);
            details.Click += (_, _) => open(part, false);
            new ContextMenu { ItemsSource = new[] { save, details } }.Open(this);
            e.Handled = true;
        };
    }

    public override void Render(DrawingContext context)
    {
        context.DrawImage(bitmap, new Rect(Bounds.Size));
        Rect SliceBounds(UldSlice s) => new(s.X * Zoom, s.Y * Zoom, s.W * Zoom, s.H * Zoom);
        foreach (var part in Slices)
            context.DrawRectangle(null, line, SliceBounds(part));
        if (hover is not { } current)
            return;
        var box = SliceBounds(current);
        using (context.PushClip(box))
            for (int i = 0; i < glow.Length && i * 2 < Math.Min(box.Width, box.Height); i++)
                context.DrawRectangle(null, glow[i], box.Deflate(i + .5));
    }

    public void Dispose() => bitmap.Dispose();
}
