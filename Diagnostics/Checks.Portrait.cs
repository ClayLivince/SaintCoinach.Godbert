using Godbert.Controls;
using Godbert.Studio.Rendering;
using Godbert.Workspace;

namespace Godbert.Diagnostics;

sealed partial class Checks
{
    async Task CheckPortrait(string database)
    {
        using var s = new Session(root, Environment.GetCommandLineArgs().Last(), Language.ChineseSimplified);
        var maker = new CharacterBuilder(s.GameData);
        var npc = maker.Import(new NpcChoice(1059560, ""));
        Log(string.Join(" ", npc.Parameters.Select(kv => kv.Key + "=" + kv.Value)));
        var head = maker.Resolve(npc, token);
        Log(head.Paths);
        Log("Face rig " + head.FaceSkeleton);
        Require(head.FaceSkeleton?.Contains("c0501f0005") == true, "EST face skeleton");
        foreach (var part in head.Parts.Where(p => p.Slot == null))
        {
            var file = (SaintCoinach.Graphics.ModelFile)s.Packs.GetFile(part.Path);
            var d = file.GetModelDefinition();
            Log(string.Join(" ", d.BoneNames.Where(b => b.StartsWith("j_f_"))));
            foreach (var m in d.GetModel(d.AvailableQualities.First()).Meshes)
                Log(
                    m.Material.Name
                        + " "
                        + string.Join(
                            ";",
                            m.Parts.Select(x =>
                                string.Join(",", x.Attributes.Select(a => a.Name)) + "=" + x.IndexCount
                            )
                        )
                );
        }
        async Task Portrait(CharacterPreset c, string key)
        {
            var model = maker.Resolve(c, token);
            var scene = (
                model with
                {
                    Parts = model.Parts.Where(p => p.Slot == null && !p.Path.Contains("/tail/")).ToArray(),
                }
            ).Preview(s.Packs, token);
            if (key == "catFace" && database == "--portrait")
            {
                string path = Path.Combine(scratch, "portrait.glb");
                scene.ExportGlb(
                    path,
                    (pixels, stream) =>
                    {
                        using var bitmap = pixels.Bitmap();
                        bitmap.Save(stream, new PngBitmapEncoderOptions());
                    },
                    token
                );
                CheckGlb(path, scene);
            }
            foreach (var eye in scene.Parts.Where(p => p.Surface?.Shader == "iris.shpk"))
            {
                Pictures.SavePng(eye.Surface!.Color, Path.Combine(scratch, key + "Eye.png"));
            }
            foreach (var surface in scene.Parts.Select(part => part.Surface).Distinct())
                Log($"{surface?.Shader} {surface?.Path} native {surface?.Native?.Kind}");
            Pictures.SavePng(
                scene.Render(new Camera(0, 0, 1.38f, 0, 0, false), 380, 380, token),
                Path.Combine(scratch, key + ".png")
            );
            var view = new GpuView(database == "--portrait-gl")
            {
                Model = scene,
                Batches = GpuBatch.Prepare(scene, token),
                Pose = new Camera(0, 0, 1.38f, 0, 0, false),
            };
            var window = new Window
            {
                Content = view,
                Width = 550,
                Height = 550,
                ShowActivated = false,
                ShowInTaskbar = false,
                Position = new PixelPoint(-30000, -30000),
            };
            window.Show();
            try
            {
                var capture = await view.Capture().WaitAsync(TimeSpan.FromSeconds(10));
                Log(
                    view.Backend
                        + " materials "
                        + view.MaterialDraws
                        + " paired "
                        + view.GeometryDraws
                        + " native hair passes "
                        + view.NativeHairPasses
                        + " "
                        + view.DirectError
                );
                Require(capture.Bgra.Distinct().Count() > 32, "Missing face render");
                Pictures.SavePng(
                    capture,
                    Path.Combine(scratch, key + (database == "--portrait-gl" ? "OpenGL.png" : "Gpu.png"))
                );
            }
            finally
            {
                window.Close();
            }
        }
        var cat = maker.Import(new NpcChoice(1059772, ""));
        Log("Cat " + cat.Face + " " + string.Join(" ", cat.Parameters.Select(kv => kv.Key + "=" + kv.Value)));
        await Portrait(cat, "catFace");
        await Portrait(npc, "fullFace");
        await Portrait(npc with { Hair = 0, Parameters = [] }, "baseFace");
        Log("DONE");
    }
}
