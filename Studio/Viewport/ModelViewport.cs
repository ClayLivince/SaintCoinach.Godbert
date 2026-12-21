using Godbert.Controls;
using Godbert.Desktop;
using Godbert.Studio.Rendering;
using Godbert.Workspace;

namespace Godbert.Studio.Viewport;

// Shared interactive model surface. The owning browser supplies scene and cancellation.
sealed partial class ModelViewport : PageBase
{
    readonly ComboBox weather = new() { MinWidth = 130 };
    readonly Slider hour = new()
    {
        Maximum = 86399,
        Value = 43200,
        MinWidth = 120,
        TickFrequency = 3600,
        SmallChange = 60,
        LargeChange = 3600,
    };
    readonly CheckBox runDay = new() { Content = UiText.Viewport_RunClock };
    readonly ComboBox hours = new() { MinWidth = 84 };
    bool syncHour;
    internal int TerritoryId { get; set; }
    readonly TextBlock timeOfDay = CreateLabel();
    readonly Control environment;

    void ApplyWeather()
    {
        gpu.SkyState = null;
        var profile = (weather.SelectedItem as Named<WeatherProfile?>)?.Value;
        bool active = profile != null;
        hour.IsEnabled = hours.IsEnabled = runDay.IsEnabled = active;
        syncHour = true;
        hours.SelectedIndex = active ? (int)(hour.Value / 3600) : -1;
        syncHour = false;
        timeOfDay.Text = active ? TimeSpan.FromSeconds(hour.Value).ToString(@"hh\:mm") : "";
        gpu.SkyState = profile == null ? null : scene?.SampleWeather(profile, (float)hour.Value);
        bool estimated = gpu.SkyState is { Rain.Estimated: true } or { Snow.Estimated: true };
        ToolTip.SetTip(
            weather,
            profile == null
                ? null
                : string.Format(
                    UiText.Viewport_Weather,
                    (estimated ? UiText.Viewport_EstimatedPrecipitation : ""),
                    profile.Id,
                    profile.SkyPath()
                )
        );
        Draw();
    }

    readonly CheckBox animateWorld = new() { Content = UiText.Viewport_Animate, IsChecked = true };
    readonly DispatcherTimer sceneTimer = new() { Interval = TimeSpan.FromMilliseconds(33) };
    readonly System.Diagnostics.Stopwatch sceneClock = new();
    readonly CheckBox wire = new() { Content = UiText.Viewport_Wire };
    public Scene? Current => scene;
    readonly GpuView gpu = new() { PerspectiveMap = true };
    readonly TextBlock backend = CreateLabel(UiText.Viewport_InitializingGraphics, 12, Muted);
    readonly ComboBox hide = new()
    {
        MinWidth = 100,
        MaxWidth = 220,
        PlaceholderText = UiText.Viewport_HideMaterial,
    };
    readonly Slider light = new()
    {
        Minimum = -3.14,
        Maximum = 3.14,
        Value = -.65,
        Width = 95,
    };
    readonly Slider cut = new()
    {
        Minimum = 0,
        Maximum = 1,
        Width = 100,
    };
    readonly CheckBox detail = new() { Content = UiText.Viewport_Detail, IsChecked = true };
    readonly Slider exposure = new()
    {
        Minimum = .25,
        Maximum = 2.5,
        Value = 1,
        Width = 112,
    };
    readonly DispatcherTimer animationTimer = new() { Interval = TimeSpan.FromMilliseconds(33) };
    Motion? motion;
    readonly System.Diagnostics.Stopwatch clock = new();

    public void Pause(bool pause)
    {
        if (pause || motion == null)
        {
            animationTimer.Stop();
            clock.Stop();
        }
        else
        {
            clock.Start();
            animationTimer.Start();
        }
    }

    bool software;
    readonly Image view = new() { Stretch = Stretch.Uniform };
    Control? externalToolbarTarget;
    readonly TextBlock caption = CreateLabel(UiText.Viewport_ChooseAModel, 13, Muted);
    Scene? scene;
    Bitmap? image;
    readonly CameraTools tools;

    public void AddSettings(Control section) => tools.AddSettings(section);

    Camera camera = Camera.Default;
    Point? start;
    bool pan,
        drawing,
        dirty;
    CancellationTokenSource? frame;
    public Control Toolbar { get; }

    public ModelViewport(Shell w, bool externalToolbar = false)
        : base(w)
    {
        animationTimer.Tick += (_, _) =>
        {
            if (motion == null || drawing || !view.IsLoaded || !View.IsEffectivelyVisible)
                return;
            try
            {
                motion.Sample(motion.PreviewTime((float)clock.Elapsed.TotalSeconds));
                gpu.UpdateWeapons(motion, (float)clock.Elapsed.TotalSeconds);
                if (software)
                    Draw();
                else
                    gpu.RefreshVertices();
            }
            catch (Exception e)
            {
                Pause(true);
                Settings.Log(e.Message);
            }
        };
        var surface = CreateCard(new Grid { Children = { view, gpu, residentMarkers, annotations } }, 0);
        annotations.Children.Add(markerInfo);
        annotations.SizeChanged += (_, _) => RefreshLabels();
        surface.PointerExited += (_, _) =>
        {
            cursorPoint = null;
            markerInfo.IsVisible = false;
        };
        gpu.Ready = renderer =>
        {
            backend.Text = string.Format(UiText.Viewport_GPU, renderer);
            UpdateTip();
        };
        gpu.Failed = reason =>
        {
            if (Lifetime.IsCancellationRequested || software)
                return;
            ClearResidents();
            software = true;
            fly.IsChecked = false;
            fly.IsVisible = false;
            gpu.IsVisible = false;
            gpu.Model = null;
            gpu.Batches = [];
            UpdateOptions();
            backend.Text = string.Format(UiText.Viewport_CPU, reason);
            UpdateTip();
            Settings.Log(reason);
            Draw();
        };
        hide.SelectionChanged += (_, _) =>
        {
            gpu.HiddenMaterial = (hide.SelectedItem as Named<string?>)?.Value;
            Draw();
        };
        light.ValueChanged += (_, _) => Draw();
        cut.ValueChanged += (_, _) => Draw();
        detail.IsCheckedChanged += (_, _) => Draw();
        ToolTip.SetTip(cut, UiText.Viewport_SliceHint);
        exposure.PropertyChanged += (_, e) =>
        {
            if (e.Property == Slider.ValueProperty)
                Draw();
        };
        surface.PointerPressed += (_, e) =>
        {
            if (gpu.Eye != null)
                surface.Focus();
            start = e.GetPosition(surface);
            pan = e.GetCurrentPoint(surface).Properties.IsRightButtonPressed;
            e.Pointer.Capture(surface);
        };
        surface.PointerReleased += (_, e) =>
        {
            start = null;
            e.Pointer.Capture(null);
            Draw();
        };
        surface.PointerCaptureLost += (_, _) => start = null;
        surface.PointerMoved += (_, e) =>
        {
            cursorPoint = e.GetPosition(gpu);
            if (start == null)
                RefreshLabels(false);
            if (start is not { } prev)
                return;
            var p = e.GetPosition(surface);
            start = p;
            float dx = (float)(p.X - prev.X),
                dy = (float)(p.Y - prev.Y);
            if (gpu.Eye != null)
            {
                if (!camera.FreeLook)
                {
                    var f = System.Numerics.Vector3.TransformNormal(
                        -System.Numerics.Vector3.UnitZ,
                        System.Numerics.Matrix4x4.Transpose(camera.Rotation)
                    );
                    camera = camera with
                    {
                        FreeLook = true,
                        Yaw = MathF.Atan2(f.X, -f.Z),
                        Pitch = -MathF.Asin(Math.Clamp(f.Y, -.9999f, .9999f)),
                        Roll = 0,
                    };
                }
                camera = camera with
                {
                    Yaw = camera.Yaw + dx * .005f,
                    Pitch = Math.Clamp(camera.Pitch + dy * .005f, -1.56f, 1.56f),
                };
                Draw();
                return;
            }
            camera = pan
                ? camera with
                {
                    X = camera.X + dx / (float)Math.Max(1, surface.Bounds.Width),
                    Y = camera.Y + dy / (float)Math.Max(1, surface.Bounds.Height),
                }
                : camera.Rotate(dx, dy, e.KeyModifiers.HasFlag(KeyModifiers.Shift));
            Draw();
        };
        surface.PointerWheelChanged += (_, e) =>
        {
            if (gpu.Eye != null)
            {
                speed.Value += e.Delta.Y * .1;
                e.Handled = true;
                return;
            }
            camera = camera with
            {
                Zoom = Math.Clamp(camera.Zoom * (float)Math.Pow(1.14, e.Delta.Y), .1f, 40),
            };
            Draw();
            e.Handled = true;
        };
        wire.IsCheckedChanged += (_, _) => Draw();
        surface.SizeChanged += (_, _) => Draw();
        ToolTip.SetTip(wire, UiText.Viewport_ShowTriangleEdgesWireframe);
        tools = new(
            surface,
            HorizontalStack(FlightControls(surface), gpu.DisplayOptions(w.Preferences, Draw)),
            () => camera,
            c =>
            {
                if (gpu.Eye != null)
                    fly.IsChecked = false;
                camera = c with { FreeLook = false };
                Draw();
            },
            () => scene?.Home ?? Camera.Default
        );
        backend.TextTrimming = TextTrimming.CharacterEllipsis;
        hours.ItemsSource = Enumerable.Range(0, 24).Select(h => $"{h:D2}:00").ToArray();
        hours.SelectionChanged += (_, _) =>
        {
            if (!syncHour && hours.SelectedIndex >= 0)
                hour.Value = 3600 * hours.SelectedIndex;
        };
        ToolTip.SetTip(runDay, UiText.Viewport_OneGameMinutePerRealSecond);
        ToolTip.SetTip(hour, UiText.Viewport_TimeOfDayDragForMinutesOr);
        tools.AddSettings(
            CameraTools.ViewerSettings(exposure, light, cut, GridWithColumns("Auto,*", detail, hide))
        );
        var timeControls = VerticalStack(
            GridWithColumns("Auto,*,Auto", hours, hour, timeOfDay),
            HorizontalStack(
                runDay,
                CreateButton(
                    UiText.Viewport_Noon,
                    () =>
                    {
                        runDay.IsChecked = false;
                        hour.Value = 43200;
                    }
                )
            )
        );
        environment = VerticalStack(
            CameraTools.Section(UiText.Viewport_Time, timeControls),
            CameraTools.Section(
                UiText.Viewport_WeatherLabel,
                VerticalStack(weather, HorizontalStack(animateWorld, ambience))
            )
        );
        tools.AddSettings(environment);
        environment.IsVisible = false;
        var dayClock = System.Diagnostics.Stopwatch.StartNew();
        runDay.IsCheckedChanged += (_, _) =>
        {
            dayClock.Restart();
            AnimateWorld();
        };
        sceneTimer.Tick += (_, _) =>
        {
            if (!gpu.IsEffectivelyVisible || !gpu.IsLoaded)
            {
                dayClock.Restart();
                return;
            }
            if (runDay.IsChecked == true && hour.IsEnabled && dayClock.ElapsedMilliseconds >= 250)
            {
                hour.Value = (hour.Value + 60 * dayClock.Elapsed.TotalSeconds) % 86400;
                dayClock.Restart();
            }
            gpu.SceneTime = (float)sceneClock.Elapsed.TotalSeconds;
            if (gpu.Model is { Doors.Count: > 0 } terrain)
                foreach (var door in terrain.Doors)
                    door.Update(fly.IsChecked == true ? gpu.Eye : null, gpu.SceneTime);
            gpu.SampleResidents();
            gpu.RequestNextFrameRendering();
        };
        ambience.IsVisible = OperatingSystem.IsWindows();
        ambience.IsCheckedChanged += (_, _) =>
        {
            if (ambience.IsChecked == true)
                soundTimer.Start();
            else
                soundTimer.Stop();
            UpdateAmbience();
        };
        soundTimer.Tick += (_, _) => UpdateAmbience();
        animateWorld.IsCheckedChanged += (_, _) => AnimateWorld();
        weather.SelectionChanged += (_, _) => ApplyWeather();
        hour.ValueChanged += (_, _) => ApplyWeather();
        ToolTip.SetTip(externalToolbarTarget ?? caption, backend.Text);
        var export = CreateActionMenu(
            UiText.Common_Export,
            ("PNG", () => RunOperation(() => Export("png"))),
            ("GLB", () => RunOperation(() => Export("glb"))),
            ("OBJ", () => RunOperation(() => Export("obj"))),
            ("FBX", () => RunOperation(() => Export("fbx"))),
            (UiText.Viewport_MaterialReport, () => RunOperation(MaterialReport))
        );
        detail.VerticalAlignment = hide.VerticalAlignment = wire.VerticalAlignment = VerticalAlignment.Center;
        Toolbar = HorizontalStack(wire, export);
        if (externalToolbar)
            externalToolbarTarget = wire;
        View = externalToolbar
            ? tools
            : GridWithRows("Auto,*", GridWithColumns("*,Auto", caption, Toolbar), tools);
    }

    void AnimateWorld()
    {
        bool active = !software && scene?.IsTerrain == true;
        if (active && animateWorld.IsChecked == true)
            sceneClock.Start();
        else
            sceneClock.Stop();
        if (active && (animateWorld.IsChecked == true || runDay.IsChecked == true))
            sceneTimer.Start();
        else
            sceneTimer.Stop();
    }

    public async Task Show(
        Scene loaded,
        bool append,
        CancellationToken ct,
        Motion? animation = null,
        bool paused = false,
        bool keepView = false
    )
    {
        ct.ThrowIfCancellationRequested();
        Pause(true);
        motion = null;
        clock.Reset();
        int previousWeather = weather.SelectedIndex;
        if (append && scene != null)
        {
            var merged = new Scene();
            merged.Merge(scene);
            merged.Merge(loaded);
            loaded = merged;
        }
        if (!software)
        {
            var batches = await Task.Run(() => GpuBatch.Prepare(loaded, ct), ct);
            ct.ThrowIfCancellationRequested();
            ClearResidents();
            if (!keepView)
                gpu.ClearWorld();
            if (keepView)
                EndDetail();
            else if (fly.IsChecked == true)
                fly.IsChecked = false;
            if (!software)
            {
                gpu.Batches = batches;
                gpu.Model = loaded;
            }
        }
        fly.IsVisible = !software && loaded.IsTerrain;
        if (!keepView && (!append || scene == null))
            camera = loaded.Home;
        if (scene != loaded)
            StopAmbience();
        scene = loaded;
        var profiles = scene.WeatherChoices(ClientSession.GameData, TerritoryId);
        environment.IsVisible = !software && scene.IsTerrain;
        hours.IsVisible = hour.IsVisible = timeOfDay.IsVisible = runDay.IsVisible = profiles.Length > 0;
        weather.IsEnabled = profiles.Length > 0;
        if (!keepView)
        {
            runDay.IsChecked = false;
            sceneClock.Reset();
            gpu.SceneTime = 0;
        }
        AnimateWorld();
        gpu.SkyState = null;
        weather.ItemsSource = new Named<WeatherProfile?>[] { new(UiText.Viewport_StudioLighting, null) }
            .Concat(
                profiles.Select(p => new Named<WeatherProfile?>(
                    p.Chance > 0 ? $"{p.Name}  {p.Chance}%" : p.Name,
                    p.Profile
                ))
            )
            .ToArray();
        weather.SelectedIndex =
            keepView && previousWeather >= 0 && previousWeather <= profiles.Length ? previousWeather
            : profiles.Length > 0 ? 1
            : 0;
        if (keepView && gpu.Eye != null)
            StreamDetail();
        ApplyWeather();
        motion = animation;
        gpu.UpdateWeapons(motion, 0);
        Pause(paused);
        hide.ItemsSource = new Named<string?>[] { new(UiText.Viewport_ShowAll, null) }
            .Concat(
                scene
                    .Parts.Select(p => p.Surface?.Path)
                    .OfType<string>()
                    .Distinct()
                    .Order()
                    .Select(x => new Named<string?>(
                        string.Format(UiText.Common_Hide, Path.GetFileName(x)),
                        x
                    ))
            )
            .ToArray();
        hide.SelectedIndex = 0;
        caption.Text = scene.Summary;
        UpdateTip();
        Draw();
    }

    void UpdateTip()
    {
        if (scene == null)
        {
            ToolTip.SetTip(externalToolbarTarget ?? caption, backend.Text);
            return;
        }
        ToolTip.SetTip(
            externalToolbarTarget ?? caption,
            backend.Text
                + "\n"
                + string.Join(
                    "\n",
                    scene
                        .Parts.Select(x => x.Surface)
                        .OfType<StudioMaterial>()
                        .Distinct()
                        .Select(x => x.Shader + "   " + x.Path)
                        .Concat(scene.Missing)
                        .Take(32)
                )
        );
    }

    Scene.RenderOptions SoftwareOptions() =>
        new(gpu.Exposure, gpu.LightAngle, gpu.Cut, gpu.Details, gpu.HiddenMaterial);

    void UpdateOptions()
    {
        gpu.Pose = camera with { Wire = wire.IsChecked == true };
        gpu.Cut = (float)cut.Value;
        gpu.LightAngle = (float)light.Value;
        gpu.Details = detail.IsChecked == true;
        gpu.Exposure = (float)exposure.Value;
    }

    public void Draw()
    {
        tools?.Sync(camera);
        if (scene == null || Lifetime.IsCancellationRequested)
            return;
        UpdateOptions();
        RefreshLabels();
        if (!software && scene.IsTerrain && gpu.Eye == null)
            gpu.UpdateWorld(Lifetime.Token);
        if (!software)
        {
            gpu.RequestNextFrameRendering();
            return;
        }
        dirty = true;
        if (drawing)
            return;
        drawing = true;
        RunOperation(async () =>
        {
            try
            {
                while (dirty && !Lifetime.IsCancellationRequested)
                {
                    dirty = false;
                    var model = scene;
                    var pose = camera with { Wire = wire.IsChecked == true };
                    double scale = start == null ? 1 : .55;
                    int width = Math.Clamp((int)(view.Bounds.Width * scale), 240, 1600);
                    int height = Math.Clamp((int)(view.Bounds.Height * scale), 180, 1200);
                    frame?.Dispose();
                    frame = CancellationTokenSource.CreateLinkedTokenSource(Lifetime.Token);
                    var ct = frame.Token;
                    var bg = gpu.Backdrop;
                    var plane = gpu.GridPlane;
                    var options = SoftwareOptions();
                    var result = await Task.Run(
                        () => model.Render(pose, width, height, ct, bg, plane, options),
                        ct
                    );
                    ct.ThrowIfCancellationRequested();
                    if (model != scene)
                        continue;
                    var next = result.Bitmap();
                    view.Source = next;
                    image?.Dispose();
                    image = next;
                }
            }
            finally
            {
                drawing = false;
            }
        });
    }

    async Task MaterialReport()
    {
        if (
            scene is not { } model
            || await OwnerWindow.ChooseSavePath("godbert-materials.tsv") is not string file
        )
            return;
        var lines = MaterialReportRows.Create(
            model,
            surface => software ? UiText.Viewport_Software : gpu.PassStatus(surface)
        );
        await File.WriteAllLinesAsync(file, lines, Lifetime.Token);
        OwnerWindow.SetStatus(string.Format(UiText.Viewport_SavedMeshRecordsTo, model.Parts.Count, file));
    }

    async Task Export(string ext)
    {
        if (
            scene is not { } model
            || await OwnerWindow.ChooseSavePath((model.Limited ? "godbert-partial." : "godbert.") + ext)
                is not string file
        )
            return;
        bool resume = animationTimer.IsEnabled;
        Pause(true);
        var exporting = motion;
        try
        {
            if (ext == "png")
            {
                var snapshot = camera with { Wire = wire.IsChecked == true };
                var width = Math.Clamp((int)view.Bounds.Width, 1, 2048);
                var height = Math.Clamp((int)view.Bounds.Height, 1, 2048);
                var render = BeginOperation(UiText.Viewport_RenderingPNG);
                var bg = gpu.Backdrop;
                var plane = gpu.GridPlane;
                var options = SoftwareOptions();
                var pixels = software
                    ? await Task.Run(
                        () => model.Render(snapshot, width, height, render, bg, plane, options),
                        render
                    )
                    : await gpu.Capture().WaitAsync(TimeSpan.FromSeconds(10), render);
                await Task.Run(() => Pictures.SavePng(pixels, file), render);
                OwnerWindow.SetStatus(string.Format(UiText.Common_FileSaved, file));
                return;
            }
            var ct = BeginOperation(UiText.Viewport_WritingGeometry);
            await Task.Run(
                () =>
                {
                    if (ext == "glb")
                        model.ExportGlb(
                            file,
                            (pixels, stream) =>
                            {
                                using var bitmap = pixels.Bitmap();
                                bitmap.Save(stream, new PngBitmapEncoderOptions());
                            },
                            ct
                        );
                    else
                        model.Export(file, ct);
                },
                ct
            );
        }
        finally
        {
            if (resume && motion == exporting && !Lifetime.IsCancellationRequested)
                Pause(false);
        }
        int missing = model.Parts.Count - model.Textured;
        OwnerWindow.SetStatus(
            string.Format(UiText.Common_FileSaved, file)
                + (
                    ext == "glb" && missing > 0
                        ? string.Format(UiText.Viewport_MeshesWithoutSourceMaterials, missing)
                        : ""
                )
        );
    }

    public override void Cancel()
    {
        StopAmbience();
        ClearResidents();
        base.Cancel();
        frame?.Cancel();
    }

    public override void Dispose()
    {
        soundTimer.Stop();
        StopAmbience();
        ClearResidents();
        sceneTimer.Stop();
        sceneClock.Stop();
        EndDetail();
        StopMoving();
        Pause(true);
        motion = null;
        base.Dispose();
        frame?.Cancel();
        view.Source = null;
        image?.Dispose();
        gpu.Model = null;
        gpu.Batches = [];
        scene = null;
    }
}
