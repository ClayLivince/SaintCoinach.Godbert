using Godbert.Workspace;

namespace Godbert.Diagnostics;

sealed partial class Checks
{
    void CheckShpkLayout()
    {
        using var local = new Session(
            root,
            Environment.GetCommandLineArgs().Last(),
            Language.ChineseSimplified
        );
        foreach (
            var name in new[]
            {
                "bg",
                "bgprop",
                "grass",
                "water",
                "river",
                "cloud",
                "sky",
                "character",
                "characterlegacy",
                "skin",
                "hair",
                "iris",
                "crystal",
                "lightshaft",
                "verticalfog",
            }
        )
        {
            var pack = SaintCoinach.Graphics.ShPk.Dx11ShaderPack.Open(local.Packs, name + ".shpk");
            if (pack?.Selectors is not { } selectors)
            {
                Log(name + " missing");
                continue;
            }
            var passes = selectors.Nodes.SelectMany(n => n.Passes).Distinct().ToArray();
            Log(
                $"{name} VS {pack.VertexCount} PS {pack.PixelCount} "
                    + string.Join(" ", passes.GroupBy(p => p.Id).Select(g => $"{g.Key:X8}x{g.Count()}"))
            );
            foreach (var pass in passes.GroupBy(p => p.Id).SelectMany(g => g.Take(5)))
            foreach (bool vs in new[] { true, false })
            {
                int index = (int)(vs ? pass.Vertex : pass.Pixel);
                if (pack.GetStage(vs, index) is not { } stage)
                    continue;
                using var bytes = new SharpDX.D3DCompiler.ShaderBytecode(stage.Code);
                string Slots(PackageResource[] slots) =>
                    string.Join(" ", slots.Select(r => $"{r.Name}@{r.Slot}"));
                Log(
                    $"{name} {pass.Id:X8} {(vs ? "vs" : "ps")}{index} {Slots(stage.Buffers)} | {Slots(stage.Textures)}"
                );
                var declarations = bytes
                    .Disassemble()
                    .Split('\n')
                    .Select(l => l.Trim())
                    .Where(l => l.StartsWith("dcl_input") || l.StartsWith("dcl_output"));
                Log("  " + string.Join(" ", declarations.Select(l => l.Split(' ').Last())));
            }
        }
        foreach (int id in new[] { 132, 148, 397 })
        {
            var t = local.Tables.TerritoryType[id];
            var area = new SaintCoinach.Graphics.Territory(t);
            Log($"Zone {id} " + string.Join(" ", area.Environment?.Weather.Select(p => p.Id) ?? []));
            try
            {
                Log(
                    "WeatherRate "
                        + string.Join(
                            " ",
                            t.EffectiveWeatherRate!.Weathers.Select(r =>
                                $"{r.Weather?.RowId}={r.Weather?.Name}({r.Rate})"
                            )
                        )
                );
            }
            catch (Exception ex)
            {
                Log(ex.Message);
            }
        }
        Log("DONE");
    }
}
