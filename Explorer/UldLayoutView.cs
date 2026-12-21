using System.Globalization;
using Godbert.Controls;
using Godbert.Desktop;

namespace Godbert.Explorer;

sealed class UldLayoutView : UserControl, IDisposable
{
    readonly Dictionary<Pixels, Bitmap> bitmaps = new();
    UldElement[] elements;
    CancellationTokenSource? reload;
    readonly ComboBox selection;
    readonly Surface surface;
    readonly Shell owner;
    readonly string name;

    public UldLayoutView(
        Shell owner,
        string path,
        UldLayout layout,
        CheckBox highResolution,
        Func<bool, CancellationToken, UldLayout> buildLayout
    )
    {
        this.owner = owner;
        name = Path.GetFileNameWithoutExtension(path);
        elements = layout.Elements.Where(ValidBounds).ToArray();
        selection = CreateComboBox(elements, -1);
        selection.HorizontalAlignment = HorizontalAlignment.Stretch;
        selection.PlaceholderText = UiText.Explorer_SelectElement;
        surface = new Surface(this, elements);
        selection.SelectionChanged += (_, _) => surface.InvalidateVisual();
        var viewer = new UldViewport { Background = new SolidColorBrush(Color.FromUInt32(0xff111721)) };
        viewer.SetSurface(surface);
        void SelectAt(Point position, bool preserveSelection)
        {
            var point = surface.Position(position);
            if (
                preserveSelection
                && selection.SelectedItem is UldElement selected
                && BoundsOf(selected).Contains(point)
            )
                return;
            selection.SelectedItem = elements.LastOrDefault(element => Hit(element, point));
        }
        viewer.SurfaceClicked += position => SelectAt(position, false);
        surface.PointerPressed += (_, e) =>
        {
            if (e.GetCurrentPoint(surface).Properties.IsRightButtonPressed)
                SelectAt(e.GetPosition(surface), true);
        };
        surface.RightTapped += (_, e) =>
        {
            if (reload != null || selection.SelectedItem is not UldElement element)
                return;
            var save = new MenuItem { Header = UiText.Explorer_ExportPNG };
            save.Click += (_, _) => owner.RunTask(() => Export(element));
            new ContextMenu { ItemsSource = new[] { save } }.Open(surface);
            e.Handled = true;
        };
        var export = Glyph.Button(
            "\uF019",
            UiText.Explorer_ExportPNG,
            () =>
            {
                if (selection.SelectedItem is UldElement selected)
                    owner.RunTask(() => Export(selected));
            }
        );
        export.IsEnabled = false;
        selection.SelectionChanged += (_, _) =>
            export.IsEnabled = reload == null && selection.SelectedItem != null;
        highResolution.IsCheckedChanged += async (_, _) =>
        {
            reload?.Cancel();
            using var request = new CancellationTokenSource();
            reload = request;
            bool preferHighResolution = highResolution.IsChecked == true;
            var token = request.Token;
            export.IsEnabled = false;
            try
            {
                var updated = await Task.Run(() => buildLayout(preferHighResolution, token), token);
                token.ThrowIfCancellationRequested();
                var selectedPath = (selection.SelectedItem as UldElement)?.Path;
                elements = updated.Elements.Where(ValidBounds).ToArray();
                selection.ItemsSource = elements;
                selection.SelectedItem = elements.FirstOrDefault(element => element.Path == selectedPath);
                ClearBitmaps();
                surface.SetLayers(elements);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception error)
            {
                if (!token.IsCancellationRequested)
                    owner.SetStatus(error.Message);
            }
            finally
            {
                if (reload == request)
                {
                    reload = null;
                    export.IsEnabled = selection.SelectedItem != null;
                }
            }
        };
        Content = GridWithRows(
            "Auto,*",
            GridWithColumns("*,Auto,Auto,Auto", selection, highResolution, viewer.ZoomSelector, export),
            viewer
        );
    }

    static Matrix Transform(UldElement element)
    {
        var transform = element.Transform;
        return new(transform.M11, transform.M12, transform.M21, transform.M22, transform.M31, transform.M32);
    }

    static Rect LocalBounds(UldElement element) => new(0, 0, element.Size.X, element.Size.Y);

    static Rect BoundsOf(UldElement element) => LocalBounds(element).TransformToAABB(Transform(element));

    static bool ValidBounds(UldElement element)
    {
        var bounds = BoundsOf(element);
        return bounds.Width > 0
            && bounds.Height > 0
            && bounds.Left >= -32768
            && bounds.Top >= -32768
            && bounds.Right <= 32768
            && bounds.Bottom <= 32768;
    }

    static bool Hit(UldElement element, Point point)
    {
        if (!Transform(element).TryInvert(out var inverse))
            return false;
        var local = inverse.Transform(point);
        if (!LocalBounds(element).Contains(local))
            return false;
        if (element.Node.Payload is UldImage sprite && element.Image is { } image)
        {
            int x = Math.Clamp((int)(local.X * image.Width / element.Size.X), 0, image.Width - 1);
            int y = Math.Clamp((int)(local.Y * image.Height / element.Size.Y), 0, image.Height - 1);
            if (sprite.FlipX != 0)
                x = image.Width - 1 - x;
            if (sprite.FlipY != 0)
                y = image.Height - 1 - y;
            return image.Bgra[(y * image.Width + x) * 4 + 3] != 0;
        }
        return true;
    }

    async Task Export(UldElement selected)
    {
        var file = $"{name}_{selected.Path.Replace('/', '_')}.png";
        if (await owner.ChooseSavePath(file) is not string target)
            return;
        using var bitmap = RenderElement(selected);
        bitmap.Save(target, new PngBitmapEncoderOptions());
        owner.SetStatus(string.Format(UiText.Common_FileSaved, target));
    }

    internal RenderTargetBitmap RenderElement(UldElement selected)
    {
        var children = elements
            .Where(element =>
                element == selected
                || element.Path.StartsWith(selected.Path + "#", StringComparison.Ordinal)
                || element.Path.StartsWith(selected.Path + "/", StringComparison.Ordinal)
            )
            .ToArray();
        var content = new Surface(this, children, true);
        // Keep widget geometry in ULD units and rasterize the export at the highest source density.
        int density = children
            .Select(element =>
                Math.Max(element.TextureScale, element.GridCells?.Max(cell => cell.Scale) ?? 1)
            )
            .DefaultIfEmpty(1)
            .Max();
        content.ScaleTo(density);
        var size = new Size(content.Width, content.Height);
        if (size.Width * size.Height > 16777216)
            throw new InvalidDataException(UiText.Explorer_LayoutTooLarge);
        content.Measure(size);
        content.Arrange(new Rect(size));
        var bitmap = new RenderTargetBitmap(PixelSize.FromSize(size, 1));
        bitmap.Render(content);
        return bitmap;
    }

    sealed class Surface : UldSurface
    {
        readonly UldLayoutView view;
        UldElement[] layers = [];
        readonly bool exporting;
        Rect area;
        protected override Size NaturalSize => area.Size;

        public Surface(UldLayoutView view, UldElement[] layers, bool exporting = false)
        {
            this.view = view;
            this.exporting = exporting;
            HorizontalAlignment = HorizontalAlignment.Left;
            VerticalAlignment = VerticalAlignment.Top;
            SetLayers(layers);
        }

        public void SetLayers(UldElement[] elements)
        {
            layers = elements;
            area = layers
                .Select(BoundsOf)
                .DefaultIfEmpty(new Rect(0, 0, 1, 1))
                .Aggregate((bounds, next) => bounds.Union(next));
            if (!exporting)
                area = area.Inflate(10);
            ScaleTo(Zoom > 0 ? Zoom : 1);
        }

        public Point Position(Point point) => new(point.X / Zoom + area.X, point.Y / Zoom + area.Y);

        public override void Render(DrawingContext context)
        {
            context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
            using var camera = context.PushTransform(
                Matrix.CreateTranslation(-area.X, -area.Y) * Matrix.CreateScale(Zoom, Zoom)
            );
            foreach (var element in layers)
            {
                using var transform = context.PushTransform(Transform(element));
                using var opacity = context.PushOpacity(element.Opacity);
                var rect = LocalBounds(element);
                if (element.Image is { } pixels)
                {
                    if (!view.bitmaps.TryGetValue(pixels, out var image))
                        view.bitmaps[pixels] = image = pixels.Bitmap();
                    if (element.Node.Payload is UldNineGrid grid)
                        DrawGrid(context, image, element, grid, rect);
                    else
                    {
                        var sprite = element.Node.Payload as UldImage;
                        bool flipX = sprite?.FlipX > 0,
                            flipY = sprite?.FlipY > 0;
                        using var flip = context.PushTransform(
                            new Matrix(
                                flipX ? -1 : 1,
                                0,
                                0,
                                flipY ? -1 : 1,
                                flipX ? rect.Width : 0,
                                flipY ? rect.Height : 0
                            )
                        );
                        context.DrawImage(image, rect);
                    }
                }
                else if (element.Node.Payload is UldText text && !string.IsNullOrWhiteSpace(element.Text))
                {
                    var label = new FormattedText(
                        element.Text,
                        CultureInfo.CurrentCulture,
                        FlowDirection.LeftToRight,
                        Typeface.Default,
                        Math.Max(1, (int)text.FontSize),
                        new SolidColorBrush(Color.FromUInt32(element.TextColor))
                    );
                    using var clip = context.PushClip(rect);
                    context.DrawText(
                        label,
                        new Point(
                            (rect.Width - label.Width) * (text.Alignment % 3) / 2,
                            (rect.Height - label.Height) * (text.Alignment / 3) / 2
                        )
                    );
                }
            }
            if (!exporting && view.selection.SelectedItem is UldElement selected)
                context.DrawRectangle(null, new Pen(Brushes.Gold, 1.5 / Zoom), BoundsOf(selected));
        }

        void DrawGrid(DrawingContext context, Bitmap image, UldElement element, UldNineGrid grid, Rect rect)
        {
            int scale = element.TextureScale;
            var cells = element.GridCells;
            static double[] Edges(double length, double first, double last)
            {
                first = Math.Max(0, first);
                last = Math.Max(0, last);
                double factor = Math.Min(1, length / Math.Max(1, first + last));
                return [0, first * factor, length - last * factor, length];
            }
            var sourceX = Edges(image.Size.Width, grid.Left * scale, grid.Right * scale);
            var sourceY = Edges(image.Size.Height, grid.Top * scale, grid.Bottom * scale);
            double BorderWidth(int index, short fallback) =>
                cells?[index].Image is { } pixels ? (double)pixels.Width / cells[index].Scale : fallback;
            double BorderHeight(int index, short fallback) =>
                cells?[index].Image is { } pixels ? (double)pixels.Height / cells[index].Scale : fallback;
            var targetX = Edges(rect.Width, BorderWidth(0, grid.Left), BorderWidth(2, grid.Right));
            var targetY = Edges(rect.Height, BorderHeight(0, grid.Top), BorderHeight(6, grid.Bottom));
            for (int row = 0; row < 3; row++)
            for (int column = 0; column < 3; column++)
            {
                Rect Patch(double[] x, double[] y) =>
                    new(x[column], y[row], x[column + 1] - x[column], y[row + 1] - y[row]);
                var source = Patch(sourceX, sourceY);
                var target = Patch(targetX, targetY);
                var tile = image;
                int tileScale = scale;
                if (cells != null)
                {
                    var cell = cells[row * 3 + column];
                    if (cell.Image is not { } pixels)
                        continue;
                    if (!view.bitmaps.TryGetValue(pixels, out tile))
                        view.bitmaps[pixels] = tile = pixels.Bitmap();
                    tileScale = cell.Scale;
                    source = new Rect(tile.Size);
                }
                if (source.Width <= 0 || source.Height <= 0 || target.Width <= 0 || target.Height <= 0)
                    continue;
                double width = source.Width / tileScale,
                    height = source.Height / tileScale;
                if (
                    grid.RenderType != 1
                    || Math.Ceiling(target.Width / width) * Math.Ceiling(target.Height / height) > 2048
                )
                {
                    context.DrawImage(tile, source, target);
                    continue;
                }
                using var clip = context.PushClip(target);
                for (double y = target.Y; y < target.Bottom; y += height)
                for (double x = target.X; x < target.Right; x += width)
                    context.DrawImage(tile, source, new Rect(x, y, width, height));
            }
        }
    }

    public void Dispose()
    {
        reload?.Cancel();
        reload = null;
        ClearBitmaps();
    }

    void ClearBitmaps()
    {
        foreach (var bitmap in bitmaps.Values)
            bitmap.Dispose();
        bitmaps.Clear();
    }
}
