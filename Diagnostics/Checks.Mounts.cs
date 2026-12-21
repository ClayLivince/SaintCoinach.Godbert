using Godbert.Studio;
using Godbert.Workspace;

namespace Godbert.Diagnostics;

sealed partial class Checks
{
    async Task CheckMounts()
    {
        using var game = new Session(
            root,
            Environment.GetCommandLineArgs().Last(),
            Language.ChineseSimplified
        );
        var models = Subject.Browse(game, 2, token).ToArray();
        var seats = models.Where(x => StudioPage.MatchesMount(game, x, 1, token)).ToArray();
        var ready = models.Where(x => StudioPage.MatchesMount(game, x, 2, token)).ToArray();
        var missing = models.Where(x => StudioPage.MatchesMount(game, x, 3, token)).ToArray();
        var multi = models.Where(x => StudioPage.MatchesMount(game, x, 4, token)).ToArray();
        Log($"Multi-seat {multi.Length}");
        Log(
            $"{models.Length} models, {seats.Length} seats, {ready.Length} with pose, {missing.Length} missing"
        );
        Require(seats.Length > 0 && seats.Length == ready.Length + missing.Length, "Mount filters");
        if (!game.Partial)
        {
            Require(
                ready.Any(x => x.Id == 311) && ready.Any(x => ((Xiv.ModelChara)x.Model).Model == 341),
                "Shared or numbered pose missing"
            );
            var maker = new CharacterBuilder(game.GameData);
            var rider = maker.Resolve(maker.Import(new NpcChoice(1059772, "")), token);
            var idle = (await game.MonsterAnimations())[341].First(x => x.Clip.Name == "cbnm_id0");
            var data = idle.File.GetData();
            var path = ((Xiv.ModelChara)ready.First(x => ((Xiv.ModelChara)x.Model).Model == 341).Model)
                .Resource!
                .ModelPath;
            var actor = new Motion(
                game.Packs,
                data,
                idle.Clip.Index,
                Motion.Defaults(data).Skeleton,
                path,
                token
            );
            actor.AttachRider(game.Packs, rider, idle.Clip.Name, token, game.Tables, path);
            Log("Numbered mount " + actor.RiderClip);
        }
        Log("DONE");
    }
}
