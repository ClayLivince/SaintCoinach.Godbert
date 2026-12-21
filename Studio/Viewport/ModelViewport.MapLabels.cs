using System.Numerics;

namespace Godbert.Studio.Viewport;

sealed partial class ModelViewport
{
    readonly Canvas annotations = new() { IsHitTestVisible = false, ClipToBounds = true };
    readonly List<TextBlock> nameplates = [];
    readonly TextBlock markerInfo = CaptionBox();
    Point? cursorPoint;

    static TextBlock CaptionBox() =>
        new()
        {
            Background = new SolidColorBrush(Color.FromArgb(205, 12, 19, 28)),
            Foreground = Brushes.White,
            FontSize = 13,
            Padding = new Thickness(5, 2),
            IsVisible = false,
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = 400,
        };

    internal static Point? ProjectLabel(Vector3 world, Matrix4x4 projection, double width, double height)
    {
        var p = Vector4.Transform(new Vector4(world, 1), projection);
        if (!(p.W > 0 && Math.Abs(p.X) <= p.W && Math.Abs(p.Y) <= p.W && Math.Abs(p.Z) <= p.W))
            return null;
        return new Point((1 + p.X / p.W) * width * .5, (1 - p.Y / p.W) * height * .5);
    }

    internal static string? MarkerText(
        IEnumerable<ScenePoint> markers,
        Matrix4x4 matrix,
        double w,
        double h,
        Point mouse
    )
    {
        ScenePoint? hit = null;
        double best = 12 * 12;
        foreach (var marker in markers)
        {
            if (ProjectLabel(marker.Position, matrix, w, h) is not { } xy)
                continue;
            double dx = xy.X - mouse.X,
                dy = xy.Y - mouse.Y,
                d = dx * dx + dy * dy;
            if (d < best)
            {
                hit = marker;
                best = d;
            }
        }
        return hit == null
            ? null
            : $"{hit.Kind}  #{hit.Id}   {hit.Name}\n{hit.Layer}   {hit.Position:F2}"
                + (string.IsNullOrEmpty(hit.Path) ? "" : "\n" + hit.Path);
    }

    void RefreshLabels(bool names = true)
    {
        markerInfo.IsVisible = false;
        if (names)
            foreach (var box in nameplates)
                box.IsVisible = false;
        if (software || scene is not { IsTerrain: true } map || gpu.RenderEye is not { } eye)
            return;
        double w = gpu.Bounds.Width,
            h = gpu.Bounds.Height;
        if (w < 2 || h < 2)
            return;
        var matrix = gpu.Projection(map, (int)w, (int)h, gpu.ViewRotation);
        if (names && residentPoints.Length > 0)
            UpdateResidents(eye, matrix, w, h);
        if (names && (loadedResidents.Count > 0 || map.Residents.Count > 0))
        {
            List<Rect> used = [];
            foreach (
                var actor in map
                    .Residents.Concat(ActiveResidents)
                    .OrderBy(a => Vector3.DistanceSquared(a.Label, eye))
            )
            {
                if (ProjectLabel(actor.Label, matrix, w, h) is not { } xy)
                    continue;
                if (used.Count == nameplates.Count)
                {
                    var label = CaptionBox();
                    nameplates.Add(label);
                    annotations.Children.Insert(0, label);
                }
                var box = nameplates[used.Count];
                box.Text = actor.Name;
                box.IsVisible = true;
                box.Measure(new Size(w, h));
                var rect = new Rect(
                    new Point(xy.X - box.DesiredSize.Width * .5, xy.Y - box.DesiredSize.Height),
                    box.DesiredSize
                );
                if (used.Any(r => r.Intersects(rect)))
                {
                    box.IsVisible = false;
                    continue;
                }
                Canvas.SetLeft(box, rect.X);
                Canvas.SetTop(box, rect.Y);
                used.Add(rect);
                if (used.Count == 48)
                    break;
            }
        }
        if (cursorPoint is not { } mouse || (map.Markers.Count == 0 && residentPoints.Length == 0))
            return;
        if (MarkerText(residentPoints.Concat(map.Markers), matrix, w, h, mouse) is not { } text)
            return;
        markerInfo.Text = text;
        markerInfo.IsVisible = true;
        markerInfo.Measure(new Size(w, h));
        Canvas.SetLeft(markerInfo, Math.Max(0, Math.Min(mouse.X + 14, w - markerInfo.DesiredSize.Width)));
        Canvas.SetTop(
            markerInfo,
            Math.Max(
                0,
                mouse.Y + 20 + markerInfo.DesiredSize.Height < h
                    ? mouse.Y + 20
                    : mouse.Y - 10 - markerInfo.DesiredSize.Height
            )
        );
    }
}
