using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using Godbert.Controls;
using Godbert.Studio.Animation;
using Godbert.Studio.Rendering;
using Godbert.Workspace;

namespace Godbert.Diagnostics;

sealed partial class Checks
{
    async Task CheckRide()
    {
        using var game = new Session(root, "", Language.ChineseSimplified);
        var index = await game.MonsterAnimations();
        var maker = new CharacterBuilder(game.GameData);
        var rider = maker.Resolve(maker.Import(new NpcChoice(1059772, "")), token);
        foreach (ushort id in new ushort[] { 17, 42, 100 })
        {
            foreach (var row in game.Tables.Mount.Where(m => m.ModelChara?.Model == id))
                Log(
                    $"Mount {row.RowId} {row.ModelChara!.RowId} body {row.ModelChara.Base} scale {row.MountCustomize?.Object1[8].Scale}"
                );
            var bank = index[id].FirstOrDefault(x => x.Clip.Name == "cbnm_id0");
            if (bank == null)
            {
                Log("No idle " + id);
                continue;
            }
            var data = bank.File.GetData();
            var rig = Motion.Defaults(data);
            if (id == 42)
                rig.Model = rig.Model.Replace("b0001", "b0003");
            Log(rig.Model);
            if (!game.Packs.FileExists(rig.Model))
                continue;
            var actor = new Motion(game.Packs, data, bank.Clip.Index, rig.Skeleton, rig.Model, token);
            actor.AttachRider(game.Packs, rider, bank.Clip.Name, token, game.Tables, rig.Model);
            Log("Scale " + actor.MountScale);
            var last = actor.Scene.Parts[^1];
            var pose = last.Positions.ToArray();
            actor.Sample(.35f);
            Require(!pose.SequenceEqual(last.Positions), "Rider did not move");
            actor.Sample(0);
            Require(pose.SequenceEqual(last.Positions), "Rider seek drift");
            if (id == 100)
            {
                settings.Characters["Test"] = maker.Import(new NpcChoice(1059772, ""));
                using var panel = new PlaybackPanel(
                    game.Packs,
                    data,
                    () => rig.Model,
                    bank.Clip.Name,
                    true,
                    clipIndex: bank.Clip.Index,
                    game: game,
                    settings: settings
                );
                var host = new Window
                {
                    Content = panel,
                    Width = 1100,
                    Height = 800,
                    ShowActivated = false,
                    ShowInTaskbar = false,
                    Position = new PixelPoint(-30000, -30000),
                };
                host.Show();
                try
                {
                    var picker = panel
                        .GetVisualDescendants()
                        .OfType<ComboBox>()
                        .Single(x => x.Items.OfType<Named<CharacterPreset?>>().Any());
                    for (int i = 0; i < 250 && !picker.IsVisible; i++)
                        await Task.Delay(50);
                    Require(picker.IsVisible, "Rider picker missing");
                    var gpu = panel.GetVisualDescendants().OfType<GpuView>().Single();
                    var size = gpu.Model!.Vertices;
                    picker.SelectedIndex = 1;
                    for (int i = 0; i < 250 && !picker.IsEnabled; i++)
                        await Task.Delay(50);
                    Require(gpu.Model!.Vertices > size, "Rider not attached");
                    var restored = Settings.Load();
                    Require(restored.SelectedRider == "Test", "Rider preference lost");
                    using var again = new PlaybackPanel(
                        game.Packs,
                        data,
                        () => rig.Model,
                        bank.Clip.Name,
                        true,
                        clipIndex: bank.Clip.Index,
                        game: game,
                        settings: restored
                    );
                    var rebuilt = again
                        .GetLogicalDescendants()
                        .OfType<ComboBox>()
                        .Single(x => x.Items.OfType<Named<CharacterPreset?>>().Any());
                    Require(rebuilt.SelectedIndex == 1, "Rebuilt rider selection");
                    picker.SelectedIndex = 0;
                    for (int i = 0; i < 250 && !picker.IsEnabled; i++)
                        await Task.Delay(50);
                    Require(Settings.Load().SelectedRider == "", "Explicit rider removal lost");
                    Require(gpu.Model!.Vertices == size, "Rider not removed");
                    Log("Rider picker OK");
                }
                finally
                {
                    host.Close();
                }
            }
            Log(actor.RiderClip + " " + actor.Scene.Summary);
            var view = new GpuView
            {
                Model = actor.Scene,
                Batches = GpuBatch.Prepare(actor.Scene, token),
                Pose = new Camera(.95f, .1f, 1.15f, 0, 0, false),
            };
            var window = new Window
            {
                Content = view,
                Width = 520,
                Height = 540,
                ShowActivated = false,
                ShowInTaskbar = false,
                Position = new PixelPoint(-30000, -30000),
            };
            window.Show();
            try
            {
                actor.Sample(.35f);
                view.RefreshVertices();
                Pictures.SavePng(
                    await view.Capture().WaitAsync(TimeSpan.FromSeconds(10)),
                    Path.Combine(scratch, $"ride{id}.png")
                );
            }
            finally
            {
                window.Close();
            }
        }
        Log("DONE");
    }
}
