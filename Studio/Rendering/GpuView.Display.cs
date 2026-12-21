using System.Numerics;
using Godbert.Controls;
using Godbert.Workspace;

namespace Godbert.Studio.Rendering;

sealed partial class GpuView
{
    internal uint Backdrop = ViewerBackgrounds.Presets[0].Color;
    internal int GridPlane;
    internal Vector3 ClearRgb =>
        new((Backdrop >> 16) / 255f, ((Backdrop >> 8) & 255) / 255f, (Backdrop & 255) / 255f);

    internal Control DisplayOptions(Settings? settings, Action refresh)
    {
        var bg = CreateComboBox(ViewerBackgrounds.Presets.Select(x => x.Name).ToArray());
        var plane = CreateComboBox(new[] { UiText.Studio_GridOff, UiText.Studio_GroundY0, UiText.Studio_Z0 });
        bg.VerticalAlignment = plane.VerticalAlignment = VerticalAlignment.Center;
        ToolTip.SetTip(bg, UiText.Studio_BackgroundColor);
        ToolTip.SetTip(plane, UiText.Studio_WorldGridPlane);
        void Update()
        {
            Backdrop = ViewerBackgrounds.Presets[bg.SelectedIndex].Color;
            GridPlane = plane.SelectedIndex;
            Background = new SolidColorBrush(Color.FromUInt32(0xff000000 | Backdrop));
        }
        void Restore()
        {
            if (settings != null)
            {
                bg.SelectedIndex = Math.Clamp(
                    settings.StudioBackground,
                    0,
                    ViewerBackgrounds.Presets.Length - 1
                );
                plane.SelectedIndex = Math.Clamp(settings.StudioGrid, 0, 2);
            }
            Update();
        }
        Restore();
        void Changed(object? sender, SelectionChangedEventArgs e)
        {
            if (bg.SelectedIndex < 0 || plane.SelectedIndex < 0)
                return;
            Update();
            if (settings != null)
            {
                settings.StudioBackground = bg.SelectedIndex;
                settings.StudioGrid = plane.SelectedIndex;
                settings.Save();
            }
            refresh();
        }
        bg.SelectionChanged += Changed;
        plane.SelectionChanged += Changed;
        var tools = HorizontalStack(bg, plane);
        tools.EffectiveViewportChanged += (_, e) =>
        {
            if (
                settings == null
                || e.EffectiveViewport.Width <= 0
                || (
                    settings.StudioBackground == bg.SelectedIndex
                    && settings.StudioGrid == plane.SelectedIndex
                )
            )
                return;
            bg.SelectionChanged -= Changed;
            plane.SelectionChanged -= Changed;
            Restore();
            bg.SelectionChanged += Changed;
            plane.SelectionChanged += Changed;
            refresh();
        };
        return tools;
    }

    // Grid-space coordinates are also the UVs. Transform the plane just like the model.
    internal static readonly float[] Guide = new (float X, float Y)[]
    {
        (-16, -16),
        (16, -16),
        (16, 16),
        (-16, -16),
        (16, 16),
        (-16, 16),
    }
        .SelectMany(p => new float[] { p.X, p.Y, 0, 0, 0, 0, p.X, p.Y, 0, 0 })
        .ToArray();

    internal Matrix4x4 GridMatrix(Scene model, Matrix4x4 projection)
    {
        var plane = model.GridTransform(GridPlane) * projection;
        // Keep the reference plane visible beyond the model's tight depth bounds.
        plane.M13 = plane.M23 = plane.M33 = plane.M43 = 0;
        return plane;
    }
}
