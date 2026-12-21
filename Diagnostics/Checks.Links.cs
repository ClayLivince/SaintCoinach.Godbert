using Godbert.Workspace;

namespace Godbert.Diagnostics;

sealed partial class Checks
{
    async Task CheckLinks()
    {
        using var game = new Session(
            root,
            Environment.GetCommandLineArgs().Last(),
            Language.ChineseSimplified
        );
        var actions = await game.MonsterActions();
        Log($"{actions.Count} motion names " + string.Join(" ", actions.Take(8).Select(x => x.Key)));
        var index = await game.MonsterAnimations();
        var pairs = index
            .SelectMany(x => x)
            .Where(x => actions[(x.ModelId, x.Clip.Name)].Any(a => a.MatchesFile(x)))
            .ToArray();
        Log(
            $"matches {pairs.Length}, named {pairs.Count(x => actions[(x.ModelId, x.Clip.Name)].Any(a => a.MatchesFile(x) && a.Name.Length > 0))}, fx {pairs.Count(x => actions[(x.ModelId, x.Clip.Name)].Any(a => a.MatchesFile(x) && a.Effects.Length > 0))}"
        );
        foreach (
            var x in pairs
                .Where(x =>
                    actions[(x.ModelId, x.Clip.Name)].Any(a => a.MatchesFile(x) && a.Effects.Length > 0)
                )
                .Take(7)
        )
            Log(
                $"{x.ModelId} {x.Clip.Name} {actions[(x.ModelId, x.Clip.Name)].Count()} "
                    + actions[(x.ModelId, x.Clip.Name)].First(a => a.MatchesFile(x) && a.Effects.Length > 0)
            );
        Log("DONE");
    }
}
