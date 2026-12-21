using Godbert.Data;
using Godbert.Studio;
using Godbert.Workspace;

namespace Godbert.Diagnostics;

sealed partial class Checks
{
    async Task CheckMonster()
    {
        using var game = new Session(
            root,
            Environment.GetCommandLineArgs().Last(),
            Language.ChineseSimplified
        );
        var action = game.GameData.GetSheet<Xiv.Action>();
        if (!game.GameData.CheckSheet<Xiv.Action>().Compatible)
        {
            Require(action.IsInferred, "Inferred binding status");
            using var strict = ARealmReversed.OpenLocal(
                Environment.GetCommandLineArgs().Last(),
                Language.None,
                new GameClient(root) { AllowPartialSheets = true, AllowInferredColumns = false }
            );
            Require(
                !strict.GameData.In(game.Language).CanReadSheet<Xiv.Action>(),
                "Strict lookup permitted inference"
            );
            var grid = new Sheet(game, "Action", token);
            var field = grid.Fields.Single(f => f.Name == "~AnimationEnd");
            var value = grid.Read(new RowKey(1, null), field, false);
            Require(
                !value.Text.Contains("⚠") && value.Target == "ActionTimeline",
                "Inferred reference " + value.Text
            );
            Log($"Action #1 -> {value.Text}");
        }
        else
            Require(!action.IsInferred, "Exact binding replaced");
        Log(
            $"Action {action.Keys.Count()} rows · {game.Tables.Action.First().RowId} · {game.Tables.TerritoryType.First().Bg}"
        );
        var subjects = Subject.Browse(game, 2, token).ToArray();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var index = await game.MonsterAnimations();
        var cached = PapFile.MonsterAnimations(
            game.Packs.GetPack(new SC.PackIdentifier(4, 0, 0)),
            token,
            Path.Combine(Settings.Folder, "Animations"),
            _ => throw new Exception("Missed cache")
        );
        Require(
            cached.Count == index.Count && cached.Sum(x => x.Count()) == index.Sum(x => x.Count()),
            "Cached index"
        );
        Log($"{index.Count} models, {index.Sum(g => g.Count())} clips in {clock.Elapsed}");
        foreach (var subject in subjects)
        {
            var monster = (Xiv.ModelChara)subject.Model;
            if (!index.Contains(monster.Model) || !game.Packs.FileExists(monster.Resource!.ModelPath))
                continue;
            Log($"{subject.Name} {index[monster.Model].Count()} clips");
            foreach (var clip in index[monster.Model].Take(4))
            {
                var bytes = clip.File.GetData();
                var sk = Motion.Defaults(bytes).Skeleton;
                if (!game.Packs.FileExists(sk))
                    continue;
                var motion = Motion.Preview(
                    game.Packs,
                    bytes,
                    clip.Clip.Index,
                    sk,
                    monster.Resource.ModelPath,
                    token,
                    false
                );
                Log($"{clip} {motion.Summary} {motion.Duration}s");
                Log("DONE");
                return;
            }
        }
        throw new Exception("No monster animation decoded");
    }
}
