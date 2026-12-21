using System.Numerics;

namespace Godbert.Studio.Viewport;

sealed class ViewCube : Control
{
    readonly Func<Camera> get,
        home;
    readonly Action<Camera> set;
    readonly List<(StreamGeometry Shape, Vector3 Normal)> faces = [];
    Point? last;
    bool moved;
    Camera pose;

    public ViewCube(Func<Camera> get, Action<Camera> set, Func<Camera> home)
    {
        this.get = get;
        this.set = set;
        this.home = home;
        Width = Height = 86;
        Margin = new(8);
        HorizontalAlignment = HorizontalAlignment.Right;
        VerticalAlignment = VerticalAlignment.Bottom;
        ToolTip.SetTip(this, UiText.Studio_DragToOrbitClickAFaceFor);
        PointerPressed += (_, e) =>
        {
            if (e.ClickCount == 2)
            {
                last = null;
                set(home());
                return;
            }
            moved = false;
            last = e.GetPosition(this);
            e.Pointer.Capture(this);
        };
        PointerMoved += (_, e) =>
        {
            if (last is not { } start)
                return;
            var p = e.GetPosition(this);
            var delta = p - start;
            if (!moved && delta.X * delta.X + delta.Y * delta.Y < 9)
                return;
            moved = true;
            last = p;
            set(get().Rotate((float)delta.X * 2, (float)delta.Y * 2, false));
        };
        PointerReleased += (_, e) =>
        {
            bool click = last != null && !moved;
            last = null;
            e.Pointer.Capture(null);
            if (!click)
                return;
            var n = faces.LastOrDefault(x => x.Shape.FillContains(e.GetPosition(this))).Normal;
            if (n == default)
            {
                set(home());
                return;
            }
            set(
                get() with
                {
                    X = 0,
                    Y = 0,
                    Roll = 0,
                    Yaw = n.Y == 0 ? MathF.Atan2(-n.X, n.Z) : 0,
                    Pitch = n.Y * MathF.PI / 2,
                }
            );
        };
        PointerCaptureLost += (_, _) => last = null;
    }

    public void Sync(Camera c)
    {
        if (c != pose)
        {
            pose = c;
            InvalidateVisual();
        }
    }

    public override void Render(DrawingContext context)
    {
        var center = new Point(43, 43);
        context.DrawEllipse(new SolidColorBrush(Color.FromUInt32(0x90212a37)), null, center, 42, 42);
        faces.Clear();
        Vector3[] axis = [Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ];
        uint[] colors = [0xffdb8075, 0xff8ec9a3, 0xff80aedb];
        var rotation = pose.Rotation;
        Point Project(Vector3 v)
        {
            var r = Vector3.Transform(v, rotation);
            return new(43 + r.X * 21, 43 - r.Y * 21);
        }
        for (int i = 0; i < 3; i++)
        {
            float depth = Vector3.Transform(axis[i], rotation).Z;
            if (Math.Abs(depth) < .001f)
                continue;
            var n = axis[i] * Math.Sign(depth);
            var u = axis[(i + 1) % 3];
            var v = axis[(i + 2) % 3];
            var shape = new StreamGeometry();
            using (var path = shape.Open())
            {
                path.BeginFigure(Project(n - u - v), true);
                path.LineTo(Project(n + u - v));
                path.LineTo(Project(n + u + v));
                path.LineTo(Project(n - u + v));
                path.EndFigure(true);
            }
            faces.Add((shape, n));
            context.DrawGeometry(
                new SolidColorBrush(Color.FromUInt32(colors[i])),
                new Pen(Brushes.White, 1),
                shape
            );
            if (Math.Abs(depth) < .42f)
                continue;
            var text = new FormattedText(
                (depth < 0 ? "-" : "") + "XYZ"[i],
                System.Globalization.CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight,
                Typeface.Default,
                12,
                Brushes.Black
            );
            var p = Project(n);
            context.DrawText(text, new Point(p.X - text.Width / 2, p.Y - text.Height / 2));
        }
    }
}
