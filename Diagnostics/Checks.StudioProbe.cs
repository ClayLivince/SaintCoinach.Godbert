using Godbert.Desktop;
using Godbert.Studio;

namespace Godbert.Diagnostics;

sealed partial class Checks
{
    async Task CheckStudioProbe()
    {
        var w = new Shell(null, settings, true)
        {
            Width = 1450,
            Height = 900,
            ShowActivated = false,
            ShowInTaskbar = false,
            Position = new PixelPoint(-30000, -30000),
        };
        w.Show();
        try
        {
            await w.Connect(
                PageId.Studio,
                root,
                Language.ChineseSimplified,
                Environment.GetCommandLineArgs().Last()
            );
            var s = w.Data;
            var t = s.Tables;
            var r = new ActionTimelineResolver(s.GameData);
            var subjects = Subject.Browse(s, 2, token).ToArray();
            var pet = subjects.First(x => !string.IsNullOrWhiteSpace(x.PetName));
            Require(
                pet.Matches(pet.PetName!)
                    && StudioPage.MatchesMount(s, pet, 5, token)
                    && !StudioPage.MatchesMount(s, pet, 6, token),
                "pet filter"
            );
            Log($"Named pets {subjects.Count(x => !string.IsNullOrWhiteSpace(x.PetName))}");
            var index = await s.MonsterAnimations();
            var actions = await s.MonsterActions();
            foreach (var (id, model) in new[] { (2437, 54), (41743, 172), (2436, 46), (2434, 2) })
            {
                var options = r.ResolveAction(id, null, token);
                var c = options.First(x => x.IsMotion);
                var bytes = s.Packs.GetFile(c.Path).GetData();
                var header = PapFile.ReadHeader(bytes);
                var clips = header.ModelType == 2 ? await s.MonsterAnimations(true) : index;
                var found = clips[(ushort)model]
                    .First(x =>
                        x.Clip.Name == c.Clip
                        && actions[((ushort)model, x.Clip.Name.ToLowerInvariant())]
                            .Any(a => a.Id == id && a.MatchesFile(x))
                    );
                Require(header.ModelId == model, "wrong model");
                Log($"Action {id} {c.Path} {found.Clip.Name}");
            }
            foreach (var id in new[] { 1, 2, 41473, 41743 })
            {
                var options = r.ResolveAction(id, null, token);
                int mirrored = 0;
                foreach (var c in options.Where(c => c.IsEffect).DistinctBy(c => c.Path))
                {
                    var fx = new Effect(s.Packs, s.Packs.GetFile(c.Path).GetData(), token);
                    for (float time = 0; time < fx.Duration; time += .1f)
                    {
                        fx.Build(time, System.Numerics.Matrix4x4.Identity, c.Placement, null);
                        if (
                            id == 1
                            && fx.Draws.Any(d =>
                                d.Texture.Width == 128
                                && d.Texture.Bgra[3] == 255
                                && d.Count >= 48
                                && d.Count % 48 == 0
                            )
                        )
                            mirrored++;
                    }
                    Log($"{id} {c.Path} {fx.Summary}");
                }
                if (id == 1)
                    Require(mirrored > 0, "RGB quadrant mask");
            }
        }
        finally
        {
            w.Close();
        }
        Log("DONE");
    }
}
