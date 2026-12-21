using Godbert.Controls;

namespace Godbert.Studio.Viewport;

sealed class CameraTools : Grid
{
    readonly ViewCube cube;
    readonly StackPanel sections = new() { Spacing = 4 };

    public void AddSettings(Control section) => sections.Children.Add(section);

    public static Expander Section(string title, Control content, bool expanded = false) =>
        new()
        {
            Header = title,
            IsExpanded = expanded,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Content = content,
        };

    public static Control ViewerSettings(Slider exposure, Slider light, Slider slice, Control detail)
    {
        exposure.Width = light.Width = slice.Width = double.NaN;
        return Section(
            UiText.Viewport_Viewer,
            VerticalStack(
                GridWithColumns("84,*", CreateLabel(UiText.Viewport_Exposure), exposure),
                GridWithColumns("84,*", CreateLabel(UiText.Viewport_Light), light),
                GridWithColumns("84,*", CreateLabel(UiText.Viewport_Slice), slice),
                detail
            ),
            true
        );
    }

    public void AddPlaybackSettings(Rendering.GpuView view)
    {
        var exposure = new Slider
        {
            Minimum = .25,
            Maximum = 2.5,
            Value = view.Exposure,
        };
        var light = new Slider
        {
            Minimum = -Math.PI,
            Maximum = Math.PI,
            Value = view.LightAngle,
        };
        var slice = new Slider { Maximum = 1, Value = view.Cut };
        var detail = new CheckBox { Content = UiText.Viewport_Detail, IsChecked = view.Details };
        void Update()
        {
            view.Exposure = (float)exposure.Value;
            view.LightAngle = (float)light.Value;
            view.Cut = (float)slice.Value;
            view.Details = detail.IsChecked == true;
            view.RequestNextFrameRendering();
        }
        exposure.ValueChanged += (_, _) => Update();
        light.ValueChanged += (_, _) => Update();
        slice.ValueChanged += (_, _) => Update();
        detail.IsCheckedChanged += (_, _) => Update();
        AddSettings(ViewerSettings(exposure, light, slice, detail));
    }

    public CameraTools(
        Control surface,
        Control options,
        Func<Camera> get,
        Action<Camera> set,
        Func<Camera> home
    )
    {
        ClipToBounds = true;
        Children.Add(surface);
        var drawer = CreateCard(new ScrollViewer { Content = sections }, 4);
        drawer.Width = 370;
        drawer.IsVisible = false;
        drawer.HorizontalAlignment = HorizontalAlignment.Right;
        drawer.VerticalAlignment = VerticalAlignment.Top;
        drawer.Margin = new Thickness(8, 52, 8, 8);
        var toggle = new Button();
        void UpdateToggle() =>
            Glyph.Set(toggle, drawer.IsVisible ? "\uF077" : "\uF078", UiText.Viewport_Settings);
        toggle.Click += (_, _) =>
        {
            drawer.IsVisible = !drawer.IsVisible;
            UpdateToggle();
        };
        UpdateToggle();
        var buttons = CreateCard(
            HorizontalStack(
                toggle,
                options,
                Glyph.Button(
                    "\uF0E2",
                    UiText.Studio_RotateLeft90Degrees,
                    () => set(get() with { Roll = get().Roll + MathF.PI / 2 })
                ),
                Glyph.Button(
                    "\uF01E",
                    UiText.Studio_RotateRight90Degrees,
                    () => set(get() with { Roll = get().Roll - MathF.PI / 2 })
                )
            ),
            3
        );
        buttons.HorizontalAlignment = HorizontalAlignment.Right;
        buttons.VerticalAlignment = VerticalAlignment.Top;
        buttons.Margin = new(8);
        Children.Add(buttons);
        cube = new ViewCube(get, set, home);
        Children.Add(cube);
        Children.Add(drawer);
        Sync(get());
    }

    public void Sync(Camera c)
    {
        cube.Sync(c);
    }
}
