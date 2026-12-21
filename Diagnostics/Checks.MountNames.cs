using Godbert.Studio;
using Godbert.Workspace;

namespace Godbert.Diagnostics;

sealed partial class Checks
{
    void CheckMountNames()
    {
        using var game = new Session(
            root,
            Environment.GetCommandLineArgs().Last(),
            Language.ChineseSimplified
        );
        var models = Subject.Browse(game, 2, token).ToArray();
        var named = models.Where(x => x.MountName != null).ToArray();
        Log($"{game.Language}: {named.Length} named / {models.Length} models");
        Require(models.Length > 0 && models.All(x => x.Matches(x.Id.ToString())), "Monster ID search");
        foreach (var e in named)
            Require(
                e.MountName!.Split(" / ").All(n => e.Matches(n.ToLowerInvariant())),
                "Mount alias search"
            );
        if (!game.Partial)
        {
            var car = named.Single(x => x.Id == 2135);
            Log(car.ToString());
            Require(
                car.Matches("g")
                    && car.Matches(car.MountName![..2])
                    && StudioPage.MatchesMount(game, car, 4, token),
                "Multi-seat search"
            );
            var a = named.Single(x => x.Id == 200);
            var b = named.Single(x => x.Id == 593);
            Require(!a.Matches(b.MountName!) && a.MountName != b.MountName, "Names leaked across bodies");
            Require(
                Subject.Probe(game, false, 54, token).Any(x => x.Matches(b.MountName!)),
                "Scanned MDL name missing"
            );
        }
        Log("DONE");
    }
}
