using Avalonia.VisualTree;
using Godbert.Controls;
using Godbert.Data;
using Godbert.Desktop;
using Godbert.Versions;
using Godbert.Workspace;

namespace Godbert.Diagnostics;

sealed partial class Checks
{
    static async Task CheckNavigation(Shell w, string scratch, Action<string> log)
    {
        IEnumerable<T> All<T>()
            where T : Control => w.GetVisualDescendants().OfType<T>();
        async Task WaitUntil(Func<bool> condition, string name)
        {
            for (int j = 0; j < 400; j++)
            {
                await Task.Delay(65);
                if (condition())
                {
                    log(name + " OK");
                    return;
                }
            }
            throw new Exception(
                name + " " + string.Join(" ", All<TextBlock>().TakeLast(4).Select(t => t.Text))
            );
        }
        void Click(Button button)
        {
            if (!button.IsEnabled)
                throw new Exception("Disabled: " + ToolTip.GetTip(button));
            button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        }
        void ClickByTooltip(string name) =>
            Click(All<Button>().First(b => ToolTip.GetTip(b) as string == name));
        async Task SaveScreenshot(string name)
        {
            await Task.Delay(450);
            using var image = new RenderTargetBitmap(
                new PixelSize((int)w.Bounds.Width, (int)w.Bounds.Height)
            );
            image.Render(w);
            image.Save(Path.Combine(scratch, name + ".png"), new PngBitmapEncoderOptions());
        }
        async Task MapFilter()
        {
            await WaitUntil(
                () => All<ComboBox>().Any(c => c.SelectedItem is Named<int?>),
                "Map expansion choices"
            );
            var choices = All<ComboBox>().First(c => c.SelectedItem is Named<int?>);
            log("ExVersions " + string.Join(", ", choices.Items.Cast<Named<int?>>()));
            var entries = All<ListBox>().First(l => l.Items.OfType<Named<Xiv.Map>>().Any());
            int count = entries.ItemCount;
            if (w.Data.Partial)
            {
                var ex6 = entries
                    .Items.Cast<Named<Xiv.Map>>()
                    .Where(m =>
                        m.Value.Id.ToString().StartsWith("v7")
                        || m.Value.Id.ToString().StartsWith("q7")
                        || m.Value.TerritoryType?.Bg.ToString().StartsWith("ex6/") == true
                    );
                log("Benchmark EX6 maps: " + string.Join(",", ex6.Select(m => m.Value.Id.ToString())));
            }
            var latest = choices.Items.Cast<Named<int?>>().LastOrDefault(c => c.Value >= 0);
            if (latest == null)
                throw new Exception("No ExVersion");
            choices.SelectedItem = latest;
            if (
                entries.ItemCount == 0
                || entries
                    .Items.Cast<Named<Xiv.Map>>()
                    .Any(m => m.Value.TerritoryType?.ExVersionId.ToString() != latest.Value.ToString())
            )
                throw new Exception("Map expansion mismatch");
            log($"Map filter {latest.Value}: {entries.ItemCount} / {count}");
            var find = All<TextBox>().First(t => t.PlaceholderText == UiText.Maps_IDRegionOrPlace);
            find.Text = "no-such-map-9999999";
            await WaitUntil(() => entries.ItemCount == 0, "Combined map filters");
            find.Text = "";
            choices.SelectedIndex = 0;
            await WaitUntil(() => entries.ItemCount == count, "All maps");
        }
        await WaitUntil(() => All<DataGrid>().Any(g => g.Columns.Count > 2), "Data");
        var layout = VersionStore.Layout(w.Data, "Item");
        if (
            layout.Fingerprint
            != VersionStore.DecodeLayout("Item", VersionStore.EncodeLayout(layout)).Fingerprint
        )
            throw new Exception("Layout round trip");
        var mode = All<ComboBox>().First(c => c.Items.Cast<object>().Contains("All data"));
        mode.SelectedItem = UiText.Data_AllData;
        if (w.Data.Partial)
        {
            await WaitUntil(() => w.ActiveTables?.AddedColumns.Length >= 3, "New Item columns");
            log("New Item columns " + string.Join(",", w.ActiveTables!.AddedColumns));
            var table = All<DataGrid>().Single();
            while (table.Columns.Count < 95)
            {
                int count = table.Columns.Count;
                table.ScrollIntoView(table.ItemsSource!.Cast<object>().First(), table.Columns.Last());
                await WaitUntil(() => table.Columns.Count > count, "More columns");
            }
            table.ScrollIntoView(
                table.ItemsSource!.Cast<object>().First(),
                table.Columns[w.ActiveTables.AddedColumns[0] + 1]
            );
            await SaveScreenshot("bench-columns");
            mode.SelectedItem = UiText.Data_NewSheets;
            await WaitUntil(
                () => All<ListBox>().Any(l => l.ItemCount > 0 && l.ItemCount < 500),
                "New sheets"
            );
            await SaveScreenshot("bench-sheets");
            w.Navigate(PageId.Icons);
            await WaitUntil(() => All<ListBox>().Any(l => l.Items.Contains("783000")), "Benchmark icon sets");
            var modes = All<ComboBox>().First(c => c.Items.Contains("New icons"));
            modes.SelectedItem = UiText.Icons_NewSets;
            await WaitUntil(
                () => All<ListBox>().Any(l => l.ItemCount == 2 && l.Items.Contains("783000")),
                "New icon set"
            );
            await SaveScreenshot("icon-new-sets");
            modes.SelectedItem = UiText.Icons_NewIcons;
            await WaitUntil(
                () => All<ListBox>().Any(l => l.ItemCount > 2 && l.Items.Contains("783000")),
                "Sets with additions"
            );
            foreach (var lang in new[] { Language.English, Language.Japanese, Language.ChineseSimplified })
            {
                var variant = IconHelper.LoadIcon(
                    w.Data.Packs,
                    lang,
                    126001,
                    false,
                    false,
                    128,
                    CancellationToken.None
                );
                if (!variant.Info.Contains("/" + lang.GetCode() + "/"))
                    throw new Exception(variant.Info);
                log(variant.Info);
            }
            w.Navigate(PageId.Maps, sidebar: true);
            await MapFilter();
            return;
        }
        await WaitUntil(
            () => All<DataGrid>().Any(g => g.SelectedItem is GridRow r && r.Key.Row == 500),
            "First difference"
        );
        await WaitUntil(() => All<TextBlock>().Any(t => t.Text == "+47,801"), "Added count");
        await WaitUntil(
            () => All<DataGridRow>().Any(r => r.DataContext is GridRow row && row.Key.Row == 500),
            "Scrolled to row"
        );
        await SaveScreenshot("compare-data");
        var sheets = All<ListBox>().First(l => l.Items.Contains("Item"));
        int before = sheets.ItemCount;
        mode.SelectedItem = UiText.Data_NewRows;
        await WaitUntil(
            () =>
                sheets.ItemCount > 0
                && sheets.ItemCount < before
                && sheets.Items.Contains("Item")
                && All<TextBlock>().Any(t => t.Text == "52,801 rows"),
            "New rows filters only the sheet list"
        );
        mode.SelectedItem = UiText.Data_AllData;
        await WaitUntil(
            () =>
                sheets.ItemCount == before
                && All<DataGridColumnHeader>().Any(h => h.Content as string == "Singular"),
            "All sheets"
        );
        var light = Avalonia.Styling.ThemeVariant.Light;
        if (w.ActualThemeVariant != light)
            ClickByTooltip(UiText.Shell_SwitchToLightTheme);
        await WaitUntil(() => w.ActualThemeVariant == light, "Light theme");
        var star = All<Button>()
            .First(b =>
                ToolTip.GetTip(b) as string == UiText.Data_StarSheet && b.DataContext as string == "Item"
            );
        if (sheets.Items.Cast<string>().SkipWhile(n => !n.Contains('/')).Any(n => !n.Contains('/')))
            throw new Exception("Folder ordering");
        Click(star);
        if (sheets.Items[0] as string != "Item")
            throw new Exception("Sheet star ordering");
        ClickByTooltip(UiText.Data_ShowStarredSheets);
        await WaitUntil(() => sheets.ItemCount == 1 && sheets.Items.Contains("Item"), "Star filter");
        await SaveScreenshot("light-data");
        ClickByTooltip(UiText.Data_RemoveStar);
        await WaitUntil(() => sheets.ItemCount == 0, "Unstar");
        ClickByTooltip(UiText.Data_ShowAllSheets);
        ClickByTooltip(UiText.Shell_SwitchToDarkTheme);
        await WaitUntil(() => w.ActualThemeVariant != light, "Dark theme");
        var mouse = new Pointer(25, PointerType.Mouse, true);
        async Task Press(
            string title,
            KeyModifiers modifiers = KeyModifiers.None,
            bool right = false,
            int delay = 15
        )
        {
            var h = All<DataGridColumnHeader>().First(h => h.Content as string == title);
            var point = h.TranslatePoint(new Point(22, 12), w)!.Value;
            h.RaiseEvent(
                new PointerPressedEventArgs(
                    h,
                    mouse,
                    w,
                    point,
                    1,
                    new PointerPointProperties(
                        right ? RawInputModifiers.RightMouseButton : RawInputModifiers.LeftMouseButton,
                        right ? PointerUpdateKind.RightButtonPressed : PointerUpdateKind.LeftButtonPressed
                    ),
                    modifiers,
                    1
                )
            );
            await Task.Delay(delay);
            h.RaiseEvent(
                new PointerReleasedEventArgs(
                    h,
                    mouse,
                    w,
                    point,
                    2,
                    new PointerPointProperties(),
                    modifiers,
                    right ? MouseButton.Right : MouseButton.Left
                )
            );
        }
        int Marked() => All<DataGridColumnHeader>().Count(h => h.Background == NavActive);
        await Press("Singular");
        await Press("Adjective", KeyModifiers.Control);
        await WaitUntil(() => Marked() == 2, "Ctrl selection");
        await Press("Plural", delay: 550);
        await WaitUntil(() => Marked() == 3, "Hold selection");
        await Press("PossessivePronoun");
        await Press("Singular", KeyModifiers.Shift);
        await WaitUntil(() => Marked() == 4, "Shift selection");
        await Press("Singular", right: true);
        await WaitUntil(
            () => All<DataGridColumnHeader>().Any(h => h.ContextMenu?.IsOpen == true),
            "Header menu"
        );
        await SaveScreenshot("selected-columns");
        var menu = All<DataGridColumnHeader>().First(h => h.ContextMenu?.IsOpen == true).ContextMenu!;
        var hide = (MenuItem)menu.Items[0]!;
        hide.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
        menu.Close();
        await WaitUntil(
            () =>
                All<DataGrid>()
                    .Any(g => g.Columns.Count > 1 && g.Columns[1].Header as string == "StartsWithVowel"),
            "Hide selected"
        );
        await Press("StartsWithVowel", right: true);
        menu = All<DataGridColumnHeader>().First(h => h.ContextMenu?.IsOpen == true).ContextMenu!;
        ((MenuItem)menu.Items[1]!).RaiseEvent(
            new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent)
        );
        menu.Close();
        await WaitUntil(
            () =>
                All<DataGrid>().Any(g => g.Columns.Count > 1 && g.Columns[1].Header as string == "Singular"),
            "Restore columns"
        );
        var grid = All<DataGrid>().First();
        grid.ScrollIntoView(grid.ItemsSource!.Cast<GridRow>().ElementAt(497), grid.Columns[0]);
        await WaitUntil(
            () => All<Grid>().Any(g => g.Tag is CellPoint p && p == new CellPoint(497, 0)),
            "Drag start visible"
        );
        Grid CellAt(int row, int column) =>
            All<Grid>().First(g => g.Tag is CellPoint p && p == new CellPoint(row, column));
        var a = CellAt(497, 0);
        var z = CellAt(499, 3);
        var begin = a.TranslatePoint(new Point(12, 12), w)!.Value;
        var finish = z.TranslatePoint(new Point(12, 12), w)!.Value;
        var held = new PointerPointProperties(
            RawInputModifiers.LeftMouseButton,
            PointerUpdateKind.LeftButtonPressed
        );
        a.RaiseEvent(new PointerPressedEventArgs(a, mouse, w, begin, 1, held, KeyModifiers.None, 1));
        z.RaiseEvent(
            new PointerEventArgs(
                InputElement.PointerMovedEvent,
                z,
                mouse,
                w,
                finish,
                2,
                held,
                KeyModifiers.None
            )
        );
        z.RaiseEvent(
            new PointerReleasedEventArgs(
                z,
                mouse,
                w,
                finish,
                3,
                new PointerPointProperties(),
                KeyModifiers.None,
                MouseButton.Left
            )
        );
        var data = await w.ActiveTables!.SelectedText();
        var lines = data.Split("\r\n");
        if (
            lines.Length != 3
            || lines.Any(line => line.Split('\t').Length != 4)
            || !lines[0].StartsWith("497\t")
        )
            throw new Exception("Selection text: " + data);
        log("Drag and TSV 3x4 OK");
        await SaveScreenshot("grid-area");
        var divider = All<DataGridColumnHeader>().First(h => h.Content as string == "Adjective");
        var line = divider.TranslatePoint(new Point(divider.Bounds.Width - 1, 12), w)!.Value;
        divider.RaiseEvent(
            new PointerPressedEventArgs(divider, mouse, w, line, 5, held, KeyModifiers.None, 2)
        );
        await WaitUntil(() => Math.Abs(grid.Columns[2].ActualWidth - 170) > 1, "Fit to content");
        await Press("Adjective", right: true);
        menu = All<DataGridColumnHeader>().First(h => h.ContextMenu?.IsOpen == true).ContextMenu!;
        ((MenuItem)menu.Items[2]!).RaiseEvent(
            new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent)
        );
        menu.Close();
        await WaitUntil(() => grid.FrozenColumnCount == 3, "Freeze to column");
        var beforeDrag = w.ActiveTables.CaptureView();
        var edge = grid.TranslatePoint(new Point(grid.Bounds.Width + 2, grid.Bounds.Height + 2), w)!.Value;
        a.RaiseEvent(new PointerPressedEventArgs(a, mouse, w, begin, 6, held, KeyModifiers.None, 1));
        grid.RaiseEvent(
            new PointerEventArgs(
                InputElement.PointerMovedEvent,
                grid,
                mouse,
                w,
                edge,
                7,
                held,
                KeyModifiers.None
            )
        );
        await WaitUntil(
            () =>
                w.ActiveTables.CaptureView() is { } v
                && v.X > beforeDrag.X
                && v.Y > beforeDrag.Y
                && v.Area?.End.Row > 499,
            "Diagonal edge drag"
        );
        await WaitUntil(
            () =>
                w.ActiveTables.CaptureView() is { } extended
                && extended.RowCount > beforeDrag.RowCount
                && extended.Area?.End.Row >= beforeDrag.RowCount,
            "Drag past loaded rows"
        );
        grid.RaiseEvent(
            new PointerReleasedEventArgs(
                grid,
                mouse,
                w,
                edge,
                8,
                new PointerPointProperties(),
                KeyModifiers.None,
                MouseButton.Left
            )
        );
        grid.Columns[1].Width = new DataGridLength(223);
        var visible = grid.ItemsSource!.Cast<GridRow>().ElementAt(212);
        grid.SelectedItem = visible;
        grid.CurrentColumn = grid.Columns[14];
        grid.ScrollIntoView(visible, grid.Columns[14]);
        await Task.Delay(450);
        var saved = w.ActiveTables!.CaptureView();
        if (saved.X <= 0 || saved.Y <= 0)
            throw new Exception($"Scroll setup {saved}");
        log($"Offsets {saved.X} {saved.Y}");
        w.OpenSheet("Achievement", 7);
        await WaitUntil(
            () => All<DataGrid>().Any(g => g.SelectedItem is GridRow r && r.Key.Row == 7),
            "Jump to Achievement"
        );
        ClickByTooltip(UiText.Shell_BackAltLeft);
        await WaitUntil(
            () =>
                w.ActiveTables?.CaptureView() is { } pos
                && pos.Selected == 212
                && pos.Current == 14
                && Math.Abs(pos.X - saved.X) < 2
                && Math.Abs(pos.Y - saved.Y) < 2,
            "Restore both offsets and cell"
        );
        grid = All<DataGrid>().First();
        if (grid.FrozenColumnCount != 3)
            throw new Exception("Freeze lost");
        await SaveScreenshot("frozen-grid");
        await Press("Singular", right: true);
        menu = All<DataGridColumnHeader>().First(h => h.ContextMenu?.IsOpen == true).ContextMenu!;
        ((MenuItem)menu.Items[3]!).RaiseEvent(
            new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent)
        );
        menu.Close();
        await WaitUntil(() => grid.FrozenColumnCount == 1, "Unfreeze after back");
        if (Math.Abs(grid.Columns[1].ActualWidth - 223) > 1)
            throw new Exception("Column width");
        grid.ScrollIntoView(grid.SelectedItem, grid.Columns[1]);
        await Task.Delay(350);
        var head = All<DataGridColumnHeader>().First(h => h.Content as string == "Singular");
        var eye = head.GetVisualDescendants().OfType<Button>().First();
        Click(eye);
        if (
            grid.Columns[1].Header as string != "Singular"
            || ToolTip.GetTip(eye) as string != UiText.Data_CancelHiding
        )
            throw new Exception("Eye must defer");
        head.RaiseEvent(
            new PointerEventArgs(
                InputElement.PointerExitedEvent,
                head,
                mouse,
                w,
                default,
                1,
                new PointerPointProperties(),
                KeyModifiers.None
            )
        );
        await WaitUntil(
            () => grid.Columns.Count > 1 && grid.Columns[1].Header as string == "Adjective",
            "Hide on pointer exit"
        );
        ClickByTooltip(UiText.Shell_CollapseSidebar);
        ClickByTooltip(UiText.Data_ChooseColumnsToDisplayAndSearch);
        await WaitUntil(() => w.OwnedWindows.Any(), "Column picker");
        var dlg = w.OwnedWindows.Single();
        void DialogButton(string label) =>
            Click(dlg.GetVisualDescendants().OfType<Button>().First(b => b.Content as string == label));
        DialogButton(UiText.Data_ClearVisible);
        await Task.Delay(200);
        Click(
            dlg.GetVisualDescendants()
                .OfType<Button>()
                .First(b => ToolTip.GetTip(b) as string == "Show Singular")
        );
        DialogButton(UiText.Common_Apply);
        await WaitUntil(() => All<DataGrid>().Any(g => g.Columns.Count == 2), "One column");
        await SaveScreenshot("compact-data");
        w.Navigate(PageId.Studio);
        await SaveScreenshot("compact-studio");
        ClickByTooltip(UiText.Shell_BackAltLeft);
        await WaitUntil(
            () => All<DataGrid>().Any(g => g.SelectedItem is GridRow r && r.Key.Row == 212),
            "Back"
        );
        await WaitUntil(
            () =>
                All<DataGrid>()
                    .Any(g => g.Columns.Count == 2 && Math.Abs(g.Columns[1].ActualWidth - 223) < 1),
            "Persisted layout"
        );
        ClickByTooltip(UiText.Shell_ForwardAltRight);
        await WaitUntil(() => w.PageTools.Content != null, "Forward");
        ClickByTooltip(UiText.Shell_ExpandSidebar);
        ClickByTooltip(UiText.Shell_VersionHistory);
        await WaitUntil(() => All<ComboBox>().Count(c => c.SelectedItem is Snapshot) >= 2, "Version header");
        w.Navigate(PageId.Data, "Achievement", 7);
        await WaitUntil(
            () => All<DataGrid>().Any(g => g.SelectedItem is GridRow r && r.Key.Row == 7),
            "New route"
        );
        if (All<Button>().First(b => ToolTip.GetTip(b) as string == UiText.Shell_ForwardAltRight).IsEnabled)
            throw new Exception("Forward history not cleared");
        w.Navigate(PageId.Icons);
        Border[] Tiles() =>
            All<Border>().Where(b => b.Tag is int && b.Classes.Contains("iconTile")).ToArray();
        await WaitUntil(() => Tiles().Length >= 7, "Icon tiles");
        var tiles = Tiles();
        void TileClick(int index, KeyModifiers modifiers)
        {
            var tile = tiles[index];
            tile.RaiseEvent(new PointerPressedEventArgs(tile, mouse, w, default, 9, held, modifiers, 1));
        }
        TileClick(0, KeyModifiers.None);
        TileClick(2, KeyModifiers.Control);
        TileClick(5, KeyModifiers.Shift | KeyModifiers.Control);
        if (tiles.Count(t => t.Background == NavActive) != 5)
            throw new Exception("Add icon range");
        TileClick(4, KeyModifiers.Shift);
        if (tiles.Count(t => t.Background == NavActive) != 3)
            throw new Exception("Replace icon range");
        TileClick(3, KeyModifiers.Control);
        if (tiles.Count(t => t.Background == NavActive) != 2)
            throw new Exception("Toggle icon");
        log("Icon selection OK");
        await WaitUntil(
            () => All<Button>().Any(b => b.Content as string == UiText.Icons_CopyImage && b.IsEnabled),
            "Copy preview available"
        );
        var image = tiles[2].GetVisualDescendants().OfType<Image>().First();
        void DoubleTap(KeyModifiers modifiers) =>
            tiles[2]
                .RaiseEvent(
                    new TappedEventArgs(
                        InputElement.DoubleTappedEvent,
                        new PointerEventArgs(
                            InputElement.PointerPressedEvent,
                            image,
                            mouse,
                            w,
                            default,
                            10,
                            held,
                            modifiers
                        )
                    )
                );
        DoubleTap(KeyModifiers.Control);
        if (w.OwnedWindows.Any())
            throw new Exception("Modifier preview");
        DoubleTap(KeyModifiers.None);
        await WaitUntil(
            () => w.OwnedWindows.Any(x => x.Title == "Icon " + tiles[2].Tag),
            "Icon page preview"
        );
        var popup = w.OwnedWindows.Single();
        var nextIcon = popup
            .GetVisualDescendants()
            .OfType<Button>()
            .Single(b => ToolTip.GetTip(b) as string == UiText.Icons_NextIcon);
        Click(nextIcon);
        await WaitUntil(() => popup.Title == "Icon " + tiles[3].Tag, "Preview next");
        await WaitUntil(
            () =>
                popup
                    .GetVisualDescendants()
                    .OfType<PictureViewport>()
                    .Any(v => v.Children.OfType<Image>().Single().Source != null),
            "Image loaded"
        );
        var viewport = popup.GetVisualDescendants().OfType<PictureViewport>().Single();
        var small = viewport.Children.OfType<Image>().Single();
        if (
            viewport.Zoom != 1
            || Math.Abs(small.Width * popup.RenderScaling - ((Bitmap)small.Source!).PixelSize.Width) > .1
        )
            throw new Exception("Initial zoom should use native pixels");
        popup.Width = 712;
        popup.Height = 563;
        await WaitUntil(
            () =>
                Math.Abs(w.Preferences.IconWindowWidth - 712) < 1
                && Math.Abs(w.Preferences.IconWindowHeight - 563) < 1,
            "Remember preview size"
        );
        popup.GetVisualDescendants().OfType<Slider>().Single().Value = 175;
        await WaitUntil(
            () => popup.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == "175%"),
            "Zoom"
        );
        var frame = popup
            .GetVisualDescendants()
            .OfType<Canvas>()
            .Single(c => c.Children.OfType<Image>().Any());
        var preview = frame.Children.OfType<Image>().Single();
        var center = frame
            .TranslatePoint(new Point(frame.Bounds.Width / 2, frame.Bounds.Height / 2), popup)!
            .Value;
        frame.RaiseEvent(
            new PointerWheelEventArgs(
                frame,
                mouse,
                popup,
                center,
                11,
                new PointerPointProperties(),
                KeyModifiers.None,
                new Vector(0, 1)
            )
        );
        if (popup.GetVisualDescendants().OfType<Slider>().Single().Value != 218.75)
            throw new Exception("Wheel zoom");
        var left = Canvas.GetLeft(preview);
        frame.RaiseEvent(
            new PointerPressedEventArgs(frame, mouse, popup, center, 12, held, KeyModifiers.None, 1)
        );
        frame.RaiseEvent(
            new PointerEventArgs(
                InputElement.PointerMovedEvent,
                frame,
                mouse,
                popup,
                center + new Vector(23, 14),
                13,
                held,
                KeyModifiers.None
            )
        );
        frame.RaiseEvent(
            new PointerReleasedEventArgs(
                frame,
                mouse,
                popup,
                center,
                14,
                new PointerPointProperties(),
                KeyModifiers.None,
                MouseButton.Left
            )
        );
        if (Math.Abs(Canvas.GetLeft(preview) - left - 23) > 0.01)
            throw new Exception("Pan");
        foreach (var key in new[] { Key.Left, Key.Right })
        {
            popup.RaiseEvent(
                new Avalonia.Input.KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key }
            );
            await WaitUntil(
                () => popup.Title == "Icon " + tiles[key == Key.Left ? 2 : 3].Tag && preview.Source != null,
                "Preview " + key
            );
        }
        popup.Close();
        if (w.Preferences.Remark("1") != "Crafting & Gathering Action")
            throw new Exception("Remarks not imported");
        var sets = All<ListBox>().First(l => l.Items.Contains("001000"));
        sets.SelectedItem = "001000";
        await WaitUntil(() => Tiles().Length > 5, "First set");
        await SaveScreenshot("icon-sets");
        if (sets.GetVisualDescendants().OfType<ListBoxItem>().Any(item => item.Bounds.Height != 46))
            throw new Exception("Set height");
        var normalOnly = w
            .Data.Packs.InstalledVariants(SaintCoinach.IO.PackIdentifier.Get(IconHelper.PathFor(1)))
            .SelectMany(pack => IconHelper.ScanPaths(pack, new[] { "" }, CancellationToken.None))
            .GroupBy(x => x.Id)
            .First(g => g.Count() == 1 && g.First().Path == IconHelper.PathFor(g.Key))
            .Key;
        var fallback = IconHelper.LoadIcon(
            w.Data.Packs,
            Language.None,
            normalOnly,
            true,
            false,
            0,
            CancellationToken.None,
            out bool loadedHigh
        );
        if (loadedHigh || !fallback.Info.StartsWith(IconHelper.PathFor(normalOnly)))
            throw new Exception("HR1 fallback");
        log("HR1 fallback OK " + fallback.Info);
        var checkLocalized = All<CheckBox>().First(c => c.Content as string == UiText.Icons_LocalizedOnly);
        checkLocalized.IsChecked = true;
        await WaitUntil(
            () => !sets.Items.Contains("001000") && sets.Items.Contains("120000"),
            "Localized sets"
        );
        sets.SelectedItem = "120000";
        await WaitUntil(() => Tiles().Any(b => b.Tag as int? == 120001), "Chinese icon");
        var tex = IconHelper.LoadIcon(
            w.Data.Packs,
            Language.ChineseSimplified,
            120001,
            true,
            false,
            120,
            CancellationToken.None
        );
        if (!tex.Info.Contains("/chs/"))
            throw new Exception(tex.Info);
        log(tex.Info);
        var banner = Tiles().First(t => t.Tag as int? == 120001);
        banner.RaiseEvent(
            new TappedEventArgs(
                InputElement.DoubleTappedEvent,
                new PointerEventArgs(
                    InputElement.PointerPressedEvent,
                    banner,
                    mouse,
                    w,
                    default,
                    15,
                    held,
                    KeyModifiers.None
                )
            )
        );
        await WaitUntil(() => w.OwnedWindows.Any(x => x.Title == "Icon 120001"), "Banner preview");
        var large = w.OwnedWindows.Single();
        large.GetVisualDescendants().OfType<CheckBox>().Single().IsChecked = true;
        var canvas = large.GetVisualDescendants().OfType<PictureViewport>().Single();
        var wide = canvas.Children.OfType<Image>().Single();
        await WaitUntil(
            () =>
                wide.Source is Bitmap bmp
                && bmp.PixelSize.Width == 2560
                && canvas.Zoom < 1
                && Math.Abs(wide.Width - canvas.Bounds.Width) < 1,
            "HR1 scaled to window"
        );
        if (
            Math.Abs(large.Width - 712) > 1
            || Math.Abs(large.Height - 563) > 1
            || !large
                .GetVisualDescendants()
                .OfType<Button>()
                .Any(b => b.Content as string == UiText.Icons_CopyImage && b.IsEnabled)
        )
            throw new Exception("Preview size / clipboard control");
        large.Close();
        var viewer = All<ItemsControl>()
            .First(c => c.Classes.Contains("icons"))
            .GetVisualDescendants()
            .OfType<ScrollViewer>()
            .First();
        viewer.Offset = new Vector(0, 550);
        await Task.Delay(300);
        double y = viewer.Offset.Y;
        if (y < 50)
            throw new Exception("Cannot scroll icons");
        var iconsView = w.Host.Content;
        w.Navigate(PageId.Maps, sidebar: true);
        await WaitUntil(
            () => All<PictureViewport>().Any(v => v.Children.OfType<Image>().Single().Source != null),
            "Map image"
        );
        var mapFrame = All<PictureViewport>().Single();
        double scale = mapFrame.Zoom;
        mapFrame.RaiseEvent(
            new PointerWheelEventArgs(
                mapFrame,
                mouse,
                w,
                default,
                20,
                new PointerPointProperties(),
                KeyModifiers.None,
                new Vector(0, 1)
            )
        );
        if (mapFrame.Zoom <= scale)
            throw new Exception("Map wheel zoom");
        await MapFilter();
        w.Navigate(PageId.Icons, sidebar: true);
        await Task.Delay(400);
        log($"Icon offset {y} -> {viewer.Offset.Y}");
        if (
            w.Host.Content != iconsView
            || sets.SelectedItem as string != "120000"
            || Math.Abs(viewer.Offset.Y - y) > 1
        )
            throw new Exception("Icon restore");
        await SaveScreenshot("icon-restored");
        log("Icons sidebar restore OK");
        var views = new Dictionary<int, object?>();
        foreach (int page in new[] { 2, 3, 0, 4, 1 })
        {
            w.Navigate((PageId)page, sidebar: true);
            await Task.Delay(300);
            views[page] = w.Host.Content;
            if (page == 0 && w.ActiveTables?.Location.Item1 != "Achievement")
                throw new Exception("Lost table");
        }
        foreach (int page in new[] { 2, 3, 0, 4, 1 })
        {
            w.Navigate((PageId)page, sidebar: true);
            await Task.Delay(180);
            if (views[page] == null || views[page] != w.Host.Content)
                throw new Exception("Lost sidebar page " + page);
        }
        log("Five sidebar pages restored OK");
        sets.ScrollIntoView("120000");
        await Task.Delay(150);
        var setStar = sets.GetVisualDescendants()
            .OfType<Button>()
            .First(b => b.DataContext as string == "120000");
        Click(setStar);
        if (sets.Items[0] as string != "120000")
            throw new Exception("Set star ordering");
        ClickByTooltip(UiText.Icons_ShowStarredSets);
        await WaitUntil(() => sets.ItemCount == 2 && sets.Items.Contains("120000"), "Starred set filter");
        if (!Settings.Load().StarredIconSets.Contains("120000"))
            throw new Exception("Star not persisted");
        var setRow = sets.GetVisualDescendants()
            .OfType<Border>()
            .First(b => b.DataContext as string == "120000" && b.ContextMenu != null);
        if (setRow.ContextMenu!.Items.Count != 5)
            throw new Exception("Set export commands");
        var scoped = w.ActiveIcons!.CatalogIds(Language.ChineseSimplified, false, "120000");
        var everything = w.ActiveIcons.CatalogIds(Language.ChineseSimplified, false, "All sets");
        if (
            !scoped.Contains(120001)
            || !everything.Contains(2565)
            || !everything.Where(i => i / 1000 == 120).SequenceEqual(scoped)
        )
            throw new Exception("Export scope");
        log($"Export scope OK {scoped.Length} / {everything.Length}");
        ((MenuItem)setRow.ContextMenu!.Items[0]!).RaiseEvent(
            new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent)
        );
        await WaitUntil(() => w.OwnedWindows.Count > 0, "Remark dialog");
        var editor = w.OwnedWindows.Single();
        editor.GetVisualDescendants().OfType<TextBox>().Single().Text = "My remark";
        Click(
            editor
                .GetVisualDescendants()
                .OfType<Button>()
                .First(b => b.Content as string == UiText.Common_Save)
        );
        await WaitUntil(
            () => Settings.Load().Notes.GetValueOrDefault("120") == "My remark",
            "Remark override"
        );
        w.Width = 2600;
        await WaitUntil(
            () =>
                Tiles().FirstOrDefault()?.Parent is Grid row
                && row.ColumnDefinitions.Count > 16
                && row.Children.Count == row.ColumnDefinitions.Count
                && row.Bounds.Width > 1600,
            "Wide icon grid"
        );
        await SaveScreenshot("icons-wide");
        var splits = All<GridSplitter>()
            .Where(s => s.IsVisible && s.Parent is Grid g && g.ColumnDefinitions.Count == 5)
            .ToArray();
        if (splits.Length != 2)
            throw new Exception("Icon splitters");
        foreach (var split in splits)
        {
            var origin = split.TranslatePoint(new Point(3, 45), w)!.Value;
            var dest = origin + new Vector(Grid.GetColumn(split) == 1 ? 34 : -34, 0);
            split.RaiseEvent(
                new PointerPressedEventArgs(split, mouse, w, origin, 22, held, KeyModifiers.None, 1)
            );
            split.RaiseEvent(
                new PointerEventArgs(
                    InputElement.PointerMovedEvent,
                    split,
                    mouse,
                    w,
                    dest,
                    23,
                    held,
                    KeyModifiers.None
                )
            );
            await Task.Delay(120);
            split.RaiseEvent(
                new PointerReleasedEventArgs(
                    split,
                    mouse,
                    w,
                    dest,
                    24,
                    new PointerPointProperties(),
                    KeyModifiers.None,
                    MouseButton.Left
                )
            );
        }
        var widths = Settings.Load();
        log($"Icon widths {widths.IconSetsWidth} / {widths.IconPreviewWidth}");
        if (widths.IconSetsWidth <= 230 || widths.IconPreviewWidth <= 300)
            throw new Exception("Resize icon sides");
    }
}
