using Avalonia.VisualTree;
using Godbert.Data;
using Godbert.Desktop;
using Godbert.Workspace;

namespace Godbert.Diagnostics;

sealed partial class Checks
{
    async Task CheckDefinitionUi()
    {
        var source = Environment.GetCommandLineArgs().Last();
        var copy = Path.Combine(scratch, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(copy);
        await Task.Run(() =>
        {
            foreach (var file in Directory.EnumerateFiles(source, "*.json", SearchOption.AllDirectories))
            {
                var destination = Path.Combine(copy, Path.GetRelativePath(source, file));
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                File.Copy(file, destination);
            }
        });
        var window = new Shell(null, settings, true)
        {
            ShowInTaskbar = false,
            ShowActivated = false,
            Position = new PixelPoint(-30000, -30000),
            Width = 1450,
            Height = 900,
        };
        window.Show();
        try
        {
            await window.Connect(PageId.Definitions, root, definitions: copy, target: "Item");
            for (int attempt = 0; attempt < 400; attempt++)
            {
                await Task.Delay(100);
                if (
                    window.Host.Content
                        is not Godbert.Definitions.Editor.DefinitionEditor
                        {
                            DataContext: Godbert.Definitions.Editor.MainViewModel model
                        }
                    || model.IsBusy
                )
                    continue;
                if (attempt % 20 == 0)
                    Log(model.Status);
                if (model.Sheet is not { Title: "Item" } sheet)
                    continue;
                Require(model.DefinitionsPath == copy, "Expected scratch definitions");
                Require(
                    window.PageTools.GetVisualDescendants().OfType<Button>().Count() == 2,
                    "Expected two title actions"
                );
                Log(model.Status);
                await Task.Delay(250);
                using var image = new RenderTargetBitmap(
                    new PixelSize((int)window.Bounds.Width, (int)window.Bounds.Height)
                );
                image.Render((Control)window.Content!);
                image.Save(Path.Combine(scratch, "schema.png"), new PngBitmapEncoderOptions());
                model.RenameRow(sheet.Rows[0], "ScratchName");
                Require(model.HasUnsavedChanges, "Rename failed: " + model.Status + model.EditError);
                model.UndoCommand.Execute(null);
                Require(!model.HasUnsavedChanges, "Undo failed");
                model.RedoCommand.Execute(null);
                model.SaveAllCommand.Execute(null);
                Require(
                    !model.HasUnsavedChanges
                        && File.ReadAllText(Path.Combine(copy, "Item.json")).Contains("ScratchName"),
                    "Scratch save failed: " + model.Status
                );
                var buttons = window
                    .Host.GetVisualDescendants()
                    .OfType<Button>()
                    .Where(button => button.Name != null)
                    .ToList();
                foreach (
                    var (name, label, shortcut) in new[]
                    {
                        ("UndoButton", UiText.Definitions_EditorUndo, "Ctrl+Z"),
                        ("RedoButton", UiText.Definitions_EditorRedo, "Ctrl+Y"),
                        ("SaveSheetButton", UiText.Definitions_EditorSaveSheet, "Ctrl+S"),
                        ("SaveAllButton", UiText.Definitions_EditorSaveAll, "Ctrl+Shift+S"),
                    }
                )
                {
                    var button = buttons.Single(button => button.Name == name);
                    var hint = ToolTip.GetTip(button) as string;
                    Require(
                        button.Content is Control
                            && button.Command != null
                            && hint != null
                            && hint.Contains(label)
                            && hint.Contains(shortcut),
                        name + " icon and shortcut"
                    );
                }
                var filter = buttons.Single(button => button.Name == "SheetFiltersButton");
                var menu = (Flyout)filter.Flyout!;
                menu.ShowAt(filter);
                await Task.Delay(120);
                var choices = ((StackPanel)menu.Content!).Children.OfType<CheckBox>().ToArray();
                Require(choices.Length == 5, "Expected five sheet filters");
                choices[0].IsChecked = true;
                Require(model.OnlyExh && filter.Classes.Contains("accent"), "Active filter indicator");
                choices[2].IsChecked = true;
                Require(
                    model.OnlyUnknown && !model.OnlyExh && choices[0].IsChecked == false,
                    "Exclusive filters"
                );
                menu.Hide();
                await Task.Delay(150);
                menu.ShowAt(filter);
                await Task.Delay(120);
                Require(choices[2].IsChecked == true, "Filter lost when reopening");
                choices[2].IsChecked = false;
                Require(!filter.Classes.Contains("accent"), "Inactive filter indicator");
                menu.Hide();
                Log("Toolbar and filters passed");
                window.Navigate(PageId.Workspace);
                for (int wait = 0; wait < 300 && window.Host.Content is not TabControl; wait++)
                    await Task.Delay(100);
                await Task.Delay(250);
                Require(!window.PageTools.IsVisible, "Definition actions leaked");
                var tabs = (TabControl)window.Host.Content!;
                tabs.SelectedItem = tabs
                    .Items.OfType<TabItem>()
                    .Single(tab => Equals(tab.Header, UiText.Common_Definitions));
                await Task.Delay(200);
                Require(
                    tabs.GetVisualDescendants().OfType<TextBox>().Count(box => box.IsEffectivelyVisible) >= 3,
                    "Missing definition settings"
                );
                var repository = tabs.GetVisualDescendants()
                    .OfType<TextBox>()
                    .Single(box => box.PlaceholderText == "EXDSchema");
                repository.Text = copy;
                var apply = tabs.GetVisualDescendants()
                    .OfType<Button>()
                    .Single(button => Equals(button.Content, UiText.Definitions_SettingsApply));
                apply.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                Require(Settings.Load().Editor.ExdPath == copy, "Definition settings were not saved");
                Log("DONE");
                return;
            }
            throw new TimeoutException("Item did not load");
        }
        finally
        {
            window.Close();
        }
    }

    async Task CheckSchemaClient()
    {
        var bench = Environment.GetCommandLineArgs().Last();
        var shellTest = new Shell(null, settings, true)
        {
            ShowInTaskbar = false,
            ShowActivated = false,
            Position = new PixelPoint(-30000, -30000),
        };
        shellTest.Show();
        async Task<Godbert.Definitions.Editor.MainViewModel> Loaded()
        {
            for (int i = 0; i < 400; i++)
            {
                await Task.Delay(100);
                if (
                    shellTest
                        .Host.GetVisualDescendants()
                        .OfType<Godbert.Definitions.Editor.DefinitionEditor>()
                        .FirstOrDefault()
                        ?.DataContext
                    is Godbert.Definitions.Editor.MainViewModel { IsBusy: false } vm
                )
                {
                    Log(vm.Status);
                    Require(vm.Sheets.Count > 0, "Embedded Schema load");
                    return vm;
                }
            }
            throw new TimeoutException("No embedded Schema view");
        }
        try
        {
            await shellTest.Connect(PageId.Data, root);
            await shellTest.Connect(PageId.Definitions, bench);
            var vm = await Loaded();
            var preview = new Sheet(shellTest.Data, "Item", token);
            Log(preview.Status);
            Require(preview.Fields.Any(f => f.Name.StartsWith('~')), "No provisional column names");
            var before = vm.DefinitionsPath;
            string Digest(string dir) =>
                Convert.ToHexString(
                    System.Security.Cryptography.SHA256.HashData(
                        Directory
                            .GetFiles(dir, "*.json", SearchOption.AllDirectories)
                            .Order()
                            .SelectMany(File.ReadAllBytes)
                            .ToArray()
                    )
                );
            var original = Digest(before);
            var ids = shellTest.Data.Excel.InstalledSheets.ToHashSet();
            Require(ids.SetEquals(vm.Sheets.Select(x => x.Name)), "Client sheet list mismatch");
            vm.OnlyExh = true;
            Log($"Changed {vm.Sheets.Count(x => !x.NewSheet)}, new {vm.Sheets.Count(x => x.NewSheet)}");
            vm.SelectedSheetItem = vm.Sheets.Single(x => x.Name == "Item");
            for (int i = 0; i < 100 && vm.Sheet == null; i++)
                await Task.Delay(100);
            Require(vm.Sheet?.CanMigrate == true, "Item migration unavailable");
            await Task.Delay(250);
            using (
                var screenshot = new RenderTargetBitmap(
                    new PixelSize((int)shellTest.Bounds.Width, (int)shellTest.Bounds.Height)
                )
            )
            {
                screenshot.Render((Control)shellTest.Content!);
                screenshot.Save(Path.Combine(scratch, "schema.png"), new PngBitmapEncoderOptions());
            }
            Require(vm.OldDataPath == Settings.ClientRoot(root), "Previous client missing");
            var migrate = shellTest
                .PageTools.GetVisualDescendants()
                .OfType<Button>()
                .Single(x => x.Content as string == UiText.Definitions_MigrateToNewCopy);
            migrate.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            for (int i = 0; i < 1200 && settings.Definitions == ""; i++)
                await Task.Delay(100);
            Require(
                Directory.Exists(settings.Definitions) && settings.Definitions != before,
                "No migration copy"
            );
            var migratedVm = await Loaded();
            Log("Migration folder " + settings.Definitions);
            foreach (
                var row in File.ReadLines(Path.Combine(settings.Definitions, "migration.tsv"))
                    .Where(x =>
                        x.StartsWith("Item\t") || x.StartsWith("Action\t") || x.Contains("\tSkipped\t")
                    )
                    .Take(12)
            )
                Log(row);
            Require(Digest(before) == original, "Source definitions modified");
            Require(
                vm.Sheets.Count > 0
                    && migratedVm.Sheets.Any(s => s.Name == "ItemRepairResource" && !s.HasVersion),
                "An empty migration must not be promoted"
            );
            var migratedItem = new Sheet(shellTest.Data, "Item", token);
            Log(
                $"Item: {migratedItem.Status} {migratedItem.Fields.Count(f => !f.Name.StartsWith('#'))} named"
            );
            Require(migratedItem.Fields.Any(f => !f.Name.StartsWith('#')), "No Item columns");
            var nested = migratedVm.Sheets.First(x =>
                x.NewSheet && x.Name.Contains('/') && x.ColumnCount > 0
            );
            migratedVm.SelectedSheetItem = nested;
            for (int i = 0; i < 100 && migratedVm.Sheet?.Title != nested.Name; i++)
                await Task.Delay(100);
            Require(migratedVm.Sheet?.Title == nested.Name, "No nested sheet");
            migratedVm.RenameRow(migratedVm.Sheet!.Rows[0], "TestColumn");
            Require(migratedVm.HasUnsavedChanges, "Embedded edit failed");
            migratedVm.SaveCommand.Execute(null);
            Require(!migratedVm.HasUnsavedChanges, "Embedded save failed");
            shellTest.OpenSheet(nested.Name);
            for (
                int i = 0;
                i < 100
                    && shellTest
                        .Host.GetVisualDescendants()
                        .OfType<Godbert.Definitions.Editor.DefinitionEditor>()
                        .Any();
                i++
            )
                await Task.Delay(100);
            Require(
                new Sheet(shellTest.Data, nested.Name, token).Fields[0].Name == "TestColumn",
                "Runtime reload failed"
            );
            Log("Nested edit/save/reload OK " + nested.Name);
            var copy = settings.Definitions;
            await shellTest.Connect(PageId.Data, root);
            Require(
                settings.Definitions == "" && shellTest.Data.GameData.CheckSheet<Xiv.Item>().Compatible,
                "Client definition leaked"
            );
            await shellTest.Connect(PageId.Data, bench);
            Require(
                settings.Definitions == copy
                    && Settings.Load().DefinitionsFor(Settings.ClientRoot(bench)) == copy,
                "Client copy lost"
            );
            var feed = settings.Paths!.Feed();
            await Task.Run(() => feed.Update(token));
            var scanResult = await Task.Run(() =>
                SaintCoinach.Paths.AutomaticReview.Scan(
                    bench,
                    Path.Combine(scratch, "scan"),
                    Path.Combine(scratch, "review"),
                    feed,
                    copy,
                    Log,
                    token
                )
            );
            Log($"Approved {scanResult.Approved}, pending {scanResult.Pending}");
            Require(scanResult.Approved == 0, "Single-index auto approval");
        }
        finally
        {
            shellTest.Close();
        }
        Log("DONE");
    }
}
