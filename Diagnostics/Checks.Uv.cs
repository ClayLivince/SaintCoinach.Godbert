using Godbert.Controls;
using Godbert.Studio.Rendering;
using Godbert.Workspace;

namespace Godbert.Diagnostics;

sealed partial class Checks
{
    async Task CheckUv()
    {
        using var game = new Session(
            root,
            Environment.GetCommandLineArgs().Last(),
            Language.ChineseSimplified
        );
        var file = (SaintCoinach.Graphics.ModelFile)
            game.Packs.GetFile("chara/monster/m1006/obj/body/b0001/model/m1006b0001.mdl");
        var def = file.GetModelDefinition();
        var scene = Scene.FromModel(file, token);
        foreach (var m in def.GetModel(def.AvailableQualities.First()).Meshes)
        {
            var v = m.Vertices;
            Log(
                $"{m.Index} {m.Material.Name} {v.Length} {string.Join(" ", m.VertexFormat.Elements.Where(e => e.Attribute == SaintCoinach.Graphics.VertexAttribute.UV).Select(e => $"{e.DataType}:{e.UsageIndex}"))} XY {v.Min(x => x.UV?.X):F2} {v.Max(x => x.UV?.X):F2} {v.Min(x => x.UV?.Y):F2} {v.Max(x => x.UV?.Y):F2} ZW {v.Min(x => x.UV?.Z):F2} {v.Max(x => x.UV?.Z):F2} {v.Min(x => x.UV?.W):F2} {v.Max(x => x.UV?.W):F2}"
            );
        }
        var gpu = new GpuView { Pose = Camera.Default };
        var window = new Window
        {
            Content = gpu,
            Width = 580,
            Height = 620,
            ShowActivated = false,
            ShowInTaskbar = false,
            Position = new PixelPoint(-30000, -30000),
        };
        window.Show();
        try
        {
            async Task SaveScreenshot(Scene model, string name)
            {
                gpu.Batches = GpuBatch.Prepare(model, token);
                gpu.Model = model;
                gpu.Pose = model.Home with { Yaw = .45f, Pitch = -.14f, Zoom = 1.15f };
                Pictures.SavePng(
                    await gpu.Capture().WaitAsync(TimeSpan.FromSeconds(12)),
                    Path.Combine(scratch, name + ".png")
                );
                Log($"{name} {gpu.Backend} materials {gpu.MaterialDraws} {gpu.DirectError}");
            }
            Require(
                def.GetModel(def.AvailableQualities.First())
                    .Meshes.All(m =>
                        m.Vertices.All(v =>
                            v.UV is { X: >= 0 and <= 1, Y: >= 0 and <= 1 } && v.TexCoord1 != null
                        )
                    ),
                "m1006 base UV overwritten"
            );
            await SaveScreenshot(scene, "uv-fixed");
            var index = await game.MonsterAnimations();
            var idle = index[1006].First(x => x.Clip.Name == "cbnm_id0");
            var bytes = idle.File.GetData();
            var animation = Motion.Preview(
                game.Packs,
                bytes,
                idle.Clip.Index,
                Motion.Defaults(bytes).Skeleton,
                file.Path,
                token,
                false
            );
            animation.Sample(.2f);
            Require(
                animation.Scene.Parts.Zip(scene.Parts).All(x => x.First.UV.SequenceEqual(x.Second.UV)),
                "Animation UV mismatch"
            );
            await SaveScreenshot(animation.Scene, "uv-idle");
            var levels = game.Levels(token).Where(x => x.StartsWith("ex6/")).ToArray();
            foreach (var path in levels)
            {
                var area = new SaintCoinach.Graphics.Territory(game.Packs, path, path);
                var models = (area.Terrain?.Parts ?? [])
                    .Concat(
                        area.LgbFiles.SelectMany(l => l.Groups)
                            .SelectMany(k => k.Entries)
                            .OfType<SaintCoinach.Graphics.Lgb.LgbModelEntry>()
                            .Select(e => e.Model)
                    )
                    .Select(x => x.Model)
                    .OfType<SaintCoinach.Graphics.ModelDefinition>()
                    .DistinctBy(x => x.File.Path)
                    .Where(x => x.AvailableQualities.Any())
                    .Take(300)
                    .ToArray();
                var meshes = models.SelectMany(d => d.GetModel(d.AvailableQualities.Last()).Meshes).ToArray();
                Log(
                    $"{path} {models.Length} models {meshes.Length} meshes "
                        + string.Join(
                            ", ",
                            meshes
                                .GroupBy(m =>
                                    string.Join(
                                        "+",
                                        m.VertexFormat.Elements.Where(e =>
                                                e.Attribute == SaintCoinach.Graphics.VertexAttribute.UV
                                            )
                                            .Select(e => $"{e.DataType}/{e.UsageIndex}")
                                    )
                                )
                                .Select(gr => $"{gr.Key}={gr.Count()}")
                        )
                );
                var dual = meshes
                    .Where(m =>
                        m.VertexFormat.Elements.Any(e =>
                            e.Attribute == SaintCoinach.Graphics.VertexAttribute.UV && e.UsageIndex == 5
                        )
                    )
                    .ToArray();
                Require(
                    dual.All(m => m.Vertices.All(v => v.UV != null && v.PackedTexCoord5 != null)),
                    "Missing UV set"
                );
                var pick = dual.OrderByDescending(m => m.Vertices.Length).FirstOrDefault();
                if (pick != null)
                {
                    var sample = new Scene();
                    sample.Add(pick.Model.Definition, System.Numerics.Matrix4x4.Identity, token, true);
                    Log(pick.Model.Definition.File.Path + " " + sample.Summary);
                    await SaveScreenshot(sample, "uv-" + path.Split('/')[3]);
                }
            }
            Log("DONE");
        }
        finally
        {
            window.Close();
        }
    }
}
