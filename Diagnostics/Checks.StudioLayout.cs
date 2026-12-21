using Godbert.Data;
using Godbert.Studio;
using Godbert.Versions;
using Godbert.Workspace;

namespace Godbert.Diagnostics;

sealed partial class Checks
{
    void CheckStudioLayout()
    {
        using var game = new Session(
            root,
            Environment.GetCommandLineArgs().Last(),
            Language.ChineseSimplified
        );
        var library = new StudioLibrary(game, settings);
        foreach (
            var n in new[]
            {
                "Action",
                "TerritoryType",
                "PlaceName",
                "ActionTimeline",
                "ActionCastTimeline",
                "VFX",
                "Omen",
            }
        )
        {
            var preview = new Sheet(game, n, token);
            Log(
                $"{n} {preview.Status} "
                    + string.Join(
                        " ",
                        preview.Fields.Where(f => !f.Name.StartsWith("#")).Take(16).Select(f => f.Name)
                    )
            );
        }
        foreach (int type in new[] { 5, 4 })
        {
            try
            {
                var items = (
                    type == 4 ? Subject.Browse(game, type, token) : library.Browse(type, token)
                ).ToArray();
                Log($"{type} {items.Length} {string.Join(" / ", items.Take(3).Select(x => x.Name))}");
                Require(items.Length > 0, "No entries");
                if (type == 5)
                {
                    var clips = items
                        .Take(200)
                        .SelectMany(x => library.Resolve(x, null, token))
                        .Take(3)
                        .ToArray();
                    Require(clips.Length > 0, "Action resources");
                    Log(string.Join(" ", clips.Select(c => c.Path)));
                }
                else
                {
                    bool Has(Subject x, string path) =>
                        x.Model is TerrainSource t
                        && game.Packs.FileExists("bg/" + t.Bg.Split("/level/")[0] + "/" + path);
                    Log(
                        "ex6: "
                            + string.Join(
                                " ",
                                items
                                    .Select(x => ((TerrainSource)x.Model).Bg)
                                    .Where(x => x.Contains("ex6"))
                                    .Take(10)
                            )
                    );
                    Require(
                        items.Select(VersionKey.StudioId).Distinct().Count() == items.Length,
                        "Duplicate territory ID"
                    );
                    var present = items
                        .Where(x =>
                            Has(x, "level/bg.lgb")
                            || Has(x, "level/planmap.lgb")
                            || Has(x, "bgplate/terrain.tera")
                        )
                        .ToArray();
                    Log($"{present.Length} with files");
                    Require(present.Length > 0, "Missing levels");
                    foreach (var area in present.Take(4))
                    {
                        var scene = area.Load(game, null, false, null, token);
                        Log($"{area.Name} {scene.Triangles} triangles");
                    }
                }
            }
            catch (Exception ex)
            {
                Log(ex.ToString());
                throw;
            }
        }
        Log("DONE");
    }
}
