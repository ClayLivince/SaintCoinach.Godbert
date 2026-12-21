using Godbert.Controls;
using Godbert.Studio.Rendering;
using Godbert.Workspace;

namespace Godbert.Diagnostics;

sealed partial class Checks
{
    async Task CheckDepth(string database)
    {
        CheckTransparentOrder();
        using var game = new Session(
            root,
            Environment.GetCommandLineArgs().Last(),
            Language.ChineseSimplified
        );
        var index = await game.MonsterAnimations();
        var clip = index[8544].First(x => x.Clip.Name == "cbnm_idact1");
        var pap = clip.File.GetData();
        var file = (SaintCoinach.Graphics.ModelFile)
            game.Packs.GetFile("chara/monster/m8544/obj/body/b0001/model/m8544b0001.mdl");
        var actor = Motion.Preview(
            game.Packs,
            pap,
            clip.Clip.Index,
            Motion.Defaults(pap).Skeleton,
            file.Path,
            token,
            false
        );
        var scene = actor.Scene;
        foreach (var mesh in scene.Parts)
        {
            var m = mesh.Surface!;
            var a = m.Color.Bgra.Where((_, i) => i % 4 == 3).ToArray();
            Log(
                $"{m.Path} {mesh.Positions.Length} {m.Shader} blend={m.Blend} cutoff={m.Cutoff} alpha {a.Min()}..{a.Max()} full {a.Count(x => x == 255)}/{a.Length}"
            );
        }
        Log("Duration " + actor.Duration);
        var view = new GpuView(database == "--depth-gl")
        {
            Model = scene,
            Batches = GpuBatch.Prepare(scene, token),
        };
        var window = new Window
        {
            Content = view,
            Width = 450,
            Height = 620,
            ShowActivated = false,
            ShowInTaskbar = false,
            Position = new PixelPoint(-30000, -30000),
        };
        window.Show();
        try
        {
            foreach (var (i, yaw) in new[] { 0f, .35f, 1.6f, 3.14f }.Index())
            {
                actor.Sample(actor.Duration * .45f);
                view.Pose = new Camera(yaw, 0, 1.03f, 0, 0, false);
                view.RefreshVertices();
                var camera = view.Pose;
                var shot = await view.Capture().WaitAsync(TimeSpan.FromSeconds(10));
                Pictures.SavePng(shot, Path.Combine(scratch, $"{database}{i}.png"));
                // Reverse triangle submission within every material, retaining winding.
                var original = view.Batches;
                view.Batches = original
                    .Select(b =>
                        b with
                        {
                            Vertices = b.Vertices.ToArray(),
                            ShaderAttributes = b.ShaderAttributes?.ToArray(),
                        }
                    )
                    .ToArray();
                foreach (var batch in view.Batches)
                {
                    var v = batch.Vertices;
                    int width = batch.Stride * 3;
                    for (int a = 0, b = v.Length - width; a < b; a += width, b -= width)
                    {
                        for (int j = 0; j < width; j++)
                            (v[a + j], v[b + j]) = (v[b + j], v[a + j]);
                        if (batch.ShaderAttributes is { } attributes)
                        {
                            int left = a / batch.Stride * TangentFrame.AttributeStride;
                            int right = b / batch.Stride * TangentFrame.AttributeStride;
                            for (int j = 0; j < 3 * TangentFrame.AttributeStride; j++)
                                (attributes[left + j], attributes[right + j]) = (
                                    attributes[right + j],
                                    attributes[left + j]
                                );
                        }
                    }
                }
                view.RequestNextFrameRendering();
                var reversed = await view.Capture().WaitAsync(TimeSpan.FromSeconds(10));
                view.Batches = original;
                Require(view.Pose == camera, "Camera moved during comparison");
                CompareFrame(shot, reversed, $"{database}{i}");
            }
            Log(view.Backend + " " + view.DirectError);
        }
        finally
        {
            window.Close();
        }
        Log("DONE");
    }
}
