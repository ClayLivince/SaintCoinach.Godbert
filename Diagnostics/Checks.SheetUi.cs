using Avalonia.VisualTree;
using Godbert.Data;
using Godbert.Desktop;
using Godbert.Workspace;

namespace Godbert.Diagnostics;

sealed partial class Checks
{
    async Task CheckSheetUi(string database)
    {
        if (database == "--navigation")
        {
            var args = Environment.GetCommandLineArgs();
            settings.VersionDirectory = args[^3];
            settings.Clients = [root, args[^2]];
        }
        var testWindow = new Shell(null, settings, true)
        {
            Width = 1480,
            Height = 900,
            ShowInTaskbar = false,
            ShowActivated = false,
            Position = new PixelPoint(-30000, -30000),
        };
        testWindow.Show();
        IEnumerable<T> All<T>()
            where T : Control => testWindow.GetVisualDescendants().OfType<T>();
        async Task WaitUntil(Func<bool> fn, string label)
        {
            for (int i = 0; i < 240; i++)
            {
                await Task.Delay(60);
                if (fn())
                {
                    Log(label + " OK");
                    return;
                }
            }
            throw new InvalidOperationException(
                label + " " + string.Join(" ", All<TextBlock>().Select(x => x.Text).TakeLast(5))
            );
        }
        try
        {
            await testWindow.Connect(
                PageId.Data,
                root,
                Language.ChineseSimplified,
                Environment.GetCommandLineArgs().Last()
            );
            var sheetSession = testWindow.Data;
            if (database == "--navigation")
            {
                await CheckNavigation(testWindow, scratch, Log);
                Log("DONE");
                return;
            }
            var sample = new Sheet(sheetSession, "Achievement", token);
            var item = sample.Read(
                new RowKey(7, null),
                sample.Fields.Single(x => x.Name == "Item"),
                false,
                true
            );
            Log($"{item.Text} -> {item.Target} {item.Id} badge {item.Badge}");
            Require(item.Badge > 0 && !item.Text.Contains("#"), "Item default/icon");
            var quests = sheetSession.GameData.GetSheet<Xiv.Quest>();
            Log(
                "Quest "
                    + string.Join(
                        ",",
                        quests.Keys.Where(i => i > 0).Take(10).Select(i => quests[i].EventIconId())
                    )
            );
            var shop = new Sheet(sheetSession, "SpecialShop", token);
            Log(string.Join(" ", shop.Fields.Take(6).Select(x => x.Name)));
            var json = shop.Json(shop.Keys.First(), token);
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            Require(
                doc.RootElement.EnumerateObject()
                    .Any(x => x.Value.ValueKind == System.Text.Json.JsonValueKind.Array),
                "Nested arrays"
            );
            _ = TablesPage.JsonTree(doc.RootElement);
            var path = Path.Combine(scratch, "Achievement.json");
            sample.ExportJson(path, null, token);
            using var array = System.Text.Json.JsonDocument.Parse(File.ReadAllBytes(path));
            Require(array.RootElement.GetArrayLength() == sample.Keys.Length, "Whole JSON");
            Log("JSON OK");
            void SaveScreenshot(string name)
            {
                using var image = new RenderTargetBitmap(
                    new PixelSize((int)testWindow.Bounds.Width, (int)testWindow.Bounds.Height)
                );
                image.Render(testWindow);
                image.Save(Path.Combine(scratch, name + ".png"), new PngBitmapEncoderOptions());
            }
            var table = All<DataGrid>().First();
            int Size() => table.ItemsSource?.Cast<object>().Count() ?? 0;
            await WaitUntil(() => Size() == 128, "First rows");
            await Task.Delay(350);
            async Task<Window> Picker()
            {
                All<Button>()
                    .First(b => ToolTip.GetTip(b) as string == UiText.Data_ChooseColumnsToDisplayAndSearch)
                    .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                await WaitUntil(() => testWindow.OwnedWindows.Any(), "Open field tree");
                return testWindow.OwnedWindows.Single();
            }
            async Task PickButton(Window window, string name)
            {
                Button? Target() =>
                    window
                        .GetVisualDescendants()
                        .OfType<Button>()
                        .FirstOrDefault(b =>
                            ToolTip.GetTip(b) as string == name || b.Content as string == name
                        );
                await WaitUntil(() => Target() != null, name);
                Target()!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            }
            var picker = await Picker();
            foreach (int i in new[] { 1, 3, 5 })
                await PickButton(picker, "Freeze " + table.Columns[i].Header);
            picker.GetVisualDescendants().OfType<TextBox>().First().Text = "IsGlamorous";
            await PickButton(picker, "Freeze IsGlamorous");
            await PickButton(picker, "Apply");
            await WaitUntil(
                () => All<Button>().Any(b => ToolTip.GetTip(b) as string == "Unfreeze IsGlamorous"),
                "Distant pin"
            );
            await Task.Delay(450);
            SaveScreenshot("pinned-right");
            table.ScrollIntoView(table.ItemsSource!.Cast<object>().First(), table.Columns[17]);
            await WaitUntil(
                () => All<Button>().Any(b => ToolTip.GetTip(b) as string == "Unfreeze Singular"),
                "Pinned start"
            );
            await Task.Delay(500);
            SaveScreenshot("pinned-both");
            Require(All<Grid>().Any(g => g.Tag is CellPoint p && p.Column > 60), "Pinned cells realized");
            Require(Settings.Load().TableLayouts.Values.Any(v => v.Pinned?.Length == 4), "Saved pins");
            var pinned = All<Grid>().First(g => g.Tag is CellPoint p && p.Column > 60 && p.Row == 0);
            var mouse = new Pointer(40, PointerType.Mouse, true);
            var held = new PointerPointProperties(
                RawInputModifiers.LeftMouseButton,
                PointerUpdateKind.LeftButtonPressed
            );
            var pt = pinned.TranslatePoint(new Point(10, 10), testWindow)!.Value;
            pinned.RaiseEvent(
                new PointerPressedEventArgs(pinned, mouse, testWindow, pt, 1, held, KeyModifiers.None, 1)
            );
            pinned.RaiseEvent(
                new PointerReleasedEventArgs(
                    pinned,
                    mouse,
                    testWindow,
                    pt,
                    2,
                    new PointerPointProperties(),
                    KeyModifiers.None,
                    MouseButton.Left
                )
            );
            Require(await testWindow.ActiveTables!.SelectedText() == "False", "Pinned copy");
            Log("Pinned copy OK");
            Log(
                "Bars "
                    + string.Join(
                        " ",
                        table
                            .GetVisualDescendants()
                            .OfType<Avalonia.Controls.Primitives.ScrollBar>()
                            .Select(b => $"{b.Name} {b.Maximum}")
                    )
            );
            var r = table.GetVisualDescendants().OfType<DataGridRow>().First();
            Require(r.ContextMenu != null, "Row menu");
            table.ScrollIntoView(table.ItemsSource!.Cast<object>().Last(), table.Columns[0]);
            await WaitUntil(() => Size() > 128, "Append rows");
            table.ScrollIntoView(table.ItemsSource!.Cast<object>().Last(), table.Columns.Last());
            await WaitUntil(() => table.Columns.Count > 33, "Append columns");
            testWindow.Navigate(PageId.Data, "Achievement", 7);
            await WaitUntil(
                () => All<DataGrid>().Any(g => g.SelectedItem is GridRow row && row.Key.Row == 7),
                "Jump"
            );
            table = All<DataGrid>().First();
            table.ScrollIntoView(table.SelectedItem, table.Columns.First(c => c.Header as string == "Item"));
            await WaitUntil(() => All<TextBlock>().Any(t => t.Text == item.Text), "Item text");
            await WaitUntil(() => All<Image>().Any(t => t.Source != null), "Icon");
            table.ScrollIntoView(table.SelectedItem, table.Columns.First(c => c.Header as string == "Icon"));
            await Task.Delay(500);
            SaveScreenshot("sheet-badges");
            var dataRow = table
                .GetVisualDescendants()
                .OfType<DataGridRow>()
                .First(x => x.DataContext is GridRow gr && gr.Key.Row == 7);
            var iconCell = dataRow
                .GetVisualDescendants()
                .OfType<Border>()
                .First(b => ToolTip.GetTip(b) as string == "Icon 2565");
            iconCell.RaiseEvent(
                new TappedEventArgs(
                    InputElement.TappedEvent,
                    new PointerEventArgs(
                        InputElement.PointerPressedEvent,
                        iconCell,
                        new Pointer(21, PointerType.Mouse, true),
                        testWindow,
                        default,
                        1,
                        new PointerPointProperties(),
                        KeyModifiers.None
                    )
                )
            );
            await WaitUntil(() => testWindow.OwnedWindows.Any(x => x.Title == "Icon 2565"), "Icon preview");
            var popup = testWindow.OwnedWindows.Single();
            popup.GetVisualDescendants().OfType<CheckBox>().Single().IsChecked = true;
            await WaitUntil(
                () =>
                    popup
                        .GetVisualDescendants()
                        .OfType<TextBlock>()
                        .Any(t => t.Text?.Contains("_hr1.tex") == true),
                "High-res texture"
            );
            Require(Settings.Load().DataIconHighRes, "Remember high-res");
            popup.Close();
            var view = dataRow.ContextMenu!.Items.OfType<MenuItem>().First();
            view.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
            await WaitUntil(
                () => testWindow.OwnedWindows.Any(x => x.Title?.Contains("#7") == true),
                "View row JSON"
            );
            var viewer = testWindow.OwnedWindows.First();
            Require(
                viewer.GetVisualDescendants().OfType<Button>().Any(x => x.Content as string == "▾"),
                "Tree"
            );
            viewer.Close();
            table = All<DataGrid>().First();
            table.ScrollIntoView(table.SelectedItem, table.Columns.Last());
            await WaitUntil(() => All<Button>().Any(b => b.Content as string == "▾ Data"), "Array header");
            void Click(string name) =>
                All<Button>()
                    .First(b => b.Content as string == name)
                    .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Click("▾ Data");
            await WaitUntil(() => All<Button>().Any(b => b.Content as string == "▸ Data"), "Fold");
            Click("▸ Data");
            await WaitUntil(() => All<Button>().Any(b => b.Content as string == "▾ Data"), "Expand");
            testWindow.Navigate(PageId.Data, "SpecialShop");
            await WaitUntil(
                () => All<Button>().Any(b => b.Content as string == "▾ Listing"),
                "Nested header"
            );
            await Task.Delay(500);
            SaveScreenshot("sheet-nested");
            var tree = await Picker();
            await PickButton(tree, "Listing");
            await PickButton(tree, "Listing[0]");
            await PickButton(tree, "Hide Listing[0]");
            await PickButton(tree, "Show Listing[0]");
            await PickButton(tree, "Cancel");
            Click("▾ Listing");
            await WaitUntil(() => All<Button>().Any(b => b.Content as string == "▸ Listing"), "Fold Listing");
            testWindow.OpenSheet("Achievement", 7);
            await WaitUntil(
                () => All<DataGrid>().Any(g => g.SelectedItem is GridRow row && row.Key.Row == 7),
                "Leave folded sheet"
            );
            testWindow.OpenSheet("SpecialShop");
            await WaitUntil(
                () => All<Button>().Any(b => b.Content as string == "▸ Listing"),
                "Remember Listing"
            );
            Click("▸ Listing");
            await WaitUntil(
                () => All<Button>().Any(b => b.Content as string == "▾ Listing"),
                "Expand Listing"
            );
            testWindow.OpenSheet("Item");
            await WaitUntil(
                () => All<Button>().Any(b => ToolTip.GetTip(b) as string == "Unfreeze IsGlamorous"),
                "Restore independent pins"
            );
        }
        finally
        {
            testWindow.Close();
        }
        Log("DONE");
    }
}
