using Godbert.Workspace;

namespace Godbert.Diagnostics;

sealed partial class Checks
{
    void CheckAetherUv()
    {
        using var game = new Session(
            root,
            Environment.GetCommandLineArgs().Last(),
            Language.ChineseSimplified
        );
        var file = game.Packs.GetFile("bgcommon/world/common/vfx_for_bg/eff/b0025_aet1_o.avfx");
        var effect = new Effect(game.Packs, file.GetData(), token);
        effect.Build(.1f, System.Numerics.Matrix4x4.Identity);
        Require(effect.Used > 0, "Empty aetheryte glow");
        var vertices = effect.Stream[..effect.Used].ToArray();
        foreach (int offset in new[] { 6, 7 })
        {
            var uv = Enumerable
                .Range(0, vertices.Length / 10)
                .Select(i => vertices[10 * i + offset])
                .ToArray();
            Log($"UV {uv.Min()} .. {uv.Max()}");
            Require(Math.Abs(uv.Min()) < .01 && Math.Abs(uv.Max() - 1) < .01, "Aetheryte UV origin");
        }
        Log("DONE");
    }
}
