using Godbert.Workspace;

namespace Godbert.Diagnostics;

sealed partial class Checks
{
    void CheckSkin()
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
        Log(scene.Summary + " " + string.Join(" ", scene.Missing));
        Require(
            scene.Parts.Count > 0
                && scene.Parts.All(x =>
                    x.Surface is { Blend: false } s
                    && s.Color.Bgra.Where((_, i) => i % 4 == 3).All(a => a == 255)
                ),
            "m1006 opaque"
        );
        Log("m1006 all surfaces opaque");
        foreach (
            var mesh in def.GetModel(def.AvailableQualities.First()).Meshes.DistinctBy(x => x.Material.Name)
        )
        {
            var m = mesh.Material.Get(SaintCoinach.Graphics.ImcVariant.Default);
            Log($"{m.File.Path} {m.Shader} {m.ShaderFlags:X} {m.DataSetData.Length}");
            foreach (var tex in m.TexturesFiles)
            {
                if (tex == null)
                {
                    Log("missing");
                    continue;
                }
                var pixels = TextureDecoder.Decode(tex, 512, token);
                Log(
                    tex.Path
                        + " BGRA "
                        + string.Join(
                            " ",
                            Enumerable
                                .Range(0, 4)
                                .Select(i =>
                                {
                                    var v = pixels.Bgra.Where((_, j) => j % 4 == i).ToArray();
                                    return $"{v.Min()}-{v.Max()} avg{v.Average(x => (int)x):0} 0={v.Count(x => x == 0) * 100 / v.Length}%";
                                })
                        )
                );
            }
        }
        Log("DONE");
    }
}
