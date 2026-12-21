using Avalonia.VisualTree;
using Godbert.Controls;
using Godbert.Studio;
using Godbert.Studio.Animation;
using Godbert.Studio.Rendering;
using Godbert.Workspace;

namespace Godbert.Diagnostics;

sealed partial class Checks
{
    async Task CheckRampart()
    {
        using var game = new Session(
            root,
            Environment.GetCommandLineArgs().Last(),
            Language.ChineseSimplified
        );
        const string dualUvEffect = "vfx/action/ab_2kt018/eff/ab_2kt018c0t.avfx";
        if (game.Packs.TryGetFile(dualUvEffect, out var warpFile))
        {
            var warp = new Effect(game.Packs, warpFile.GetData(), token);
            warp.Build(.1f, System.Numerics.Matrix4x4.Identity);
            var layered = warp
                .Draws.Where(draw => draw.Second != null && draw.Distortion != null && draw.Power != 0)
                .ToArray();
            Require(
                layered.Any(draw => draw.DistortSecondary && !draw.DistortPrimary)
                    && layered.Any(draw => draw.DistortPrimary && !draw.DistortSecondary),
                "distortion UV targets"
            );
            Log($"Independent UV distortion {layered.Length} draws");
        }
        var library = new StudioLibrary(game, settings);
        var row = library.Browse(5, token).First(a => a.Id == 7531);
        var choices = library.Resolve(row, null, token);
        bool checkedShield = false;
        foreach (var step in choices.SelectMany(c => c.Sequence ?? [c]).DistinctBy(x => x.Path))
        {
            Log($"{step.Path} {step.Placement} {step.Frame}");
            if (!step.Path.EndsWith(".avfx"))
                continue;
            var bytes = game.Packs.GetFile(step.Path).GetData();
            var fx = new Effect(game.Packs, bytes, token);
            var description = AssetInspector.Describe(step.Path, bytes, token);
            var textures = AvfxFile
                .Read(bytes)
                .Textures.Where(texture => !string.IsNullOrWhiteSpace(texture))
                .ToArray();
            Require(
                textures.All(path =>
                    description.RelatedFiles.Contains(path, StringComparer.OrdinalIgnoreCase)
                ),
                "Missing AVFX texture link"
            );
            Log($"Meta {textures.Length} textures, {description.RelatedFiles.Length} related files");
            Log(fx.Summary);
            if (step.Path.EndsWith("pc_rol001c0c.avfx"))
            {
                Require(
                    fx.Revision.M11 == 5
                        && fx.Revision.M22 == 5
                        && fx.Revision.M33 == 5
                        && fx.Revision.M42 == 1,
                    "Incorrect Rampart scale"
                );
                var hit = step with { Frame = 10, Stage = "Hit", Friendly = false, Self = false };
                var timing = new EffectTimeline(
                    [(fx, hit), (fx, hit with { Frame = 12 }), (fx, hit with { Frame = -6, Stage = "Cast" })],
                    0,
                    60
                );
                Require(
                    timing.Impacts.SequenceEqual(new[] { 10, 12 })
                        && Math.Abs(timing.LocalFrame(0) + 6) < .001f,
                    "fast impacts and overlay preroll"
                );
                Require(
                    Math.Abs(timing.EffectTime(0) - timing.Layers.Last().Delay) < .001f,
                    "overlay alignment at double speed"
                );
                // The placement must scale the entire effect exactly once, including its
                // revised origin, particle models and billboard extents.
                if (step.Placement is { } placement)
                {
                    fx.Build(.3f, System.Numerics.Matrix4x4.Identity, placement);
                    var baseline = fx.Stream[..fx.Used].ToArray();
                    Require(
                        fx.Draws.Any(draw => draw.Blend == AvfxBlendMode.Screen && draw.ColorProgram != null),
                        "native screen blend"
                    );
                    fx.Build(
                        .3f,
                        System.Numerics.Matrix4x4.Identity,
                        placement with
                        {
                            Scale = placement.Scale * 2,
                        }
                    );
                    Require(fx.Used == baseline.Length && fx.Used > 0, "scaled particle count");
                    for (int vertex = 0; vertex < fx.Used; vertex += 10)
                    for (int axis = 0; axis < 3; axis++)
                        Require(
                            Math.Abs(fx.Stream[vertex + axis] - 2 * baseline[vertex + axis]) < .001f,
                            "double placement scale"
                        );
                }
                checkedShield = true;
            }
            for (int f = 0; f < fx.Duration * 60; f += 6)
            {
                fx.Build(f / 60f, System.Numerics.Matrix4x4.Identity, step.Placement);
                var a = fx.Stream[..fx.Used].ToArray();
                if (a.Length == 0)
                    continue;
                string Range(int n)
                {
                    var s = Enumerable.Range(0, a.Length / 10).Select(i => a[i * 10 + n]);
                    return $"{s.Min():F2}..{s.Max():F2}";
                }
                Log($"{f} {fx.Draws.Count} X {Range(0)} Y {Range(1)} Z {Range(2)}");
            }
        }
        Require(checkedShield, "Missing Rampart effect");
        var skill = choices.First(c => c.Path.EndsWith(".pap"));
        var layers = (skill.Sequence ?? choices).Where(c => c.Path.EndsWith(".avfx")).ToArray();
        using var panel = new PlaybackPanel(
            game.Packs,
            game.Packs.GetFile(skill.Path).GetData(),
            () => null,
            skill.Clip,
            true,
            layers,
            skill.Frame,
            skill.Path,
            autoEffects: true,
            sequence: skill.Sequence,
            self: skill.Self,
            game: game,
            settings: settings
        );
        var win = new Window
        {
            Content = panel,
            Width = 840,
            Height = 700,
            ShowActivated = false,
            ShowInTaskbar = false,
            Position = new PixelPoint(-30000, -30000),
        };
        win.Show();
        try
        {
            var view = panel.GetVisualDescendants().OfType<GpuView>().Single();
            for (int j = 0; j < 300 && (view.Model == null || view.Fx == null); j++)
                await Task.Delay(80);
            foreach (int frame in new[] { 4, 18, 42, 62 })
            {
                panel.SeekFrame(layers.First().Frame + frame * .5f - skill.Frame);
                var shot = await view.Capture().WaitAsync(TimeSpan.FromSeconds(12));
                Pictures.SavePng(shot, Path.Combine(scratch, $"rampart{frame}.png"));
                Log(
                    $"Rampart {frame} time {view.FxTime}/{view.Fx?.Duration} {view.ParticleVertices} {view.Backend} {view.DirectError}"
                );
                Require(Math.Abs(view.FxTime - frame / 60f) < .002f, "Incorrect AVFX clock");
                Require(view.ParticleVertices > 0, "Rampart not visible");
                var particles = await view.InspectParticles(token);
                Require(particles.Length > 0, "Missing particle trace");
                var selected = particles.First();
                var particle = selected.Particle;
                Require(
                    particle.VertexCount > 0 && particle.MinimumUv.X <= particle.MaximumUv.X,
                    "Invalid particle stream"
                );
                view.ParticleSelection = (selected.Layer, new ParticleFilter(particle.Index, true));
                var single = await view.InspectParticles(token);
                Require(
                    single.Length == 1
                        && single[0] == selected with { Particle = particle with { FirstVertex = 0 } },
                    "Particle isolation"
                );
                view.ParticleSelection = (selected.Layer, new ParticleFilter(particle.Index, false));
                var muted = await view.InspectParticles(token);
                Require(muted.Length == particles.Length - 1, "Particle suppression");
                view.ParticleSelection = null;
                var replay = await view.InspectParticles(token);
                Require(replay.SequenceEqual(particles), "Particle replay mismatch");
                Log(
                    $"Particle {particle.Index} {selected.Source} {particle.TexturePath} {particle.MinimumUv} to {particle.MaximumUv}"
                );
            }
        }
        finally
        {
            win.Close();
        }
        Log("DONE");
    }
}
