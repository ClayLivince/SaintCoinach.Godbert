using Godbert.Controls;
using Godbert.Studio.Rendering;
using Godbert.Workspace;

namespace Godbert.Diagnostics;

sealed partial class Checks
{
    async Task CheckParticleLayers(bool openGl)
    {
        using var session = new Session(root, "", Language.ChineseSimplified);
        var view = new GpuView(openGl) { Pose = Camera.Default };
        var window = new Window
        {
            Content = view,
            Width = 600,
            Height = 480,
            ShowActivated = false,
            ShowInTaskbar = false,
            Position = new PixelPoint(-30000, -30000),
        };
        window.Show();
        try
        {
            int tested = 0;
            foreach (
                var path in new[]
                {
                    "vfx/action/ab_2ast027/eff/abi_as027c0h.avfx",
                    "bg/ex3/01_nvt_n4/common/vfx/eff/b3553stg02_y1.avfx",
                    "bg/ex2/01_gyr_g3/common/vfx/eff/b1288_wbr1_u.avfx",
                    "bg/ex2/01_gyr_g3/common/vfx/eff/b1292_sel1_u.avfx",
                    "bg/ex1/03_abr_a2/common/vfx/eff/b0650_disp_y.avfx",
                    "bg/ex1/02_dra_d2/common/vfx/eff/b2688yuka1_b1.avfx",
                    "vfx/action/ab_2ast024/eff/abi_as024c0h.avfx",
                    "bg/ex4/02_mid_m5/common/vfx/eff/b2900bari1_o.avfx",
                }
            )
            {
                if (!session.Packs.TryGetFile(path, out var file))
                    continue;
                var fx = new Effect(session.Packs, file.GetData(), token);
                view.Model = fx.Stage;
                view.Fx = fx;
                foreach (float seconds in new[] { .1f, .3f, .6f, 1f, 2f })
                {
                    fx.Build(seconds, System.Numerics.Matrix4x4.Identity);
                    if (
                        !fx.Draws.Any(d =>
                            d.Third != null || d.Fourth != null || d.Palette != null || d.Reflection != null
                        )
                    )
                        continue;
                    view.FxTime = seconds;
                    var image = await view.Capture().WaitAsync(TimeSpan.FromSeconds(15));
                    Log(
                        $"{path} preview={fx.PreviewUnscheduled} {view.Backend} {seconds} programs={fx.Draws.Count(d => d.ColorProgram != null)} native={view.ApricotDraws} third={fx.Draws.Count(d => d.Third != null)} fourth={fx.Draws.Count(d => d.Fourth != null)} palette={fx.Draws.Count(d => d.Palette != null)} cube={fx.Draws.Count(d => d.ReflectionFaces != null)} {view.DirectError}"
                    );
                    Require(view.ParticleVertices > 0, "Empty particle stream");
                    Require(
                        openGl ? view.Backend == "OpenGL" : view.ApricotDraws > 0,
                        "Unexpected particle shader fallback"
                    );
                    Pictures.SavePng(
                        image,
                        Path.Combine(scratch, Path.GetFileNameWithoutExtension(path) + ".png")
                    );
                    tested++;
                    break;
                }
            }
            Require(tested >= 2, "Too few particle layer fixtures");
            const string projectilePath = "vfx/action/ab_2kt023/eff/ab_2kt023c3x.avfx";
            if (session.Packs.TryGetFile(projectilePath, out var projectileFile))
            {
                var projectile = new Effect(session.Packs, projectileFile.GetData(), token);
                var placement = new EffectPlacement(
                    System.Numerics.Vector3.One,
                    default,
                    default,
                    System.Numerics.Vector4.One,
                    new(1, 0, 0),
                    new(2, 0, 0)
                );
                var clip = new StudioClip(projectilePath, Frame: 10, Placement: placement)
                {
                    Stage = "Action",
                };
                var flight = new EffectTimeline([(projectile, clip)], 0, 30);
                Require(flight.Impacts.SequenceEqual(new[] { 40 }), "Projectile arrival");
                var authored = new EffectTimeline(
                    [(projectile, clip), (projectile, clip with { Stage = "Hit", Frame = 32 })],
                    0,
                    30
                );
                Require(authored.Impacts.SequenceEqual(new[] { 32 }), "Unexpected double impact");
                Log("Projectile launch 10, arrival 40, authored override 32");
            }
        }
        finally
        {
            window.Close();
        }
    }

    async Task CheckEffects(Session session, byte[] bytes)
    {
        var fx = new Effect(session.Packs, bytes, token);
        float[] SampleFx(float seconds)
        {
            fx.Build(seconds, System.Numerics.Matrix4x4.Identity);
            return fx.Stream[..fx.Used].ToArray();
        }
        var frame = SampleFx(.125f);
        Require(
            frame.Length > 0 && !frame.SequenceEqual(SampleFx(.015f)) && frame.SequenceEqual(SampleFx(.125f)),
            "AVFX frame/seek"
        );
        var meshFx = new Effect(
            session.Packs,
            session.Packs.GetFile("vfx/ws/wsw_fastblade/eff/wsw_fast1t0m.avfx").GetData(),
            token
        );
        var viewport = new GpuView
        {
            Model = meshFx.Stage,
            Fx = meshFx,
            FxTime = .15f,
            Pose = Camera.Default,
        };
        var fxWindow = new Window
        {
            Content = viewport,
            Width = 560,
            Height = 460,
            ShowActivated = false,
            ShowInTaskbar = false,
            Position = new PixelPoint(-30000, -30000),
        };
        fxWindow.Show();
        try
        {
            var front = await viewport.Capture().WaitAsync(TimeSpan.FromSeconds(10));
            Pictures.SavePng(front, Path.Combine(scratch, "fx3d.png"));
            viewport.Pose = Camera.Default with { Yaw = 1.5f };
            var side = await viewport.Capture().WaitAsync(TimeSpan.FromSeconds(10));
            Pictures.SavePng(side, Path.Combine(scratch, "fxside.png"));
            Log(
                $"AVFX {meshFx.Summary} vertices {viewport.ParticleVertices} modes {string.Join(",", meshFx.Draws.Select(d => d.Mode))}"
            );
            Require(
                meshFx.HasModels && viewport.ParticleVertices > 0 && !front.Bgra.SequenceEqual(side.Bgra),
                "AVFX orbit"
            );
            foreach (
                var name in new[]
                {
                    "vfx/monster/gimmick6/eff/xbm_act_g05_t1x.avfx",
                    "vfx/cut/kinact/kinact06150/eff/kinact06150_08a.avfx",
                }
            )
            {
                if (!session.Packs.TryGetFile(name, out var file))
                    continue;
                var filter = new Effect(session.Packs, file.GetData(), token);
                viewport.Model = filter.Stage;
                viewport.Fx = filter;
                viewport.FxTime = 0;
                var start = await viewport.Capture().WaitAsync(TimeSpan.FromSeconds(10));
                viewport.FxTime = 3f / 60;
                var changed = await viewport.Capture().WaitAsync(TimeSpan.FromSeconds(10));
                Pictures.SavePng(
                    changed,
                    Path.Combine(scratch, Path.GetFileNameWithoutExtension(name) + ".png")
                );
                Log(
                    $"GPU {viewport.Backend} copies {viewport.NativeCopies} {viewport.DirectError} {name} {filter.Summary} changed={!start.Bgra.SequenceEqual(changed.Bgra)}"
                );
                Require(
                    !start.Bgra.SequenceEqual(changed.Bgra)
                        && (filter.HasFilters || viewport.ParticleVertices > 0),
                    "AVFX screen effects"
                );
            }
        }
        finally
        {
            fxWindow.Close();
        }
        Log("AVFX " + fx.Summary);
    }
}
