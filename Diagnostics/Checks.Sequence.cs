using Avalonia.VisualTree;
using Godbert.Controls;
using Godbert.Studio;
using Godbert.Studio.Animation;
using Godbert.Studio.Rendering;
using Godbert.Workspace;

namespace Godbert.Diagnostics;

sealed partial class Checks
{
    async Task CheckSequence()
    {
        if (Environment.GetCommandLineArgs() is [.., var db, _] && File.Exists(db))
            settings.Database = db;
        using var game = new Session(
            root,
            Environment.GetCommandLineArgs().Last(),
            Language.ChineseSimplified
        );
        var library = new StudioLibrary(game, settings);
        var attack = new StudioClip("attack.pap", Timeline: "attack") { Stage = "Action" };
        var contact = new StudioClip("contact.avfx", Timeline: "attack", Frame: 27) { Stage = "Action" };
        var targetLayer = contact with { Timeline = "impact", Frame = 0, Stage = "Hit" };
        var linked = attack.Overlays([
            attack,
            contact,
            targetLayer,
            targetLayer with
            {
                Path = "spark.avfx",
                Frame = 2,
            },
            targetLayer with
            {
                Frame = 5,
            },
        ]);
        Require(
            linked.Select(item => item.Frame).SequenceEqual(new[] { 27, 29, 32 }),
            "Target layer synchronization"
        );
        foreach (var key in new[] { "sp63", "sp78_loop", "sp72", "sp91" })
        {
            if (
                !game.Packs.TryGetFile(
                    $"chara/human/c0101/animation/a0001/bt_common/emote_sp/{key}.pap",
                    out var file
                )
            )
                continue;
            var bytes = file.GetData();
            var events = MotionEvents.Read(game.Packs, bytes, 0, 0, null, null, Log);
            Log(
                $"{key} props {AssetInspector.HeldProps(bytes, 0).Length} FX {events.Effects.Length} sounds {events.Sounds.Length}"
            );
            if (key == "sp78_loop")
                Require(
                    events.Effects.Count(x => x.Path.EndsWith("emt_sp078_2lpc0c.avfx")) == 8,
                    "PAP effect repetitions"
                );
        }
        if (!root.Contains("bench", StringComparison.OrdinalIgnoreCase))
            foreach (int id in new[] { 141, 144 })
            {
                var choices = library.Resolve(library.Browse(5, token).First(a => a.Id == id), null, token);
                var skill = choices.First(c => c.Path.EndsWith(".pap"));
                var events = skill.Sequence ?? choices;
                var effects = events.Where(c => c.Path.EndsWith(".avfx")).ToArray();
                using var spell = new PlaybackPanel(
                    game.Packs,
                    game.Packs.GetFile(skill.Path).GetData(),
                    () => null,
                    skill.Clip,
                    true,
                    effects,
                    skill.Frame,
                    skill.Path,
                    autoEffects: true,
                    sequence: skill.Sequence,
                    self: skill.Self,
                    game: game,
                    settings: settings
                );
                var window = new Window
                {
                    Content = spell,
                    Width = 840,
                    Height = 700,
                    ShowActivated = false,
                    ShowInTaskbar = false,
                    Position = new PixelPoint(-30000, -30000),
                };
                window.Show();
                try
                {
                    var view = spell.GetVisualDescendants().OfType<GpuView>().Single();
                    for (int j = 0; j < 250 && (view.Model == null || view.Fx == null); j++)
                        await Task.Delay(80);
                    Require(view.TargetSpan == 5, "Default ranged framing");
                    var range = spell
                        .GetVisualDescendants()
                        .OfType<ComboBox>()
                        .Single(x => x.SelectedItem?.ToString() == "Target 5m");
                    range.SelectedIndex = 0;
                    Require(view.TargetSpan == 0, "Self framing");
                    range.SelectedIndex = 3;
                    Require(view.TargetSpan == 10, "Distant framing");
                    range.SelectedIndex = 2;
                    if (id == 141)
                        Require(
                            effects.Count(c => c.Path.EndsWith("mgc_fire1t0t.avfx")) == 1,
                            "Single impact"
                        );
                    if (id == 141)
                    {
                        var button = spell
                            .GetVisualDescendants()
                            .OfType<Button>()
                            .Single(x => x.Content?.ToString() == "Target model");
                        var flyout = (Avalonia.Controls.Flyout)button.Flyout!;
                        flyout.ShowAt(button);
                        await Task.Delay(150);
                        var list = ((Control)flyout.Content!)
                            .GetVisualDescendants()
                            .OfType<ListBox>()
                            .Single();
                        for (
                            int j = 0;
                            j < 150
                                && !list.Items.OfType<Named<object?>>().Any(x => x.Value is Xiv.ModelChara);
                            j++
                        )
                            await Task.Delay(80);
                        list.SelectedItem = list
                            .Items.OfType<Named<object?>>()
                            .First(x => x.Value is Xiv.ModelChara m && m.Model == 37);
                        for (int j = 0; j < 750 && !button.IsEnabled; j++)
                            await Task.Delay(80);
                    }
                    else
                        await spell.SetTarget(game, new CharacterPreset());
                    Require(view.TargetSize > 0, "Missing target model");
                    Require(
                        spell.ReactionDuration > 0
                            && spell.Impacts.SequenceEqual(new[] { id == 141 ? 86 : 27 }),
                        "Expected one damage cue"
                    );
                    var target = spell.TargetMotion!;
                    var points = target.Scene.Parts.SelectMany(p => p.Positions);
                    target.Sample(0.1f);
                    var idle = points.ToArray();
                    target.Sample(0.1f, 0.13f);
                    var delta = idle.Zip(points, System.Numerics.Vector3.Distance).Max();
                    Log($"Hit displacement {delta}");
                    Require(delta > .0001f && delta < view.TargetSize, "Target deformation");
                    target.Sample(0.1f);
                    Require(idle.SequenceEqual(points), "Target seek recovery");
                    Log(
                        $"Target {view.TargetSize} reaction {spell.ReactionDuration} at {string.Join(",", spell.Impacts)}"
                    );
                    range.SelectedIndex = 0;
                    Require(view.TargetSize == 0, "Self must hide target");
                    range.SelectedIndex = 2;
                    Require(view.TargetSize > 0, "Restore target");
                    var slider = spell
                        .GetVisualDescendants()
                        .OfType<Slider>()
                        .Single(slider => slider.Name == "PlaybackSeek");
                    int cue = effects.First(c => c.Path.Contains(id == 141 ? "fire1c0t" : "thnd1c0c")).Frame;
                    foreach (int frame in new[] { -15, 3, 8, 17, 25, 31, 35 })
                    {
                        slider.Value = (cue + frame - skill.Frame) / 30d;
                        var shot = await view.Capture().WaitAsync(TimeSpan.FromSeconds(5));
                        Pictures.SavePng(shot, Path.Combine(scratch, $"range{id}f{frame}.png"));
                        Log($"{id} {frame} {view.ParticleVertices} {view.Backend} {view.DirectError}");
                    }
                }
                finally
                {
                    window.Close();
                }
            }
        var battle = AssetInspector
            .TimelineEvents(game.Packs.GetFile("chara/action/ws/bt_swd_sld/wsh001.tmb").GetData())
            .ToArray();
        var timed = battle.Where(c => c.Timing != null).OrderBy(c => c.Frame).ToArray();
        Require(
            timed.Length >= 2
                && timed[0].Timing!.Value is { Frames: 12, Start: 0, End: 16 }
                && timed[1].Frame == 11
                && Math.Abs(timed[0].Timing!.Value.Sample(.2f, 30) - 8 / 30f) < .0001
                && Math.Abs(timed[1].Timing!.Value.Sample(0, 30) - 11 / 30f) < .0001,
            "Fast Blade timing"
        );
        Log("Fast Blade C010 remapping OK");
        var item = library.Browse(5, token).First(a => a.Id == 5);
        var first = library.Resolve(item, null, token).First();
        var steps = first.Sequence ?? throw new Exception("Missing Teleport sequence");
        var maskPixels = SaintCoinach.Imaging.ImageConverter.GetA8R8G8B8(
            [0, 80, 125, 255, 7],
            SaintCoinach.Imaging.ImageFormat.A8,
            2,
            2
        );
        Require(
            maskPixels.SequenceEqual(
                new byte[] { 255, 255, 255, 0, 255, 255, 255, 80, 255, 255, 255, 125, 255, 255, 255, 255 }
            ),
            "A8 coverage and mip boundary"
        );
        Log("Teleport cast asset available " + game.Packs.FileExists("vfx/common/eff/cmpp_djcas0c.avfx"));
        var release = steps.Single(c => c.Path.EndsWith("pop_tlep1t0h.avfx"));
        Require(
            steps.Any(s => s.Frame == release.Frame && s.Clip?.EndsWith("_3b") == true),
            "Teleport release cue"
        );
        Log(
            $"Self {first.Self} sequence "
                + string.Join(",", steps.Select(s => s.Frame + " " + (s.Clip ?? s.Path)))
        );
        using var panel = new PlaybackPanel(
            game.Packs,
            game.Packs.GetFile(first.Path).GetData(),
            () => null,
            first.Clip,
            true,
            steps.Where(s => s.Path.EndsWith(".avfx")).ToArray(),
            first.Frame,
            first.Path,
            autoEffects: true,
            sequence: steps,
            self: first.Self
        );
        var w = new Window
        {
            Content = panel,
            Width = 850,
            Height = 750,
            ShowActivated = false,
            ShowInTaskbar = false,
            Position = new PixelPoint(-30000, -30000),
        };
        w.Show();
        try
        {
            var gpu = panel.GetVisualDescendants().OfType<GpuView>().Single();
            for (int j = 0; j < 250 && (gpu.Model == null || gpu.Fx == null); j++)
                await Task.Delay(80);
            Log($"{gpu.Backend} {gpu.DirectError} {panel.MotionCount} clips {panel.EndTime()}s");
            Require(panel.MotionCount >= 2 && gpu.Fx != null, "Load sequence");
            var seek = panel
                .GetVisualDescendants()
                .OfType<Slider>()
                .Single(slider => slider.Name == "PlaybackSeek");
            foreach (int frame in new[] { 30, 110, 149, 155, 160, 166, 171, 178 })
            {
                seek.Value = frame / 30d;
                var picture = await gpu.Capture().WaitAsync(TimeSpan.FromSeconds(5));
                Pictures.SavePng(picture, Path.Combine(scratch, "teleportF" + frame + ".png"));
                if (frame == 178)
                    Require(gpu.ActorVisibility == 0, "Teleport C094 fade");
                if (frame == 166)
                    Require(
                        gpu.ActorVisibility == 1 && gpu.ParticleVertices > 0,
                        "Teleport raised hand and flash"
                    );
                Log($"Frame {frame} vertices {gpu.ParticleVertices}");
            }
            foreach (
                var (step, i) in steps.Where(s => s.Path.EndsWith(".pap")).Select((s, i) => (s, i)).Reverse()
            )
            {
                seek.Value = step.Frame / 30d + .15;
                Require(panel.MotionIndex == i, "Seek segment " + i);
                var shot = await gpu.Capture().WaitAsync(TimeSpan.FromSeconds(5));
                Pictures.SavePng(shot, Path.Combine(scratch, "teleport" + i + ".png"));
                Log($"Step {i} particles {gpu.ParticleVertices} {gpu.Backend} {gpu.DirectError}");
            }
        }
        finally
        {
            w.Close();
        }
        Log("DONE");
    }
}
