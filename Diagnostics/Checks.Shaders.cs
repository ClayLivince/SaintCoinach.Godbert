using Godbert.Workspace;

namespace Godbert.Diagnostics;

sealed partial class Checks
{
    void CheckShaders()
    {
        using var game = new Session(
            root,
            Environment.GetCommandLineArgs().Last(),
            Language.ChineseSimplified
        );
        var counts = new Dictionary<string, int>();
        var seen = new HashSet<string>();
        var absent = new HashSet<string>();
        int mapped = 0;
        void Inspect(
            SaintCoinach.Graphics.ModelDefinition model,
            SaintCoinach.Graphics.ImcVariant? variant = null
        )
        {
            if (!model.AvailableQualities.Any())
                return;
            foreach (var mesh in model.GetModel(model.AvailableQualities.Last()).Meshes)
            {
                try
                {
                    var material = mesh.Material.Get(variant ?? SaintCoinach.Graphics.ImcVariant.Default);
                    if (!seen.Add(material.File.Path))
                        continue;
                    var shader = material.Shader.ToLowerInvariant();
                    counts[shader] = counts.GetValueOrDefault(shader) + 1;
                    var surface = SaintCoinach.Graphics.Preview.StudioMaterial.Read(material, 64, token);
                    if (surface?.HasShaderPack == true)
                        mapped++;
                    if (counts[shader] == 1)
                    {
                        Log(
                            $"Surface {shader} pack={surface?.HasShaderPack} layer={surface?.Terrain != null} tiles={surface?.Tiles.Length}"
                        );
                        Log(
                            shader
                                + " "
                                + material.File.Path
                                + " "
                                + string.Join(
                                    " ",
                                    material.TextureParameters.Select(p => $"{p.ParameterId:X8}")
                                )
                                + " params "
                                + string.Join(
                                    " ",
                                    material.Constants.Select(p =>
                                        $"{p.Id:X}:{(p.Offset + 4 <= material.Data.Length ? BitConverter.ToSingle(material.Data, p.Offset) : 0):G3}"
                                    )
                                )
                        );
                    }
                }
                catch (Exception ex) when (ex is IOException or InvalidDataException or NotSupportedException)
                {
                    absent.Add(mesh.Material.Name);
                }
            }
        }
        var maker = new CharacterBuilder(game.GameData);
        var items = maker.Wardrobe(token);
        foreach (var slot in CharacterBuilder.Slots)
        foreach (var gear in items[slot].Take(500).Where(x => maker.Available(new(), slot, x)).Take(24))
        {
            var c = new CharacterPreset();
            CharacterBuilder.Equip(c, slot, gear);
            foreach (var part in maker.Resolve(c, token).Parts)
                if (game.Packs.GetFile(part.Path) is SaintCoinach.Graphics.ModelFile file)
                    Inspect(file.GetModelDefinition(), part.Material);
        }
        foreach (var id in new[] { 1, 37, 1006, 7102 })
            if (
                game.Packs.TryGetFile(
                    $"chara/monster/m{id:D4}/obj/body/b0001/model/m{id:D4}b0001.mdl",
                    out var f
                ) && f is SaintCoinach.Graphics.ModelFile file
            )
                Inspect(file.GetModelDefinition());
        if (game.Partial)
            foreach (var level in game.Levels(token).Where(x => x.StartsWith("ex6/")).Take(4))
            {
                var area = new SaintCoinach.Graphics.Territory(game.Packs, level, level, game.Tables);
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
                    .Take(300);
                foreach (var d in models)
                    Inspect(d);
            }
        foreach (
            var name in "bg bg_composite bgcolorchange bgcrestchange bgdecal bgnolighting bgprop bguvscroll character characterglass characterinc characterlegacy charactermultitile characterocclusion characterreflection characterscroll charactershadowoffset characterstockings charactertattoo charactertransparency crystal grass grassdynamicwave hair hairmask iris river skin verticalfog water".Split(
                ' '
            )
        )
            if (game.Packs.TryGetFile("shader/sm5/shpk/" + name + ".shpk", out _))
                counts.TryAdd(name + ".shpk", 0);
        foreach (var pair in counts)
        {
            var path = "shader/sm5/shpk/" + pair.Key;
            if (!game.Packs.TryGetFile(path, out var file))
            {
                Log("No pack " + pair);
                continue;
            }
            var reader = SaintCoinach.Graphics.ShPk.Dx11ShaderPack.Open(game.Packs, pair.Key);
            if (reader == null)
            {
                Log("Unsupported " + pair);
                continue;
            }
            Log(
                $"{pair.Key} {pair.Value} materials · {reader.PixelCount} PS · "
                    + string.Join(" ", reader.TextureNames.Where(n => n.StartsWith("g_Sampler")).Take(12))
            );
        }
        Log($"Read {seen.Count} · mapped {mapped} · unresolved {absent.Count}");
        Log("DONE");
    }
}
