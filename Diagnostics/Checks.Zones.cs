using Godbert.Controls;
using Godbert.Studio.Rendering;
using Godbert.Workspace;

namespace Godbert.Diagnostics;

sealed partial class Checks
{
    async Task CheckZones()
    {
        using var game = new Session(
            root,
            Environment.GetCommandLineArgs().Last(),
            Language.ChineseSimplified
        );
        var levels = game.Levels(token)
            .Where(x => x.Contains("/q7f2/") || x.Contains("/v7f1/") || x.Contains("/v7f3/"))
            .ToArray();
        Require(levels.Length >= 3, "Missing benchmark levels");
        foreach (var level in levels)
        {
            var area = new SaintCoinach.Graphics.Territory(game.Packs, level, level, game.Tables);
            Log(level + " " + area.Terrain?.Parts.Length);
            var scene = Scene.FromTerritory(area, token);
            Log(scene.Summary + " missing " + string.Join(", ", scene.Missing.Take(10)));
            if (level.Contains("/q7f2/"))
            {
                var foliage = scene
                    .Parts.Select(p => p.Surface)
                    .Distinct()
                    .Where(m =>
                        m?.Path.EndsWith("q7f2_y1_lef01a.mtrl") == true
                        || m?.Path.EndsWith("q7f2_y1_ygg01b.mtrl") == true
                    )
                    .ToArray();
                Require(foliage.Length >= 2, "Missing tree materials");
                foreach (var leaf in foliage)
                {
                    var bytes = leaf!.Color.Bgra;
                    int clear = Enumerable
                        .Range(0, bytes.Length / 4)
                        .Count(i => bytes[i * 4 + 3] < leaf.Cutoff * 255);
                    Require(clear > 0 && clear < bytes.Length / 4, "Tree coverage");
                    Log($"{leaf.Path} clear {clear}/{bytes.Length / 4}");
                }
            }
            Require(!scene.Limited && scene.Textured == scene.Parts.Count, "Incomplete level");
            Require(
                !scene.Parts.Any(x =>
                    x.Surface?.Path.EndsWith("v7f3_a2_vol01b.mtrl") == true && x.Surface.Terrain != null
                ),
                "Dummy lava layer"
            );
            if (level.Contains("/v7f1/"))
            {
                Require(
                    scene.ModelPaths.Any(x => x.EndsWith("v7f1_t1_cry1a.mdl"))
                        && scene.ModelPaths.Any(x => x.EndsWith("v7f1_p3_nat02.mdl")),
                    "Missing shared tree or roots"
                );
                Log(string.Join(" ", area.LgbFiles.Select(l => l.File.Path)));
            }
            var gpu = new GpuView
            {
                Batches = GpuBatch.Prepare(scene, token),
                Model = scene,
                Pose = scene.Home with { Yaw = 0, Pitch = 1.4f, Zoom = .83f },
            };
            var w = new Window
            {
                Content = gpu,
                Width = 940,
                Height = 900,
                ShowActivated = false,
                ShowInTaskbar = false,
                Position = new PixelPoint(-30000, -30000),
            };
            w.Show();
            try
            {
                Pictures.SavePng(
                    await gpu.Capture().WaitAsync(TimeSpan.FromSeconds(60)),
                    Path.Combine(scratch, level.Split('/')[3] + "-fixed.png")
                );
                Log(gpu.Backend + " " + gpu.DirectError);
                if (level.Contains("/q7f2/"))
                {
                    foreach (var path in scene.ModelPaths.Where(p => p.Contains("ygg") || p.Contains("lef")))
                    {
                        var tree = Scene.FromModel(
                            (SaintCoinach.Graphics.ModelFile)game.Packs.GetFile(path),
                            token
                        );
                        if (!tree.Parts.Any(p => p.Surface?.Path.EndsWith("q7f2_y1_lef01a.mtrl") == true))
                            continue;
                        gpu.Model = tree;
                        gpu.Batches = GpuBatch.Prepare(tree, token);
                        gpu.Pose = tree.Home with { Yaw = .45f, Pitch = .24f, Zoom = 1.2f };
                        gpu.RequestNextFrameRendering();
                        Pictures.SavePng(
                            await gpu.Capture().WaitAsync(TimeSpan.FromSeconds(60)),
                            Path.Combine(scratch, "q7f2-tree.png")
                        );
                        break;
                    }
                }
                if (level.Contains("/v7f1/"))
                {
                    var tree = scene.SelectLayer("bg / v7f1_div12", token);
                    Require(tree.Parts.Count > 0 && tree.Parts.Count < scene.Parts.Count, "Layer isolation");
                    gpu.Model = tree;
                    gpu.Batches = GpuBatch.Prepare(tree, token);
                    gpu.Pose = tree.Home with { Yaw = .45f, Pitch = .24f, Zoom = 1.05f };
                    gpu.RequestNextFrameRendering();
                    Pictures.SavePng(
                        await gpu.Capture().WaitAsync(TimeSpan.FromSeconds(60)),
                        Path.Combine(scratch, "v7f1-tree.png")
                    );
                }
            }
            finally
            {
                w.Close();
            }
        }
        Log("DONE");
    }
}
