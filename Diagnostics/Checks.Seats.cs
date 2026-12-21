using Avalonia.VisualTree;
using Godbert.Controls;
using Godbert.Studio.Animation;
using Godbert.Studio.Rendering;
using Godbert.Workspace;

namespace Godbert.Diagnostics;

sealed partial class Checks
{
    async Task CheckSeats()
    {
        using var game = new Session(
            root,
            Environment.GetCommandLineArgs().Last(),
            Language.ChineseSimplified
        );
        var maker = new CharacterBuilder(game.GameData);
        var rider = maker.Resolve(new CharacterPreset(), token);
        var alt = maker.Resolve(maker.Import(new NpcChoice(1059772, "")), token);
        var index = await game.MonsterAnimations();
        foreach (var row in game.Tables.Mount.Where(x => x.ExtraSeats > 0 && x.ModelChara?.Resource != null))
        {
            var m = row.ModelChara!;
            var path = m.Resource!.ModelPath;
            Log(
                $"{m.Model} "
                    + string.Join(
                        " ",
                        index[m.Model].Where(x => x.Clip.Name.Contains("id0")).Select(x => x.Clip.Name)
                    )
            );
            var bank =
                index[m.Model].FirstOrDefault(x => x.Clip.Name == "cbnm_mt_id0")
                ?? index[m.Model].FirstOrDefault(x => x.Clip.Name == "cbnm_id0");
            if (bank == null)
            {
                Log($"No idle {m.Model}");
                continue;
            }
            var data = bank.File.GetData();
            var actor = new Motion(
                game.Packs,
                data,
                bank.Clip.Index,
                Motion.Defaults(data).Skeleton,
                path,
                token
            );
            actor.ConfigureSeats(game.Packs, game.Tables, path, m.RowId);
            Log($"m{m.Model} {m.RowId} {actor.SeatCount} seats");
            for (int i = 0; i < actor.SeatCount; i++)
            {
                actor.AttachRider(
                    game.Packs,
                    i % 2 == 0 ? rider : alt,
                    bank.Clip.Name,
                    token,
                    game.Tables,
                    path,
                    i
                );
            }
            Require(actor.RiderCount == row.ExtraSeats + 1, "Unfilled seats");
            if (m.Model == 341)
            {
                settings.Characters["Driver"] = new CharacterPreset();
                settings.Characters["Friend"] = maker.Import(new NpcChoice(1059772, ""));
                settings.SelectedRider = "Driver";
                using var panel = new PlaybackPanel(
                    game.Packs,
                    data,
                    () => path,
                    bank.Clip.Name,
                    true,
                    clipIndex: bank.Clip.Index,
                    game: game,
                    settings: settings,
                    monsterRow: m.RowId
                );
                var win = new Window
                {
                    Content = panel,
                    Width = 1200,
                    Height = 760,
                    ShowActivated = false,
                    ShowInTaskbar = false,
                    Position = new PixelPoint(-30000, -30000),
                };
                win.Show();
                try
                {
                    var boxes = panel.GetVisualDescendants().OfType<ComboBox>().ToArray();
                    var selector = boxes.Single(b => b.Items.OfType<string>().Contains("Driver"));
                    var picker = boxes.Single(b => b.Items.OfType<Named<CharacterPreset?>>().Any());
                    for (int i = 0; i < 300 && !selector.IsVisible; i++)
                        await Task.Delay(50);
                    Require(selector.IsVisible && picker.SelectedIndex == 1, "Driver lost");
                    var gpu = panel.GetVisualDescendants().OfType<GpuView>().Single();
                    int solo = gpu.Model!.Vertices;
                    selector.SelectedIndex = 1;
                    Require(picker.SelectedIndex == 0, "Seat not empty");
                    picker.SelectedIndex = 2;
                    for (int i = 0; i < 300 && !picker.IsEnabled; i++)
                        await Task.Delay(50);
                    Require(
                        gpu.Model!.Vertices > solo
                            && selector.SelectedIndex == 1
                            && picker.SelectedIndex == 2,
                        "Seat lost"
                    );
                    selector.SelectedIndex = 0;
                    Require(
                        picker.SelectedIndex == 1 && Settings.Load().Passengers[1] == "Friend",
                        "Driver or passenger selection lost"
                    );
                    Log("Passenger picker OK");
                }
                finally
                {
                    win.Close();
                }
            }
            actor.Sample(.35f);
            if (m.Model is 685 or 688 or 931)
                Log(
                    "Seat heights "
                        + string.Join(
                            " ",
                            actor
                                .Scene.Parts.Where(x => x.Surface?.Shader == "iris.shpk")
                                .Select(x => x.Positions.First())
                        )
                );
            var view = new GpuView
            {
                Model = actor.Scene,
                Batches = GpuBatch.Prepare(actor.Scene, token),
                Pose = new Camera(.6f, .55f, 1.25f, 0, 0, false),
            };
            var host = new Window
            {
                Content = view,
                Width = 600,
                Height = 520,
                ShowActivated = false,
                ShowInTaskbar = false,
                Position = new PixelPoint(-30000, -30000),
            };
            host.Show();
            try
            {
                Pictures.SavePng(
                    await view.Capture().WaitAsync(TimeSpan.FromSeconds(10)),
                    Path.Combine(scratch, $"seats{m.Model}.png")
                );
            }
            finally
            {
                host.Close();
            }
        }
        Log("DONE");
    }
}
