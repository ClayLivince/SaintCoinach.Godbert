using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using Godbert.Controls;
using Godbert.Desktop;
using Godbert.Studio;
using Godbert.Studio.Rendering;
using Godbert.Studio.Viewport;

namespace Godbert.Diagnostics;

sealed partial class Checks
{
    async Task CheckWorldUi()
    {
        var w = new Shell(null, settings, true)
        {
            Width = 1450,
            Height = 900,
            ShowActivated = false,
            ShowInTaskbar = false,
            Position = new PixelPoint(-30000, -30000),
        };
        w.Show();
        try
        {
            await w.Connect(
                PageId.Studio,
                root,
                Language.ChineseSimplified,
                Environment.GetCommandLineArgs().Last()
            );
            bool middleLaNoscea = Environment.GetCommandLineArgs().Contains("--middle-la-noscea");
            using var studio = new StudioPage(w, middleLaNoscea ? "territory:134" : "territory:148");
            var host = new Window
            {
                Content = studio.View,
                Width = 1390,
                Height = 900,
                ShowActivated = false,
                ShowInTaskbar = false,
                Position = new PixelPoint(-30000, -30000),
            };
            host.Show();
            try
            {
                IEnumerable<T> Visible<T>()
                    where T : Control =>
                    host.GetVisualDescendants().OfType<T>().Where(c => c.IsEffectivelyVisible);
                async Task WaitFor(Func<bool> condition, string message)
                {
                    for (int i = 0; i < 600; i++)
                    {
                        await Task.Delay(100);
                        if (condition())
                            return;
                    }
                    throw new InvalidOperationException(message);
                }
                void SaveWindow(string name)
                {
                    using var screenshot = new RenderTargetBitmap(new PixelSize(1390, 900));
                    screenshot.Render(host);
                    screenshot.Save(Path.Combine(scratch, name), new PngBitmapEncoderOptions());
                }
                var settingsButton = Visible<Button>()
                    .Single(button => ToolTip.GetTip(button) as string == UiText.Viewport_Settings);
                Require(
                    !Visible<Expander>().Any(section => section.Header as string == UiText.Viewport_Viewer),
                    "Viewer settings should start collapsed"
                );
                if (middleLaNoscea)
                {
                    await WaitFor(
                        () =>
                            Visible<GpuView>()
                                .Any(view => view.Model?.IsTerrain == true && view.SkyState != null),
                        "Default terrain"
                    );
                    var initial = Visible<GpuView>().First();
                    Require(initial.Exposure == 1, "Default exposure before opening settings");
                    Pictures.SavePng(await initial.Capture(), Path.Combine(scratch, "initial.png"));
                    SaveWindow("initial-ui.png");
                }
                settingsButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                await WaitFor(
                    () =>
                        Visible<Expander>()
                            .Any(section => section.Header as string == UiText.Viewport_Objects),
                    "Terrain settings"
                );
                foreach (var section in Visible<Expander>().ToArray())
                    section.IsExpanded = true;
                await WaitFor(
                    () =>
                        Visible<CheckBox>()
                            .Any(c => c.Content as string == UiText.Studio_HighModelsNearbyOnly),
                    "Terrain toolbar"
                );
                var gpu = Visible<GpuView>().First();
                var time = Visible<ComboBox>()
                    .Single(c => c.Items.Count == 24 && c.Items[0] as string == "00:00");
                var sky = Visible<ComboBox>().Single(c => c.SelectedItem is Named<WeatherProfile?>);
                var flight = Visible<CheckBox>().Single(c => c.Content as string == UiText.Viewport_Fly);
                var orbitEye = gpu.RenderEye;
                var before = await gpu.Capture();
                Pictures.SavePng(before, Path.Combine(scratch, "orbit.png"));
                var exposure = Visible<Slider>()
                    .Single(control => control.Minimum == .25 && control.Maximum == 2.5);
                Require(exposure.Value == 1 && gpu.Exposure == 1, "Opening settings changed exposure");
                exposure.Value = .25;
                Require(gpu.Exposure == .25f, "Exposure slider disconnected");
                var dimmed = await gpu.Capture();
                Pictures.SavePng(dimmed, Path.Combine(scratch, "dimmed.png"));
                Require(
                    dimmed.Bgra.Average(value => (double)value) < before.Bgra.Average(value => (double)value),
                    "Map exposure unchanged"
                );
                if (middleLaNoscea)
                    SaveWindow("dimmed-ui.png");
                exposure.Value = 1;
                flight.IsChecked = true;
                await Task.Delay(1600);
                var after = await gpu.Capture();
                Pictures.SavePng(after, Path.Combine(scratch, "fly.png"));
                Log(
                    $"Fly {gpu.Eye} {gpu.Backend} fog {gpu.FogDraws} cloud {gpu.CloudDraws} water {gpu.WaterDraws} details {gpu.Details} {gpu.DirectError}"
                );
                Require(
                    gpu.Eye == orbitEye && gpu.Eye != null && gpu.FogDraws == 1 && gpu.WaterDraws > 0,
                    "Fly changed projection or lost weather"
                );
                flight.IsChecked = false;
                if (middleLaNoscea)
                {
                    Log("Weather menu " + string.Join(" / ", sky.Items));
                    await CheckSkyExposure(gpu);
                    Log("DONE");
                    return;
                }
                Control Menu(string prefix) =>
                    (Control)
                        (
                            (Flyout)
                                Visible<Button>()
                                    .Single(c =>
                                        c.Flyout is Flyout
                                        && c.Content?.ToString()?.StartsWith(prefix) == true
                                    )
                                    .Flyout!
                        ).Content!;
                var actors = Menu("ENPC layers");
                Log(
                    $"Terrain UI full {gpu.Model?.FullGeometry} weather {sky.Items.Count} hours {time.Items.Count} ENPC {actors.GetLogicalDescendants().OfType<CheckBox>().Count()}"
                );
                Log("Weather menu " + string.Join(" / ", sky.Items));
                Require(
                    sky.Items.Cast<object>().Count(p => p.ToString()!.Contains("30%")) == 2,
                    "WeatherRate grouping"
                );
                Require(
                    sky.Items.Cast<object>().Skip(1).All(p => !p.ToString()!.Contains("#")),
                    "Missing Weather names"
                );
                time.SelectedIndex = 19;
                sky.SelectedIndex = 2;
                var old = gpu.Model;
                void ApplyLayers(Control menu, Func<CheckBox, bool> select)
                {
                    foreach (var box in menu.GetLogicalDescendants().OfType<CheckBox>().Where(select).Take(2))
                        box.IsChecked = true;
                    menu.GetLogicalDescendants()
                        .OfType<Button>()
                        .Single(b => b.Content as string == UiText.Common_Apply)
                        .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                }
                ApplyLayers(Menu("Markers"), b => b.Content?.ToString()?.StartsWith("VFX ") == true);
                await WaitFor(() => gpu.Model != old, "Marker selection");
                int points = gpu.Model!.Points.Count(p => p.Kind == "VFX");
                var marks = gpu
                    .Model.Parts.Where(m => m.Surface?.Path.StartsWith("marker/") == true)
                    .ToArray();
                Log($"VFX markers {points} in {marks.Length} batches");
                var marker = gpu.Model.Markers.First();
                var centered = System.Numerics.Matrix4x4.CreateTranslation(-marker.Position);
                var tip = ModelViewport.MarkerText([marker], centered, 800, 600, new(400, 300));
                Require(
                    tip != null
                        && tip.Contains(marker.Kind)
                        && tip.Contains(marker.Layer)
                        && tip.Contains("#" + marker.Id)
                        && ModelViewport.MarkerText([marker], centered, 800, 600, new(415, 300)) == null,
                    "marker hover"
                );
                Log("Hover " + tip);
                Require(
                    points > 0
                        && marks.All(m => m.Surface!.Path == "marker/VFX")
                        && marks.Sum(m => m.Positions.Length) == 6 * points,
                    "Incorrect marker filter"
                );
                old = gpu.Model;
                var viewport = studio.Viewport;
                var checks = actors.GetLogicalDescendants().OfType<CheckBox>().ToArray();
                foreach (var box in checks)
                    box.IsChecked = true;
                ApplyLayers(actors, _ => false);
                Require(
                    gpu.Model == old && viewport.ResidentPoints.Count > 4,
                    "ENPC overlay rebuilt the terrain"
                );
                Require(
                    time.SelectedIndex == 19 && sky.SelectedIndex == 2,
                    "Weather lost after changing residents"
                );
                flight.IsChecked = true;
                var location = viewport.ResidentPoints.First();
                var offset = System.Numerics.Vector3.TransformNormal(
                    new(0, 0, 6),
                    System.Numerics.Matrix4x4.Transpose(gpu.ViewRotation)
                );
                gpu.Eye = location.Position + offset;
                viewport.Draw();
                await WaitFor(() => viewport.ActiveResidents.Any(), "Near ENPC did not load");
                var visibleActors = viewport.ActiveResidents.ToArray();
                Log(
                    $"Residents {visibleActors.Length}/{viewport.ResidentPoints.Count} from {checks.Length} layers"
                );
                Require(
                    visibleActors.Length <= 4
                        && visibleActors.All(actor =>
                            !string.IsNullOrWhiteSpace(actor.Name)
                            && System.Numerics.Vector3.Distance(actor.Point.Position, gpu.Eye.Value) <= 30
                        ),
                    "ENPC budget"
                );
                var near = visibleActors.FirstOrDefault(actor => actor.Animation != null);
                if (near != null)
                {
                    var animated = gpu.Batches.First(b => ReferenceEquals(b.Resident, near));
                    var rest = animated.Vertices.ToArray();
                    gpu.SceneTime = .7f;
                    gpu.SampleResidents();
                    Require(!animated.Vertices.SequenceEqual(rest), "Resident pose stayed static");
                }
                gpu.Eye = new(90000, 0, 0);
                viewport.Draw();
                await Task.Delay(300);
                Require(
                    !viewport.ActiveResidents.Any() && gpu.Batches.All(b => b.Resident == null),
                    "Distant ENPC retained"
                );
                flight.IsChecked = false;
                old = gpu.Model;
                ApplyLayers(
                    Menu("Layers"),
                    b =>
                        b.Content?.ToString()?.StartsWith("Terrain") == true
                        || b.Content?.ToString()?.StartsWith("bg /") == true
                );
                await WaitFor(() => gpu.Model != old, "Scenery selection");
                Require(
                    gpu.Model!.Layers.Count() == 2
                        && gpu.Model.Layers.Contains("Terrain")
                        && viewport.ResidentPoints.Count > 4,
                    "Layer isolation or NPC overlay lost"
                );
                Log("DONE");
            }
            finally
            {
                host.Close();
            }
        }
        finally
        {
            w.Close();
        }
    }
}
