using Avalonia.VisualTree;
using Godbert.Controls;
using Godbert.Desktop;
using Godbert.Studio;
using Godbert.Studio.Animation;
using Godbert.Studio.Rendering;
using Godbert.Workspace;

namespace Godbert.Diagnostics;

sealed partial class Checks
{
    async Task CheckStudio()
    {
        var reference = Environment.GetCommandLineArgs()[^2];
        using var full = new Session(reference, "", Language.ChineseSimplified);
        settings.Clients = [root, reference];
        settings.Characters["Preview"] = new CharacterBuilder(full.GameData).Import(
            new NpcChoice(1018823, "")
        );
        settings.SelectedRider = "Preview";
        var studioWindow = new Shell(null, settings, true)
        {
            Width = 1440,
            Height = 900,
            ShowInTaskbar = false,
            ShowActivated = false,
            Position = new PixelPoint(-30000, -30000),
        };
        studioWindow.Show();
        IEnumerable<T> All<T>()
            where T : Control => studioWindow.GetVisualDescendants().OfType<T>();
        async Task Wait(Func<bool> test, string label)
        {
            for (int i = 0; i < 500; i++)
            {
                await Task.Delay(100);
                if (test())
                {
                    Log(label + " OK");
                    return;
                }
            }
            throw new InvalidOperationException(
                label + " " + string.Join(" ", All<TextBlock>().Select(t => t.Text).TakeLast(8))
            );
        }
        try
        {
            await studioWindow.Connect(
                PageId.Studio,
                root,
                Language.ChineseSimplified,
                Environment.GetCommandLineArgs().Last()
            );
            All<ComboBox>().First(x => x.Items.Cast<object>().Contains("Monsters")).SelectedItem =
                UiText.Studio_Monsters;
            await Wait(
                () => All<ListBox>().Any(x => x.Items.OfType<Subject>().Any(s => s.Id == 5037)),
                "Monster list"
            );
            var list = All<ListBox>().First(x => x.ItemsSource is Subject[]);
            list.SelectedItem = list.Items.OfType<Subject>().First(s => s.Id == 5037);
            await Wait(
                () => All<ListBox>().Any(x => x.Items.OfType<PapFile.MonsterAnimation>().Any()),
                "Index"
            );
            var choices = All<ListBox>().First(x => x.ItemsSource is PapFile.MonsterAnimation[]);
            choices.SelectedItem = choices
                .Items.OfType<PapFile.MonsterAnimation>()
                .First(x => x.Clip.Name == "cbnm_01f_lp0");
            await Wait(
                () =>
                    All<TextBlock>()
                        .Any(t =>
                            t.Text?.Contains("cbnm_mt_id0") is true
                            && t.Text.Contains(Path.GetFileName(reference))
                        ),
                "Rider"
            );
            var panel = All<PlaybackPanel>().Single();
            Require(panel.GetVisualDescendants().OfType<PathIcon>().Count() >= 2, "Transport icons");
            var gpu = panel.GetVisualDescendants().OfType<GpuView>().Single();
            gpu.Pose = gpu.Pose with { Yaw = 1.57f, Pitch = .06f, Zoom = 1.95f };
            await Task.Delay(300);
            Pictures.SavePng(
                await gpu.Capture().WaitAsync(TimeSpan.FromSeconds(10)),
                Path.Combine(scratch, "studio177.png")
            );
            var address = All<Button>()
                .Single(x => x.Content is TextBlock t && t.Text!.StartsWith("m0177 /"));
            address.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            var editor = All<TextBox>().Single(x => x.PlaceholderText?.StartsWith("Game path") == true);
            Require(editor.IsVisible && editor.Text!.EndsWith("m0177b0010.mdl"), "Expand path");
            editor.Text = "chara/monster/m1006/obj/body/b0001/model/m1006b0001.mdl";
            editor.RaiseEvent(
                new Avalonia.Input.KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter }
            );
            Require(All<LoadingLayer>().Any(x => x.IsVisible), "Loader");
            await Wait(
                () =>
                    All<TextBlock>().Any(t => t.Text == "m1006b0001.mdl")
                    && !All<LoadingLayer>().Any(x => x.IsVisible),
                "Open MDL"
            );
            address.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            editor.Text = "chara/monster/m0177/obj/body/b0010/model/m0177b0010.mdl";
            Require(editor.IsFocused, "Path focus");
            address.Focus();
            await Wait(() => All<TextBlock>().Any(t => t.Text == "m0177b0010.mdl"), "Blur MDL");
        }
        finally
        {
            studioWindow.Close();
        }
        Log("DONE");
    }
}
