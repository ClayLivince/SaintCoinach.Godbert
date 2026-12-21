using Godbert.Controls;
using Godbert.Studio.Rendering;
using Godbert.Workspace;

namespace Godbert.Diagnostics;

sealed partial class Checks
{
    async Task CheckClientModels()
    {
        using var game = new Session(
            root,
            Environment.GetCommandLineArgs().Last(),
            Language.ChineseSimplified
        );
        var gpu = new GpuView();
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
            foreach (string type in new[] { "monster", "demihuman" })
            {
                int drawn = 0,
                    paired = 0;
                for (int i = 1; i <= 300 && drawn < 2; i++)
                {
                    string path =
                        type == "monster"
                            ? $"chara/monster/m{i:D4}/obj/body/b0001/model/m{i:D4}b0001.mdl"
                            : $"chara/demihuman/d{i:D4}/obj/equipment/e0001/model/d{i:D4}e0001_top.mdl";
                    if (
                        !game.Packs.TryGetFile(path, out var file)
                        || file is not SaintCoinach.Graphics.ModelFile mdl
                    )
                        continue;
                    var scene = Scene.FromModel(mdl, token);
                    var parts = scene
                        .Parts.Select(p => p.Surface)
                        .OfType<StudioMaterial>()
                        .Distinct()
                        .ToArray();
                    if (i < 10)
                        Log(
                            path + " " + string.Join(" ", parts.Select(p => p.Shader + ":" + p.Native?.Kind))
                        );
                    if (!parts.Any(p => p.Native?.Character != null))
                        continue;
                    gpu.Model = scene;
                    gpu.Batches = GpuBatch.Prepare(scene, token);
                    gpu.Pose = scene.Home;
                    var shot = await gpu.Capture().WaitAsync(TimeSpan.FromSeconds(30));
                    Pictures.SavePng(shot, Path.Combine(scratch, type + drawn + ".png"));
                    Log(
                        $"{path} {gpu.Backend} materials {gpu.MaterialDraws} vertices {gpu.GeometryDraws} {gpu.DirectError}"
                    );
                    Require(gpu.MaterialDraws > 0, "No client material");
                    paired += gpu.GeometryDraws;
                    drawn++;
                }
                Require(drawn > 0 && paired > 0, "No compatible " + type);
            }
            Log("DONE");
        }
        finally
        {
            window.Close();
        }
    }
}
