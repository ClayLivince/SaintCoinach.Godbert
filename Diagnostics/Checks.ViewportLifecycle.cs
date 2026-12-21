using Avalonia.VisualTree;
using Godbert.Desktop;
using Godbert.Studio;
using Godbert.Studio.Rendering;

namespace Godbert.Diagnostics;

sealed partial class Checks
{
    async Task CheckViewportLifecycle()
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
        IEnumerable<T> All<T>()
            where T : Control => w.GetVisualDescendants().OfType<T>();
        async Task Wait(Func<bool> test)
        {
            for (int i = 0; i < 300; i++)
            {
                await Task.Delay(75);
                if (test())
                    return;
            }
            throw new Exception("Viewport did not load");
        }
        try
        {
            await w.Connect(
                PageId.Studio,
                root,
                Language.ChineseSimplified,
                Environment.GetCommandLineArgs().Last()
            );
            var gpu = All<GpuView>().First();
            var page = w.Host.Content;
            w.Host.Content = null;
            await Task.Delay(5500);
            w.Host.Content = page;
            await Wait(() => All<ListBox>().Any(l => l.ItemsSource is Subject[] a && a.Length > 0));
            var list = All<ListBox>().First(l => l.ItemsSource is Subject[]);
            var bracelet = list.Items.Cast<Subject>().First(s => s.Id == 51199);
            list.SelectedItem = bracelet;
            list.ScrollIntoView(bracelet);
            await Wait(() => list.ContainerFromItem(bracelet) != null);
            var row = list.ContainerFromItem(bracelet)!;
            row.RaiseEvent(
                new TappedEventArgs(
                    InputElement.TappedEvent,
                    new PointerEventArgs(
                        InputElement.PointerReleasedEvent,
                        row,
                        new Pointer(24, PointerType.Mouse, true),
                        w,
                        default,
                        1,
                        new PointerPointProperties(),
                        KeyModifiers.None
                    )
                )
            );
            await Wait(() => gpu.Active && gpu.Model != null);
            All<Button>()
                .Single(button =>
                    button.IsEffectivelyVisible
                    && ToolTip.GetTip(button) as string == UiText.Viewport_Settings
                )
                .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            await Wait(() => All<Slider>().Count(slider => slider.IsEffectivelyVisible) == 3);
            var sliders = All<Slider>().Where(s => s.IsEffectivelyVisible).ToArray();
            Require(sliders.Length == 3 && sliders.All(s => s.IsEffectivelyEnabled), "Sliders disabled");
            Log(gpu.Backend + " " + gpu.Model!.Summary);
            var previous = await gpu.Capture().WaitAsync(TimeSpan.FromSeconds(5));
            foreach (var slider in sliders)
            {
                double initial = slider.Value;
                slider.Value = slider.Maximum;
                var current = await gpu.Capture().WaitAsync(TimeSpan.FromSeconds(5));
                Require(!current.Bgra.SequenceEqual(previous.Bgra), "Unchanged slider " + slider.Maximum);
                slider.Value = initial;
            }
            Log("GPU sliders OK");
            var scene = gpu.Model;
            Pixels Cpu(Scene.RenderOptions o) => scene.Render(gpu.Pose, 420, 340, token, 0x808080, 0, o);
            var normal = Cpu(new());
            foreach (
                var option in new Scene.RenderOptions[]
                {
                    new(Exposure: .4f),
                    new(LightAngle: 2),
                    new(Cut: 1),
                }
            )
                Require(!normal.Bgra.SequenceEqual(Cpu(option).Bgra), "CPU slider unchanged");
            Log("CPU sliders OK");
            await Task.Delay(300);
            using var shot = new RenderTargetBitmap(new PixelSize(1450, 900));
            shot.Render(w);
            shot.Save(Path.Combine(scratch, "bracelet.png"), new PngBitmapEncoderOptions());
        }
        finally
        {
            w.Close();
        }
        Log("DONE");
    }
}
