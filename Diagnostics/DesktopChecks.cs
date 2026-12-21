using Avalonia.VisualTree;
using Godbert.Controls;
using Godbert.Desktop;
using Godbert.Studio;
using Godbert.Studio.Rendering;
using Godbert.Workspace;

namespace Godbert.Diagnostics;

static class DesktopChecks
{
    public static async Task Run(string root, Settings pref, string scratch, Action<string> log)
    {
        pref.Notes["1"] = "Example set remark";
        var shell = new Shell(null, pref, true)
        {
            ShowActivated = false,
            ShowInTaskbar = false,
            Position = new PixelPoint(-30000, -30000),
        };
        shell.Show();
        IEnumerable<T> Ui<T>()
            where T : Control => shell.Host.GetVisualDescendants().OfType<T>();
        void Click(string name) =>
            Ui<Button>()
                .First(x => x.Content as string == name || ToolTip.GetTip(x) as string == name)
                .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        async Task Wait(Func<bool> test, string name)
        {
            for (int i = 0; i < 220; i++)
            {
                if (test())
                {
                    log(name + " OK");
                    return;
                }
                await Task.Delay(70);
            }
            throw new Exception(name + " failed");
        }
        async Task Shot(string name)
        {
            await Task.Delay(380);
            using var b = new RenderTargetBitmap(
                new PixelSize((int)shell.Bounds.Width, (int)shell.Bounds.Height)
            );
            b.Render((Control)shell.Content!);
            b.Save(Path.Combine(scratch, name + ".png"), new PngBitmapEncoderOptions());
        }
        try
        {
            if (pref.Paths is { } paths)
                await paths.Feed().Update();
            await shell.Connect(PageId.Workspace, root, Language.ChineseSimplified);
            await Task.Delay(300);
            Ui<TabControl>().First().SelectedIndex = 2;
            await Wait(() => Ui<TextBox>().Count(b => b.PasswordChar == '●') == 4, "Masked tokens");
            await Shot("connections");
            shell.Navigate(PageId.Data);
            await Wait(() => Ui<DataGrid>().Any(d => d.Columns.Count > 0), "Data");
            await Shot("data-ui");
            shell.Navigate(PageId.Icons);
            await Wait(() => Ui<TextBlock>().Any(b => b.Text == "Example set remark"), "Icon notes");
            await Shot("icons-wide");
            shell.Width = 1100;
            await Wait(
                () =>
                    Ui<CheckBox>()
                        .Any(x => x.Content as string == UiText.Common_Preview && x.IsChecked == false),
                "Compact mode"
            );
            await Shot("icons-compact");
            shell.Width = 1450;
            shell.Navigate(PageId.Explorer);
            await Wait(
                () => Ui<TextBox>().Any(b => b.PlaceholderText?.StartsWith("Search path") == true),
                "Explorer"
            );
            var search = Ui<TextBox>().First(b => b.PlaceholderText?.StartsWith("Search path") == true);
            var session = shell.Data;
            var mdl = (string)Subject.Probe(session, false, 1, CancellationToken.None).First().Model;
            log("Model path " + mdl);
            async Task<TabControl> Open(string file, string name)
            {
                var prev = Ui<TabControl>().FirstOrDefault();
                search.Text = file;
                Click(UiText.Explorer_OpenPath);
                await Wait(
                    () =>
                        Ui<TabControl>()
                            .Any(t => t != prev && (t.SelectedItem as TabItem)?.Header as string == name),
                    name + " " + file
                );
                var tabs = Ui<TabControl>().First();
                if (
                    !new[] { "HEX", "Meta" }.All(s =>
                        tabs.Items.OfType<TabItem>().Any(t => t.Header as string == s)
                    )
                )
                    throw new Exception("Universal tabs");
                return tabs;
            }
            var tex = await Open("ui/common/characterbg.tex", "Image");
            await Shot("texture-ui");
            var sound = await Open("sound/battle/enpc/se_enpc_alchemist_goblin_a.scd", "Audio");
            var track = Ui<Expander>().First(e => e.Header?.ToString()?.StartsWith("Track ") == true);
            track.IsExpanded = true;
            await Shot("audio-ui");
            sound.SelectedItem = sound
                .Items.OfType<TabItem>()
                .Single(t => t.Header as string == UiText.Explorer_HexTab);
            await Wait(() => Ui<TextBox>().Any(t => t.Text?.StartsWith("00000000   ") == true), "HEX");
            Click("›");
            await Wait(() => Ui<TextBox>().Any(t => t.Text?.StartsWith("00001000   ") == true), "HEX paging");
            await Shot("hex-ui");
            sound.SelectedItem = sound
                .Items.OfType<TabItem>()
                .Single(t => t.Header as string == UiText.Explorer_Meta);
            await Wait(() => Ui<TextBox>().Any(t => t.Text?.Contains("Format   SCD") == true), "Meta");
            var sample = (SC.FileDefault)session.Packs.GetFile("music/ffxiv/bgm_51_test.scd");
            var range = sample.ReadRange(15000, 40000);
            if (!range.SequenceEqual(sample.GetData().Skip(15000).Take(40000)))
                throw new Exception("Decoded block mismatch");
            log("Cross-block range OK");
            await Open(mdl, "3D");
            await Wait(() => Ui<GpuView>().Any(g => g.Model != null), "Embedded MDL");
            var renderer = Ui<GpuView>().Single();
            var front = await renderer.Capture().WaitAsync(TimeSpan.FromSeconds(10));
            renderer.Pose = renderer.Pose with { Yaw = renderer.Pose.Yaw + 1f };
            var rotated = await renderer.Capture().WaitAsync(TimeSpan.FromSeconds(10));
            if (front.Bgra.SequenceEqual(rotated.Bgra))
                throw new Exception("Empty or static embedded viewport");
            Pictures.SavePng(front, Path.Combine(scratch, "explorer-mdl.png"));
            log("Embedded GPU frame and orbit OK");
            await Shot("model-ui");
            await Open("vfx/ws/wsw_fastblade/eff/wsw_fast1t0m.avfx", "3D");
            await Wait(() => Ui<GpuView>().Any(g => g.Fx != null), "Embedded AVFX");
            await Shot("effect-ui");
            await Open("chara/human/c0101/animation/a0001/bt_common/resident/idle.pap", "3D");
            await Wait(() => Ui<GpuView>().Any(g => g.Model != null), "Embedded PAP");
            log("DONE");
        }
        finally
        {
            shell.Close();
        }
    }
}
