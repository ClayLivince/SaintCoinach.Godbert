using Avalonia.VisualTree;
using Godbert.Desktop;
using Godbert.Studio;
using Godbert.Studio.Animation;
using Godbert.Studio.Rendering;

namespace Godbert.Diagnostics;

sealed partial class Checks
{
    async Task CheckFxui()
    {
        var w = new Shell(null, settings, true)
        {
            ShowInTaskbar = false,
            ShowActivated = false,
            Position = new PixelPoint(-30000, -30000),
        };
        w.Show();
        IEnumerable<T> All<T>()
            where T : Control => w.GetVisualDescendants().OfType<T>();
        async Task WaitUntil(Func<bool> test, string stage)
        {
            for (int i = 0; i < 1000; i++)
            {
                await Task.Delay(80);
                if (test())
                {
                    Log(stage + " OK");
                    return;
                }
            }
            throw new Exception(
                stage + " " + string.Join(" | ", All<TextBlock>().Select(x => x.Text).TakeLast(10))
            );
        }
        try
        {
            await w.Connect(
                PageId.Studio,
                root,
                Language.ChineseSimplified,
                Environment.GetCommandLineArgs().Last()
            );
            var categories = All<ComboBox>().First(x => x.Items.Cast<object>().Contains("Monsters"));
            categories.SelectedItem = UiText.Studio_Monsters;
            await WaitUntil(
                () =>
                    All<ListBox>()
                        .Any(x =>
                            x.ItemsSource is Subject[]
                            && x.Items.OfType<Subject>().Any(s => s.Model is Xiv.ModelChara)
                        ),
                "Monsters"
            );
            var list = All<ListBox>().First(x => x.ItemsSource is Subject[]);
            var bench = root.Contains("bench");
            int model = bench ? 7102 : 37;
            var subject = list
                .Items.OfType<Subject>()
                .First(x => x.Model is Xiv.ModelChara m && m.Model == model && gameFile(m));
            bool gameFile(Xiv.ModelChara m) => w.Data.Packs.FileExists(m.Resource!.ModelPath);
            Log(subject.Name);
            list.SelectedItem = subject;
            await WaitUntil(
                () => All<ListBox>().Any(x => x.ItemsSource is PapFile.MonsterAnimation[] && x.ItemCount > 0),
                "Index"
            );
            var choices = All<ListBox>().First(x => x.ItemsSource is PapFile.MonsterAnimation[]);
            string clip = bench ? "cbbm_sp03" : "cbbm_sp01";
            var matched = choices
                .Items.OfType<PapFile.MonsterAnimation>()
                .Where(x => x.Clip.Name == clip)
                .ToArray();
            Log(string.Join(" ", matched.Select(x => $"{x.Entry.FileKey:X8}/v{x.Variant}")));
            var actions = await w.Data.MonsterActions();
            var expected = bench ? 52923 : 604;
            var hit = matched.First(x =>
                actions[(x.ModelId, clip)].Any(a => a.Id == expected && a.MatchesFile(x))
            );
            if (!bench)
                Require(
                    matched.Any(x =>
                        !actions[(x.ModelId, clip)].Any(a => a.Id == expected && a.MatchesFile(x))
                    ),
                    "Same-name rejection"
                );
            choices.SelectedItem = hit;
            await WaitUntil(() => All<ComboBox>().Any(x => x.SelectedItem is MonsterAction), "Skill link");
            var skill = (MonsterAction)
                All<ComboBox>().First(x => x.SelectedItem is MonsterAction).SelectedItem!;
            Log(skill.ToString());
            foreach (var cue in skill.Effects)
                Log($"{cue.Path} start={cue.Frame} length={cue.Frames} {cue.Placement}");
            Require(skill.Id == expected, "Wrong action");
            await WaitUntil(
                () =>
                    All<PlaybackPanel>()
                        .Any(p =>
                            p.GetVisualDescendants()
                                .OfType<GpuView>()
                                .Any(gpu => gpu.Model != null && gpu.Fx != null)
                        ),
                "Motion and FX"
            );
            var gpu = All<PlaybackPanel>().Single().GetVisualDescendants().OfType<GpuView>().Single();
            Log(
                $"Total {All<PlaybackPanel>().Single().EndTime()}s FX {gpu.Fx!.Duration} + "
                    + string.Join(" ", gpu.ExtraEffects.Select(x => $"{x.Delay}+{x.Effect.Duration}"))
            );
            Log($"{gpu.ExtraEffects.Length + 1} effects / {gpu.Model!.Summary}");
            await WaitUntil(() => gpu.ParticleVertices > 0, "Rendered particles");
            Require(gpu.ActorPose != null && gpu.Placement != null, "Motion attachment");
            var time = All<PlaybackPanel>()
                .Single()
                .GetVisualDescendants()
                .OfType<Slider>()
                .Single(slider => slider.Name == "PlaybackSeek");
            Require(
                time.Maximum + .001 >= skill.Effects.Max(x => (x.Frame - skill.Frame + x.Frames) / 30f),
                "Event tail"
            );
            var target = All<ComboBox>().First(x => x.SelectedItem?.ToString() == "Target 5m");
            target.SelectedIndex = 0;
            target.SelectedIndex = 2;
            Log("Effect attachment, target and duration OK");
            if (!bench && All<ComboBox>().Single(c => c.SelectedItem is MonsterAction).ItemCount > 1)
            {
                var selector = All<ComboBox>().Single(c => c.SelectedItem is MonsterAction);
                selector.SelectedIndex = 1;
                await WaitUntil(
                    () =>
                        All<PlaybackPanel>()
                            .Any(p =>
                                p.GetVisualDescendants()
                                    .OfType<GpuView>()
                                    .Any(g => g != gpu && g.Model != null)
                            ),
                    "Switch skill"
                );
            }
            Log("DONE");
        }
        finally
        {
            w.Close();
        }
    }
}
