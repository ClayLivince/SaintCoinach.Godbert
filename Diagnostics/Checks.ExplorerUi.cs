using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Godbert.Desktop;
using Godbert.Explorer;
using Godbert.Studio.Animation;
using Godbert.Workspace;

namespace Godbert.Diagnostics;

sealed partial class Checks
{
    async Task CheckExplorerUi()
    {
        var window = new Shell(null, settings, true)
        {
            Width = 1450,
            Height = 900,
            ShowActivated = false,
            ShowInTaskbar = false,
            Position = new PixelPoint(-30000, -30000),
        };
        window.Show();
        try
        {
            await window.Connect(
                PageId.Explorer,
                root,
                Language.ChineseSimplified,
                Environment.GetCommandLineArgs().Last()
            );
            foreach (var name in new[] { "dtr", "inventory", "character", "actionbar", "talk", "journal" })
            {
                if (!window.Data.Packs.TryGetFile($"ui/uld/{name}.uld", out var entry))
                    continue;
                var bytes = entry.GetData();
                var scene = UldLayout.Build(
                    UldFile.Read(bytes),
                    UldPage.Read(bytes),
                    window.Data.Packs,
                    window.Data.GameData,
                    token
                );
                Log(
                    $"{name} {scene.Elements.Length} elements, {scene.Elements.Count(e => e.Image != null)} images, {scene.MissingTextures.Length} unavailable"
                );
                if (name == "inventory")
                    Require(
                        scene.Elements.Any(e =>
                            e.Image != null
                            && e.Path.Contains("#", StringComparison.Ordinal)
                            && e.Node.Payload is UldNineGrid
                        ),
                        "ULD composition"
                    );
            }
            var file = window.Data.Packs.GetFile("exd/item.exh");
            var index = file.Index;
            var asset = new Asset(
                file.Pack,
                (index as SC.IndexFile)?.DirectoryKey,
                index.FileKey,
                "~12345678/12345678.bin",
                index.Offset,
                index.DatFile
            );
            Require(asset.MatchesPath(".exh") && asset.DisplayPath == "~12345678/12345678.exh", "EXH header");
            Require(
                asset.Path.EndsWith(".bin") && !(asset with { Path = "real.bin" }).HasPlaceholder,
                "Keep original names"
            );
            Require(
                AssetFormat.InferExtension("SGB1"u8) == ".sgb" && AssetFormat.InferExtension("??"u8) == null,
                "Scene and unknown headers"
            );
            var files = Enumerable
                .Range(0, 1024)
                .Select(i => asset with { Path = $"folder/{i:D4}.exh" })
                .ToArray();
            var folder = Part.Folders(files, 0, files.Length, 0).Single();
            Require(
                folder.Children!().Count(part => part.File != null) == files.Length,
                "Ungrouped directory"
            );
            var sample = new[]
            {
                asset with
                {
                    Path = "a/z.tex",
                },
                asset with
                {
                    Path = "b/a.tex",
                },
                asset with
                {
                    Path = "c/m.exh",
                },
            };
            Require(FileListing.Sort(sample, FileOrder.Ascending).First() == sample[1], "Ascending names");
            Require(FileListing.Sort(sample, FileOrder.Descending).First() == sample[0], "Descending names");
            Require(FileListing.Sort(sample, FileOrder.Type).First() == sample[2], "Extension order");
            var types = FileListing.Groups(sample, FileGrouping.Type, FileOrder.Descending);
            Require(
                types.Length == 2
                    && types[1].Range?.Count == 2
                    && types[1].Children!().First().File == sample[0],
                "Type groups"
            );
            Log("Header inference and 1024 file directory OK");

            var controls = window.Host.GetVisualDescendants();
            void Choose(string hint, string label)
            {
                var button = controls
                    .OfType<Button>()
                    .Single(button => ToolTip.GetTip(button) as string == hint);
                var menu = (MenuFlyout)button.Flyout!;
                menu.Items.OfType<MenuItem>()
                    .Single(item => item.Header as string == label)
                    .RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            }
            Choose(UiText.Explorer_Grouping, UiText.Explorer_ByFolder);
            var tree = controls.OfType<Outline>().First();
            for (
                int attempt = 0;
                attempt < 150 && !tree.GetVisualDescendants().OfType<ListBoxItem>().Any();
                attempt++
            )
                await Task.Delay(100);
            var row = tree.GetVisualDescendants().OfType<ListBoxItem>().First();
            Log($"Row height {row.Bounds.Height}");
            Require(row.Bounds.Height is > 0 and <= 27, "Compact file rows");
            var tools = controls
                .OfType<Button>()
                .Single(button => ToolTip.GetTip(button) as string == UiText.Explorer_Tools);
            var menu = (MenuFlyout)tools.Flyout!;
            var search = menu
                .Items.OfType<MenuItem>()
                .Single(item => item.Header as string == UiText.Explorer_SearchFileContents);
            search.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            await Task.Delay(200);
            var dialog = window.OwnedWindows.Single(child =>
                child.Title == UiText.Explorer_SearchFileContents
            );
            var fields = dialog.GetVisualDescendants();
            var find = fields
                .OfType<Button>()
                .Single(button => button.Content as string == UiText.Explorer_Find);
            find.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(dialog.IsVisible, "Empty search must stay in dialog");
            var encoding = fields.OfType<ComboBox>().Single();
            encoding.SelectedIndex = 1;
            var input = fields
                .OfType<TextBox>()
                .Single(box => box.PlaceholderText == UiText.Explorer_ExactTextOrHexBytesInMatching);
            input.Text = "F";
            find.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(dialog.IsVisible, "Invalid hex must stay in dialog");
            var path = controls
                .OfType<TextBox>()
                .Single(box => box.PlaceholderText == UiText.Explorer_SearchPathOrPasteAGamePath);
            var list = controls.OfType<ListBox>().Single(box => box.ItemsSource is Asset[]);
            var target = ((Asset[])list.ItemsSource!).Single(entry =>
                entry.Key == index.FileKey && entry.Offset == index.Offset
            );
            path.Text = target.HasPlaceholder ? target.Key.ToString("x8") : target.Path;
            input.Text = "45 58 48 46";
            find.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(!dialog.IsVisible, "Valid hex closes search dialog");
            for (int attempt = 0; attempt < 100 && list.ItemCount != 1; attempt++)
                await Task.Delay(50);
            Require(
                list.ItemCount == 1 && list.Items[0] is Asset hit && hit.Key == index.FileKey,
                "EXH content scan"
            );
            Choose(UiText.Explorer_Grouping, UiText.Explorer_ByType);
            for (int attempt = 0; attempt < 100 && tree.ItemCount == 0; attempt++)
                await Task.Delay(50);
            Require(
                tree.ItemCount == 1
                    && tree.Items[0]!.ToString()!.StartsWith(".exh", StringComparison.OrdinalIgnoreCase),
                "EXH type group"
            );
            tree.ToggleRow(0);
            tree.SelectedIndex = 1;
            var previousRows = tree.ItemsSource;
            Choose(UiText.Explorer_Sort, UiText.Explorer_Descending);
            for (int attempt = 0; attempt < 100 && previousRows == tree.ItemsSource; attempt++)
                await Task.Delay(50);
            Require(
                previousRows != tree.ItemsSource
                    && tree.ItemCount == 2
                    && tree.Current?.File?.Key == index.FileKey,
                "Preserved expanded group"
            );
            Choose(UiText.Explorer_Grouping, UiText.Explorer_Ungrouped);
            Require(list.IsVisible && !tree.IsVisible, "Flat mode");
            Log("Tools content dialog, sorting and grouping OK");
            async Task<T> OpenPreview<T>(string gamePath)
                where T : Control
            {
                path.Text = gamePath;
                controls
                    .OfType<Button>()
                    .Single(button => ToolTip.GetTip(button) as string == UiText.Explorer_OpenPath)
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                for (int attempt = 0; attempt < 150; attempt++)
                {
                    await Task.Delay(50);
                    if (controls.OfType<T>().FirstOrDefault() is { } result && result.Bounds.Width > 0)
                        return result;
                }
                throw new InvalidOperationException(gamePath);
            }
            var mouse = new Pointer(99, PointerType.Mouse, true);
            var held = new PointerPointProperties(
                RawInputModifiers.LeftMouseButton,
                PointerUpdateKind.LeftButtonPressed
            );
            void CheckPanAndZoom(UldSurface canvas)
            {
                var anchor = canvas.TranslatePoint(new Point(100, 100), window)!.Value;
                canvas.RaiseEvent(
                    new PointerWheelEventArgs(
                        canvas,
                        mouse,
                        window,
                        anchor,
                        1,
                        new PointerPointProperties(),
                        KeyModifiers.None,
                        new Vector(0, 1)
                    )
                );
                Require(canvas.Zoom == 1.5 && Canvas.GetLeft(canvas) == -50, "Zoom at mouse");
                canvas.RaiseEvent(
                    new PointerPressedEventArgs(canvas, mouse, window, anchor, 2, held, KeyModifiers.None, 1)
                );
                var end = anchor + new Vector(60, 75);
                canvas.RaiseEvent(
                    new PointerEventArgs(
                        InputElement.PointerMovedEvent,
                        canvas,
                        mouse,
                        window,
                        end,
                        3,
                        held,
                        KeyModifiers.None
                    )
                );
                canvas.RaiseEvent(
                    new PointerReleasedEventArgs(
                        canvas,
                        mouse,
                        window,
                        end,
                        4,
                        new PointerPointProperties(),
                        KeyModifiers.None,
                        MouseButton.Left
                    )
                );
                Require(Canvas.GetLeft(canvas) == 10 && Canvas.GetTop(canvas) == 25, "Pan preview");
            }
            var layout = await OpenPreview<UldLayoutView>("ui/uld/inventory.uld");
            var selection = layout.GetVisualDescendants().OfType<ComboBox>().First();
            var elements = selection.Items.OfType<UldElement>().ToArray();
            var grid = elements
                .Where(element => element.Node.Payload is UldNineGrid)
                .MaxBy(element => element.Size.X * element.Size.Y)!;
            using (var bitmap = layout.RenderElement(grid))
            {
                bitmap.Save(Path.Combine(scratch, "component.png"), new PngBitmapEncoderOptions());
                Require(bitmap.PixelSize.Width > 1 && bitmap.PixelSize.Height > 1, "Grid export");
            }
            using (var screenshot = new RenderTargetBitmap(PixelSize.FromSize(layout.Bounds.Size, 1)))
            {
                screenshot.Render(layout);
                screenshot.Save(Path.Combine(scratch, "layout.png"), new PngBitmapEncoderOptions());
            }
            selection.SelectedItem = grid;
            var layoutSurface = layout.GetVisualDescendants().OfType<UldSurface>().Single();
            CheckPanAndZoom(layoutSurface);
            Require(ReferenceEquals(selection.SelectedItem, grid), "Drag keeps the selected component");
            window.UpdateLayout();
            var margin = layoutSurface.TranslatePoint(new Point(45, 7), window)!.Value;
            layoutSurface.RaiseEvent(
                new PointerPressedEventArgs(
                    layoutSurface,
                    mouse,
                    window,
                    margin,
                    5,
                    held,
                    KeyModifiers.None,
                    1
                )
            );
            layoutSurface.RaiseEvent(
                new PointerReleasedEventArgs(
                    layoutSurface,
                    mouse,
                    window,
                    margin,
                    6,
                    new PointerPointProperties(),
                    KeyModifiers.None,
                    MouseButton.Left
                )
            );
            Require(
                selection.SelectedItem == null,
                "Click in the layout margin clears selection after pan and zoom"
            );
            var layoutResolution = layout
                .GetVisualDescendants()
                .OfType<CheckBox>()
                .Single(box => Equals(box.Content, UiText.Icons_Hr1));
            selection.SelectedItem = grid;
            layoutResolution.IsChecked = true;
            using (var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15)))
            {
                while (ReferenceEquals(selection.Items[0], elements[0]))
                    await Task.Delay(50, deadline.Token);
            }
            var highResolutionElements = selection.Items.OfType<UldElement>().ToArray();
            Require(
                elements
                    .Select(element => (element.Path, element.Size, element.Transform))
                    .SequenceEqual(
                        highResolutionElements.Select(element =>
                            (element.Path, element.Size, element.Transform)
                        )
                    ),
                "HR1 changed layout geometry"
            );
            Require((selection.SelectedItem as UldElement)?.Path == grid.Path, "HR1 lost selected element");
            Log("ULD layout pan, zoom, selection, HR1 geometry and component PNG OK");
            var previewTabs = layout.GetVisualAncestors().OfType<TabControl>().First();
            previewTabs.SelectedItem = previewTabs
                .Items.OfType<TabItem>()
                .Single(tab => tab.Header as string == UiText.Explorer_Atlas);
            for (int attempt = 0; attempt < 100 && !controls.OfType<UldCanvas>().Any(); attempt++)
                await Task.Delay(50);
            var atlasResolution = controls
                .OfType<UldAtlas>()
                .Single()
                .GetVisualDescendants()
                .OfType<CheckBox>()
                .Single(box => Equals(box.Content, UiText.Icons_Hr1));
            Require(atlasResolution.IsChecked == true, "Atlas did not follow layout resolution");
            var uldCanvas = controls.OfType<UldCanvas>().Single();
            var point = uldCanvas.TranslatePoint(new Point(50, 50), window)!.Value;
            uldCanvas.RaiseEvent(
                new PointerWheelEventArgs(
                    uldCanvas,
                    new Pointer(98, PointerType.Mouse, true),
                    window,
                    point,
                    1,
                    new PointerPointProperties(),
                    KeyModifiers.None,
                    new Vector(0, -1)
                )
            );
            Require(uldCanvas.Zoom == 0.75, "ULD zoom out");
            atlasResolution.IsChecked = false;
            Require(layoutResolution.IsChecked == false, "Layout did not follow atlas resolution");
            Log("ULD atlas wheel and shared resolution OK");
            var atlas = await OpenPreview<UldAtlas>("common/font/axis_14.fdt");
            Require(
                !atlas
                    .GetVisualDescendants()
                    .OfType<CheckBox>()
                    .Any(box => Equals(box.Content, UiText.Icons_Hr1)),
                "ULD texture selector appeared on a font atlas"
            );
            var background = atlas
                .GetVisualDescendants()
                .OfType<ComboBox>()
                .Single(combo => ToolTip.GetTip(combo) as string == UiText.Studio_BackgroundColor);
            Require(background.SelectedItem as string == UiText.Studio_Black, "Glyph contrast");
            background.SelectedIndex = 1;
            for (
                int attempt = 0;
                attempt < 100 && !atlas.GetVisualDescendants().OfType<UldCanvas>().Any();
                attempt++
            )
                await Task.Delay(50);
            var canvas = atlas.GetVisualDescendants().OfType<UldCanvas>().Single();
            CheckPanAndZoom(canvas);
            var slice = canvas.Slices.First();
            Require(
                canvas.FindSliceAt(new Point((slice.X + 0.5) * canvas.Zoom, (slice.Y + 0.5) * canvas.Zoom))
                    == slice,
                "Zoomed slice"
            );
            await Task.Delay(60);
            var glyphPosition = canvas
                .TranslatePoint(
                    new Point((slice.X + 0.5) * canvas.Zoom, (slice.Y + 0.5) * canvas.Zoom),
                    window
                )!
                .Value;
            canvas.RaiseEvent(
                new TappedEventArgs(
                    InputElement.DoubleTappedEvent,
                    new PointerEventArgs(
                        InputElement.PointerPressedEvent,
                        canvas,
                        mouse,
                        window,
                        glyphPosition,
                        5,
                        held,
                        KeyModifiers.None
                    )
                )
            );
            var enlarged = window.OwnedWindows.Single();
            enlarged.Close();
            Log("Glyph background, pan, wheel, slice hit test and double-click OK");
            var track = await OpenPreview<AudioTrackRow>("sound/voice/vo_line/8201003_ja.scd");
            Require(
                track.GetVisualDescendants().OfType<Slider>().Any()
                    && track
                        .GetVisualDescendants()
                        .OfType<Button>()
                        .Count(button => ToolTip.GetTip(button) is string) == 3,
                "SCD controls"
            );
            Log("SCD row OK");
            const string cutscenePath = "cut/ffxiv/manfst/manfst00000/manfst00000.cutb";
            if (window.Data.Packs.FileExists(cutscenePath))
            {
                var playback = await OpenPreview<CutscenePlayback>(cutscenePath);
                var toggle = playback
                    .GetVisualDescendants()
                    .OfType<Button>()
                    .Single(button => ToolTip.GetTip(button) as string == UiText.Common_Play);
                void Space(Control source)
                {
                    source.RaiseEvent(
                        new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Space }
                    );
                    source.RaiseEvent(
                        new KeyEventArgs { RoutedEvent = InputElement.KeyUpEvent, Key = Key.Space }
                    );
                }
                Space(path);
                Require(ToolTip.GetTip(toggle) as string == UiText.Common_Play, "Space in search");
                Space(window);
                Require(ToolTip.GetTip(toggle) as string == UiText.Common_Pause, "Cutscene space play");
                Space(window);
                Require(ToolTip.GetTip(toggle) as string == UiText.Common_Play, "Cutscene space pause");
                Log("Cutscene space toggle and search field exclusion OK");
            }
            if (OperatingSystem.IsWindows())
            {
                var silence = WaveAudio.WrapPcm16(new byte[96000], 1, 24000);
                var player = new AudioTrackRow(window, "silent", () => silence, null, _ => { });
                var testWindow = new Window
                {
                    Content = player,
                    Width = 500,
                    Height = 100,
                    ShowActivated = false,
                    ShowInTaskbar = false,
                    Position = new PixelPoint(-30000, -30000),
                };
                testWindow.Show();
                try
                {
                    await Task.Delay(100);
                    var progress = player.GetVisualDescendants().OfType<Slider>().Single();
                    void Click(string title) =>
                        player
                            .GetVisualDescendants()
                            .OfType<Button>()
                            .Single(button => ToolTip.GetTip(button) as string == title)
                            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Click(UiText.Common_Play);
                    for (int attempt = 0; attempt < 40 && progress.Value == 0; attempt++)
                        await Task.Delay(50);
                    Require(progress.Value > 0, "Audio did not advance");
                    void PressSpace()
                    {
                        foreach (
                            var keyEvent in new[]
                            {
                                InputElement.KeyDownEvent,
                                InputElement.KeyDownEvent,
                                InputElement.KeyUpEvent,
                            }
                        )
                            progress.RaiseEvent(new KeyEventArgs { RoutedEvent = keyEvent, Key = Key.Space });
                    }
                    PressSpace();
                    var paused = progress.Value;
                    await Task.Delay(100);
                    Require(progress.Value == paused, "Pause");
                    PressSpace();
                    await Task.Delay(150);
                    Require(progress.Value > paused, "Resume");
                    progress.Value = 0.55;
                    await Task.Delay(200);
                    Require(progress.Value > 0.55, "Seek");
                    Click(UiText.Common_Restart);
                    await Task.Delay(150);
                    Require(progress.Value is > 0 and < 0.5, "Restart");
                    Log("Silent playback, pause, resume, seek and restart OK");
                }
                finally
                {
                    testWindow.Close();
                }
            }
        }
        finally
        {
            window.Close();
        }
    }
}
