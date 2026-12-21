using Avalonia.VisualTree;
using Godbert.Controls;
using Godbert.Desktop;
using Godbert.Studio;
using Godbert.Studio.Rendering;

namespace Godbert.Diagnostics;

sealed partial class Checks
{
    async Task CheckPoseUi()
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
            Log("Client languages " + string.Join(", ", w.Data.SupportedLanguages));
            Require(w.Data.SupportedLanguages.Contains(w.Data.Language), "Selected language unsupported");
            var t = w.Data.Tables;
            var builder = new CharacterBuilder(w.Data.GameData);
            var original = new CharacterPreset();
            var icons = builder.ChoiceIcons(original);
            Log(
                "Icons "
                    + string.Join(" ", icons.GroupBy(x => x.Key.Code).Select(x => $"{x.Key}={x.Count()}"))
            );
            Log("Unarmed 93 " + builder.Pose(original, 93, WeaponDisplay.Auto, token).Label);
            var sword = t.Item.First(i =>
                i.ItemUICategory?.RowId == 2
                && i.ModelMain.Value1 > 0
                && i.OpenModel(Xiv.EquipmentSlot.MainHand) != null
            );
            var shield = t.Item.FirstOrDefault(i =>
                i.ItemUICategory?.RowId == 11
                && i.ModelMain.Value1 > 0
                && i.OpenModel(Xiv.EquipmentSlot.OffHand) != null
            );
            var armed = builder.TryOn(original, sword);
            if (shield != null)
                armed = builder.TryOn(armed, shield);
            Require(original.Equipment.Count == 0, "Preset mutated");
            var hidden = builder.Resolve(armed, token, WeaponDisplay.Hidden);
            Require(!hidden.Paths.Contains("/weapon/"), "Hidden weapon");
            var clothed = builder.TryOn(
                armed,
                t.Item.First(i =>
                    i.EquipSlotCategory?.PossibleSlots.Contains(Xiv.EquipmentSlot.Body) == true
                    && i.ModelMain.Value1 > 0
                    && i.OpenModel(Xiv.EquipmentSlot.Body, 101) != null
                )
            );
            Require(
                !armed.Equipment.ContainsKey(Xiv.EquipmentSlot.Body)
                    && clothed.Equipment.ContainsKey(Xiv.EquipmentSlot.Body),
                "Try on changed original body"
            );
            foreach (int id in new[] { 0, 91, 92, 93, 107, 108 })
            {
                var result = builder.Pose(armed, id, WeaponDisplay.Auto, token);
                result.Animation?.Sample(.32f);
                Log(
                    $"{id}: {result.Label} {result.Scene.ModelPaths.Count(x => x.Contains("/weapon/"))} weapons"
                );
            }
            IEnumerable<T> All<T>()
                where T : Control => w.GetVisualDescendants().OfType<T>();
            async Task Wait(Func<bool> test, string name)
            {
                for (int i = 0; i < 320; i++)
                {
                    await Task.Delay(60);
                    if (test())
                        return;
                }
                throw new Exception(
                    name + " " + string.Join(" ", All<TextBlock>().TakeLast(6).Select(t => t.Text))
                );
            }
            async Task SaveScreenshot(string name)
            {
                await Task.Delay(450);
                using var shot = new RenderTargetBitmap(new PixelSize(1450, 900));
                shot.Render(w);
                shot.Save(Path.Combine(scratch, name + ".png"), new PngBitmapEncoderOptions());
            }
            await Wait(() => All<ListBox>().Any(l => l.ItemsSource is Subject[] a && a.Length > 0), "Items");
            var list = All<ListBox>().First(l => l.ItemsSource is Subject[]);
            var entry = list.Items.Cast<Subject>().First(s => s.Id == sword.RowId);
            list.SelectedItem = entry;
            list.ScrollIntoView(entry);
            All<Button>()
                .First(b => b.Content as string == UiText.Studio_Try)
                .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            await Wait(
                () => All<GpuView>().Any(v => v.Model?.ModelPaths.Any(p => p.Contains("/weapon/")) == true),
                "Try on"
            );
            await SaveScreenshot("try-on");
            All<Button>()
                .First(b =>
                    b.Content as string == UiText.Studio_Back
                    && ToolTip.GetTip(b)?.ToString()?.StartsWith("Preview on") == true
                )
                .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            await Wait(
                () =>
                    All<GpuView>()
                        .Any(v => v.Model != null && !v.Model.ModelPaths.Any(p => p.Contains("/human/"))),
                "Exit try on"
            );
            void Click(string hint) =>
                All<Button>()
                    .First(b => ToolTip.GetTip(b) as string == hint)
                    .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Click(UiText.Shell_CollapseSidebar);
            await SaveScreenshot("compact-selectors");
            foreach (var label in new[] { UiText.Shell_GAMECLIENT, UiText.Shell_LANGUAGE })
            {
                var selector = All<Button>()
                    .Single(button =>
                        Avalonia.Automation.AutomationProperties.GetName(button) == label
                        && button.IsEffectivelyVisible
                    );
                var popup = (Flyout)selector.Flyout!;
                popup.ShowAt(selector);
                await Task.Delay(150);
                var options = ((Control)popup.Content!)
                    .GetVisualDescendants()
                    .OfType<Button>()
                    .Select(option => option.Content?.ToString())
                    .ToArray();
                Require(options.Length > 0, $"Empty compact selector {label}");
                if (label == UiText.Shell_LANGUAGE)
                    Require(
                        options.SequenceEqual(
                            w.Data.SupportedLanguages.Select(language => language.ToString())
                        ),
                        "Language options differ between sidebar layouts"
                    );
                popup.Hide();
            }
            Click(UiText.Shell_ExpandSidebar);
            Click(UiText.Studio_Character);
            await Wait(() => All<GpuView>().Any(v => v.IsEffectivelyVisible && v.Model != null), "Editor");
            All<ComboBox>().First(b => b.Name == "PosePicker").SelectedIndex = 1;
            await Wait(() => All<TextBlock>().Any(t => t.Text?.StartsWith("Emote 91 ") == true), "Pose");
            await SaveScreenshot("editor-pose");
            var editorView = All<GpuView>().First(v => v.IsEffectivelyVisible && v.Model != null);
            var initial = await editorView.Capture().WaitAsync(TimeSpan.FromSeconds(5));
            await Task.Delay(450);
            var after = await editorView.Capture().WaitAsync(TimeSpan.FromSeconds(5));
            Require(!initial.Bgra.SequenceEqual(after.Bgra), "Pose frozen");
            Log("Pose playback OK");
            var editorTabs = All<TabControl>()
                .First(x => x.Items.OfType<TabItem>().Any(t => t.Header as string == UiText.Character_Gear));
            editorTabs.SelectedIndex = 1;
            await Wait(
                () => All<Button>().Count(button => button.Tag is Xiv.EquipmentSlot) == 12,
                "Gear slots"
            );
            var equippedButtons = All<Button>().Where(button => button.Tag is Xiv.EquipmentSlot).ToArray();
            Require(
                equippedButtons
                    .Select(button => button.Tag)
                    .SequenceEqual(
                        new object[]
                        {
                            Xiv.EquipmentSlot.MainHand,
                            Xiv.EquipmentSlot.Head,
                            Xiv.EquipmentSlot.Body,
                            Xiv.EquipmentSlot.Gloves,
                            Xiv.EquipmentSlot.Legs,
                            Xiv.EquipmentSlot.Feet,
                            Xiv.EquipmentSlot.OffHand,
                            Xiv.EquipmentSlot.Ears,
                            Xiv.EquipmentSlot.Neck,
                            Xiv.EquipmentSlot.Wrists,
                            Xiv.EquipmentSlot.FingerL,
                            Xiv.EquipmentSlot.FingerR,
                        }
                    ),
                "Equipment order"
            );
            foreach (var target in new[] { Xiv.EquipmentSlot.Gloves, Xiv.EquipmentSlot.MainHand })
            {
                var button = equippedButtons.Single(candidate => Equals(candidate.Tag, target));
                button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                Require(
                    equippedButtons.Single(candidate => candidate.BorderBrush == Accent) == button,
                    "Selected slot outline"
                );
            }
            await Wait(
                () =>
                    All<ComboBox>()
                        .Any(x =>
                            x.Items.OfType<Named<int>>().Any(n => n.Name == UiText.Character_AllCategories)
                            && x.ItemCount > 2
                        ),
                "Gear categories"
            );
            var filter = All<ComboBox>()
                .First(x => x.Items.OfType<Named<int>>().Any(n => n.Name == UiText.Character_AllCategories));
            filter.SelectedIndex = 1;
            await Wait(
                () =>
                    All<ListBox>()
                        .Any(l =>
                            l.Items.OfType<Garment>().Any()
                            && l.GetVisualDescendants().OfType<Image>().Any(i => i.Source != null)
                        ),
                "Item icons"
            );
            Require(
                equippedButtons.All(button => button.Content is Image { Source: not null }),
                "Missing slot placeholders"
            );
            await SaveScreenshot("gear-filter");
            equippedButtons
                .Single(button => Equals(button.Tag, Xiv.EquipmentSlot.Body))
                .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            var clothes = All<ListBox>().Single(control => control.Items.OfType<Garment>().Any());
            var channels = All<Button>()
                .Where(button =>
                    ToolTip.GetTip(button) as string == UiText.Character_Dye1
                    || ToolTip.GetTip(button) as string == UiText.Character_Dye2
                )
                .ToArray();
            Require(channels.Length == 2, "Missing dye controls");
            foreach (int count in new[] { 0, 1, 2 })
            {
                var garment = clothes
                    .Items.OfType<Garment>()
                    .FirstOrDefault(item => item.Id > 0 && t.Item[item.Id].DyeCount == count);
                if (garment == null)
                    continue;
                clothes.SelectedItem = garment;
                await Wait(
                    () => channels.Count(button => button.IsEffectivelyVisible) == count,
                    $"Dye channels for Item {garment.Id}"
                );
                Log($"Item {garment.Id} channels {count}");
                if (count == 0)
                    continue;

                var channel = channels[count - 1];
                var flyout = (Flyout)channel.Flyout!;
                flyout.ShowAt(channel);
                await Task.Delay(250);
                var content = (Control)flyout.Content!;
                var swatches = content
                    .GetVisualDescendants()
                    .OfType<Button>()
                    .Where(button => button.Content is Border)
                    .ToArray();
                Require(
                    swatches.Length > 0 && swatches.All(button => ToolTip.GetTip(button) is string),
                    "Missing dye swatches or names"
                );
                Log($"Dye palette {swatches.Length} swatches");
                var swatch = swatches.First();
                swatch.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                await Wait(
                    () =>
                        channel
                            .GetVisualDescendants()
                            .OfType<TextBlock>()
                            .Any(label => label.Text?.Contains((string)ToolTip.GetTip(swatch)!) == true),
                    "Dye selection did not update"
                );
            }
            await SaveScreenshot("gear-dyes");
        }
        finally
        {
            w.Close();
        }
        Log("DONE");
    }
}
