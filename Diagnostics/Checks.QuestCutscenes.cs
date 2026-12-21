using Avalonia.VisualTree;
using Godbert.Studio.Animation;
using Godbert.Workspace;

namespace Godbert.Diagnostics;

sealed partial class Checks
{
    async Task CheckQuestCutscenes()
    {
        using var game = new Session(
            root,
            Environment.GetCommandLineArgs().Last(),
            Language.ChineseSimplified
        );
        var index = await game.QuestCutscenes(token);
        Log($"Quests {index.ByQuest.Count} paths {index.ByPath.Count} skipped {index.SkippedRows}");
        int shared = 0,
            replays = 0,
            links = 0;
        foreach (var group in index.ByQuest)
        foreach (var link in group)
        {
            Require(index.ByPath[link.Path.ToUpperInvariant()].Contains(link), "Reverse link missing");
            links++;
            if (link.Replayable)
                replays++;
        }
        foreach (var group in index.ByPath)
            if (group.DistinctBy(l => l.QuestId).Count() > 1)
                shared++;
        Log($"Links {links} replayable {replays} shared {shared}");
        Require(
            links > 0
                && !Xiv.QuestCutsceneIndex.IsCutsceneParameter("LCUT_ACTOR")
                && !Xiv.QuestCutsceneIndex.IsCutsceneParameter("CUT_EVENT_BGM"),
            "Quest parameter filter"
        );
        var track = index
            .ByPath.SelectMany(group => index.MusicFor(game.GameData, group.Key))
            .FirstOrDefault(choice => game.Packs.FileExists(choice.Path));
        if (track != null)
        {
            var music = await CutsceneAudio.Decode(game.Packs, new CutsceneSound(0, track.Path, 0), token);
            Log($"BGM {track.Path} duration {music.End} loop {music.LoopStart}..{music.LoopEnd}");
            Require(
                music.MusicPosition(music.End + 10).Cycle >= 1 && music.MusicPosition(0) == (0, 0d),
                "Music seek and repeat"
            );
        }
        int opened = 0;
        bool checkedNavigation = false;
        foreach (var path in index.ByPath.Select(item => item.Key))
        {
            if (!game.Packs.TryGetFile(path, out var file))
                continue;
            var seq = Studio.Animation.CutscenePanel.Read(file, token);
            var actors = SaintCoinach.Graphics.Cutscene.CutsceneCast.Characters(seq, game.GameData).ToArray();
            Log(
                $"{path} {index.ByPath[path].First().QuestName} actors {actors.Length} residents {actors.Count(a => a.ResidentId != null)}"
            );
            if (!checkedNavigation && actors.Any(actor => actor.ResidentId.HasValue))
            {
                await CheckRelatedRows(
                    game,
                    seq,
                    path,
                    index.ByPath[path].First().QuestId,
                    actors.First(actor => actor.ResidentId.HasValue).ResidentId!.Value
                );
                checkedNavigation = true;
            }
            if (++opened == 10)
                break;
        }
        Log($"Related buttons {checkedNavigation}");
        Require(opened == 10, "No playable linked CUTB");
        Log("DONE");
    }

    async Task CheckRelatedRows(
        Session game,
        CutsceneSequence sequence,
        string path,
        int questId,
        int resident
    )
    {
        (string Table, int Row)? selected = null;
        using var panel = new CutscenePanel(
            game,
            sequence,
            token,
            new CharacterPreset(),
            path,
            (table, id) => selected = (table, id)
        );
        var window = new Window
        {
            Content = panel,
            Width = 960,
            Height = 720,
            ShowActivated = false,
            ShowInTaskbar = false,
            Position = new PixelPoint(-30000, -30000),
        };
        window.Show();
        try
        {
            var related = panel
                .GetVisualDescendants()
                .OfType<Expander>()
                .First(control => control.Content is ScrollViewer);
            for (int step = 0; step < 200 && !related.IsVisible; step++)
                await Task.Delay(50);
            Require(related.IsVisible, "No related quest expander");
            related.IsExpanded = true;
            await Task.Delay(100);
            var controls = ((ScrollViewer)related.Content!).Content as StackPanel;
            var buttons = controls!.Children.OfType<Button>().ToArray();
            void Click(string label)
            {
                var button = buttons.First(control => control.Content?.ToString()?.Contains(label) == true);
                button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            }
            Click($"#{questId} ");
            Require(selected == (nameof(Xiv.Quest), questId), "Quest navigation");
            Click($"ENpcBase/{resident}");
            Require(selected == (nameof(Xiv.ENpcBase), resident), "Resident navigation");
        }
        finally
        {
            window.Close();
        }
    }
}
