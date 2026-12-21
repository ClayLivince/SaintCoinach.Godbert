using Avalonia.VisualTree;
using Godbert.Controls;
using Godbert.Desktop;
using Godbert.Studio;
using Godbert.Studio.Animation;
using Godbert.Studio.Character;
using Godbert.Studio.Rendering;
using Godbert.Workspace;

namespace Godbert.Diagnostics;

sealed partial class Checks
{
    async Task CheckDressUi()
    {
        if (Environment.GetCommandLineArgs() is [.., var db, _] && File.Exists(db))
            settings.Database = db;
        var w = new Shell(null, settings, true)
        {
            ShowInTaskbar = false,
            ShowActivated = false,
            Position = new PixelPoint(-30000, -30000),
        };
        w.Show();
        IEnumerable<T> All<T>()
            where T : Control => w.GetVisualDescendants().OfType<T>();
        async Task WaitUntil(Func<bool> test, string stage)
        {
            for (int i = 0; i < 320; i++)
            {
                await Task.Delay(80);
                if (test())
                {
                    Log(stage + " OK");
                    return;
                }
            }
            throw new Exception(
                stage + " " + string.Join(" | ", All<TextBlock>().Select(x => x.Text).TakeLast(10))
            );
        }
        try
        {
            await w.Connect(
                PageId.Studio,
                root,
                Language.ChineseSimplified,
                Environment.GetCommandLineArgs().Last()
            );
            void Click(string caption) =>
                All<Button>()
                    .First(b =>
                        (b.Content?.ToString() == caption || ToolTip.GetTip(b) as string == caption)
                        && b.IsEnabled
                    )
                    .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            await WaitUntil(
                () =>
                    All<Button>()
                        .Any(b => ToolTip.GetTip(b) as string == UiText.Studio_Character && b.IsEnabled),
                "Character tools"
            );
            Click(UiText.Studio_Character);
            await WaitUntil(() => All<ComboBox>().Any(b => b.SelectedItem is CharacterOrigin), "Origins");
            var tabs = All<TabControl>()
                .First(t =>
                    t.Items.OfType<TabItem>().Any(x => x.Header?.ToString() == UiText.Character_ENPC)
                );
            tabs.SelectedIndex = 2;
            await WaitUntil(
                () =>
                    All<TextBox>().Any(b => b.PlaceholderText == UiText.Character_ENPCNameOrID)
                    && All<ListBox>().Any(b => b.ItemsSource is NpcChoice[]),
                "Resident index"
            );
            var races = All<ComboBox>().First(b => b.SelectedItem?.ToString() == UiText.Character_AllRaces);
            var gearStates = All<ComboBox>()
                .First(b => b.SelectedItem?.ToString() == UiText.Character_AnyGear);
            var residents = All<ListBox>().First(b => b.ItemsSource is NpcChoice[]);
            var baseline = residents.Items.OfType<NpcChoice>().ToArray();
            var tribes = All<ComboBox>().First(b => b.SelectedItem?.ToString() == UiText.Character_AllTribes);
            var genders = All<ComboBox>()
                .First(b => b.SelectedItem?.ToString() == UiText.Character_AllGenders);
            var equipped = baseline.First(n => n.Gear == ResidentGear.Equipped && n.Tribe > 0);
            races.SelectedIndex = equipped.Race;
            tribes.SelectedItem = tribes.Items.OfType<Named<int>>().First(t => t.Value == equipped.Tribe);
            genders.SelectedIndex = equipped.Gender + 1;
            gearStates.SelectedIndex = 1;
            Require(
                residents.ItemCount > 0
                    && residents
                        .Items.OfType<NpcChoice>()
                        .All(n =>
                            n.Race == equipped.Race
                            && n.Tribe == equipped.Tribe
                            && n.Gender == equipped.Gender
                            && n.Requested == n.Loaded
                            && n.Loaded > 0
                        ),
                "Combined filters"
            );
            races.SelectedIndex = 0;
            tribes.SelectedIndex = 0;
            genders.SelectedIndex = 0;
            for (int i = 1; i <= 4; i++)
            {
                gearStates.SelectedIndex = i;
                Require(residents.ItemCount == baseline.Count(n => (int)n.Gear == i), "Gear group");
                Log($"{(ResidentGear)i} {residents.ItemCount}");
            }
            gearStates.SelectedIndex = 0;
            Require(residents.ItemCount == baseline.Length, "Clear filters");
            bool partial = root.Contains("bench", StringComparison.OrdinalIgnoreCase);
            int npcId = 1000100;
            string expectedTop = "e9066_top";
            if (partial)
            {
                var maker = new CharacterBuilder(w.Data.GameData);
                var rows = All<ListBox>()
                    .First(b => b.ItemsSource is NpcChoice[])
                    .Items.OfType<NpcChoice>()
                    .ToArray();
                var npc = rows.Select(n => maker.Import(n))
                    .First(c =>
                        c.Race is > 0 and <= 8
                        && c.Tribe > 0
                        && c.Equipment.TryGetValue(Xiv.EquipmentSlot.Body, out var top)
                        && (top.Model & 65535) < 9900
                        && maker.Available(c, Xiv.EquipmentSlot.Body, top)
                    );
                npcId = npc.Npc;
                expectedTop = $"e{npc.Equipment[Xiv.EquipmentSlot.Body].Model & 65535:D4}_top";
                Log($"Benchmark NPC {npcId} · {expectedTop}");
            }
            All<TextBox>().First(b => b.PlaceholderText == UiText.Character_ENPCNameOrID).Text =
                npcId.ToString();
            await WaitUntil(
                () => All<ListBox>().Any(b => b.ItemsSource is NpcChoice[] && b.ItemCount == 1),
                "Search"
            );
            All<ListBox>().First(b => b.ItemsSource is NpcChoice[]).SelectedIndex = 0;
            await WaitUntil(
                () => All<GpuView>().Any(v => v.Model?.ModelPaths.Any(p => p.Contains(expectedTop)) == true),
                "NPC gear preview"
            );
            Click(UiText.Character_CopyToCharacter);
            await WaitUntil(() => tabs.SelectedIndex == 0, "Copy");
            if (partial)
                All<ComboBox>().First(b => b.ItemsSource is CharacterOrigin[]).SelectedItem = All<ComboBox>()
                    .First(b => b.ItemsSource is CharacterOrigin[])
                    .Items.OfType<CharacterOrigin>()
                    .First(o => o.Race == 2 && o.Gender == 1);
            await WaitUntil(
                () => All<ComboBox>().Any(b => b.SelectedItem is CharacterOrigin { Race: 2, Gender: 1 }),
                "Origin selection"
            );
            var skin = All<ComboBox>().First(b => b.ItemsSource is SkinTone[]);
            skin.SelectedIndex = 3;
            var hairPicker = All<ComboBox>().First(b => b.Name == CharacterParameter.HairColor);
            hairPicker.SelectedIndex = 41;
            All<CheckBox>().First(b => b.Name == CharacterParameter.HairHighlight).IsChecked = true;
            All<Slider>().First(b => b.Name == CharacterParameter.Height).Value = 71;
            tabs.SelectedIndex = 1;
            await WaitUntil(
                () => All<ListBox>().Any(b => b.ItemsSource is Garment[] && b.ItemCount > 0),
                "Wardrobe"
            );
            var gear = All<ListBox>().First(b => b.ItemsSource is Garment[]);
            var garment = gear.Items.OfType<Garment>().First();
            gear.SelectedItem = garment;
            await WaitUntil(
                () =>
                    All<GpuView>()
                        .Any(v =>
                            v.Model?.ModelPaths.Any(p => p.Contains($"e{garment.Model & 65535:D4}_top"))
                            == true
                        ),
                "Wear"
            );
            var name = All<TextBox>().First(b => b.PlaceholderText == UiText.Character_PresetName);
            name.Text = "UI-" + Guid.NewGuid().ToString("N");
            await Task.Delay(100);
            Click(UiText.Character_SaveUse);
            var saved = Settings.Load().Characters[name.Text!];
            Require(
                saved.Parameters["Height"] == 71
                    && saved.Parameters["HairColor"] == 41
                    && (saved.Parameters["HairHighlight"] & 128) != 0,
                "Saved appearance"
            );
            Require(
                saved.Parameters["SkinColor"] == 3
                    && saved.Body == 601
                    && saved.Npc == npcId
                    && saved.Equipment[Xiv.EquipmentSlot.Body].Id == garment.Id,
                "Saved data"
            );
            Click(UiText.Studio_BackToStudio);
            w.Navigate(PageId.Studio, "chara/human/c0101/animation/a0001/bt_common/normal/item_end.pap");
            await WaitUntil(
                () =>
                    All<PlaybackPanel>()
                        .Any(p =>
                            p.GetVisualDescendants()
                                .OfType<GpuView>()
                                .Any(v =>
                                    v.Model?.ModelPaths.Any(path => path.Contains("c0601/obj/face")) == true
                                )
                        ),
                "Human preset PAP"
            );
            All<ComboBox>()
                .First(b => b.SelectedItem is Named<string> a && a.Value == name.Text)
                .SelectedIndex = 0;
            await WaitUntil(
                () =>
                    All<PlaybackPanel>()
                        .Any(p =>
                            p.GetVisualDescendants()
                                .OfType<GpuView>()
                                .Any(v =>
                                    v.Model?.ModelPaths.Any(path => path.Contains("c0101/obj/face")) == true
                                )
                        ),
                "Default actor"
            );
            if (File.Exists(settings.Database))
            {
                All<ComboBox>()
                    .First(b => b.Items.OfType<Named<string>>().Any(a => a.Value == name.Text))
                    .SelectedIndex = 1;
                All<ComboBox>().First(b => b.Items.Cast<object>().Contains("Action")).SelectedItem = "Action";
                await WaitUntil(
                    () =>
                        All<ListBox>()
                            .Any(b => b.Items.OfType<Subject>().Any(s => s.Sheet == "Action" && s.Id == 9)),
                    "Actions"
                );
                var actions = All<ListBox>().First(b => b.ItemsSource is Subject[]);
                actions.SelectedItem = actions.Items.OfType<Subject>().First(s => s.Id == 9);
                Click(UiText.Common_Play);
                await WaitUntil(
                    () =>
                        All<ComboBox>()
                            .Any(b =>
                                b.Items.OfType<StudioClip>()
                                    .Any(c => c.Path.EndsWith(".pap") && !c.Path.EndsWith("item_end.pap"))
                            ),
                    "Action clips"
                );
                var clips = All<ComboBox>().First(b => b.SelectedItem is StudioClip);
                clips.SelectedItem = clips.Items.OfType<StudioClip>().First(c => c.Path.EndsWith(".pap"));
                await WaitUntil(
                    () =>
                        All<PlaybackPanel>()
                            .Any(p =>
                                p.GetVisualDescendants()
                                    .OfType<GpuView>()
                                    .Any(v =>
                                        v.Model?.ModelPaths.Any(path => path.Contains("c0601/obj/face"))
                                        == true
                                    )
                            ),
                    "Action preset"
                );
                var fxToggle = All<CheckBox>().First(b => b.Content?.ToString() == UiText.Playback_PlayFX);
                var view = All<PlaybackPanel>().First().GetVisualDescendants().OfType<GpuView>().First();
                await WaitUntil(() => view.Fx != null, "Action FX");
                foreach (var fx in clips.Items.OfType<StudioClip>().Where(x => x.Placement != null).Take(8))
                    Log($"{fx.Path} {fx.Frame} {fx.Frames} {fx.Placement}");
                fxToggle.IsChecked = false;
                Require(view.Fx == null && !view.ExtraEffects.Any() && view.Model != null, "Motion only");
                fxToggle.IsChecked = true;
                await WaitUntil(() => view.Fx != null, "Action FX restored");
                Log("Action FX on/off/on");
            }
            settings.Characters.Remove(name.Text!);
            settings.Save();
            Log("DONE");
        }
        finally
        {
            w.Close();
        }
    }
}
