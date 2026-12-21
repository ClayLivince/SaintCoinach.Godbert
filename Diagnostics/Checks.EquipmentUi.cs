using Avalonia.VisualTree;
using Godbert.Controls;
using Godbert.Desktop;
using Godbert.Studio;
using Godbert.Studio.Rendering;
using Godbert.Studio.Viewport;

namespace Godbert.Diagnostics;

sealed partial class Checks
{
    async Task CheckEquipmentUi()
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
        IEnumerable<T> All<T>()
            where T : Control => w.GetVisualDescendants().OfType<T>();
        async Task Wait(Func<bool> test, string message)
        {
            for (int i = 0; i < 240; i++)
            {
                await Task.Delay(100);
                if (test())
                {
                    Log(message + " OK");
                    return;
                }
            }
            throw new Exception(
                message + " " + string.Join(" ", All<TextBlock>().TakeLast(6).Select(t => t.Text))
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
            await Wait(
                () => All<ListBox>().Any(l => l.ItemsSource is Subject[] s && s.Length > 0),
                "Equipment list"
            );
            var list = All<ListBox>().First(l => l.ItemsSource is Subject[]);
            var wrap = All<WrapPanel>()
                .First(p =>
                    p.Children.OfType<Button>()
                        .Any(b => ToolTip.GetTip(b)?.ToString()?.StartsWith("All equipment") == true)
                );
            var buttons = wrap.Children.OfType<Button>().ToArray();
            Log(
                $"{list.ItemCount} items, {buttons.Length - 1} categories, {buttons.Count(b => b.Content is Image)} embedded images"
            );
            Log(
                string.Join(
                    " ",
                    buttons.Skip(1).Where(b => b.Content is not Image).Select(b => ToolTip.GetTip(b))
                )
            );
            Require(buttons.Count(b => b.Content is Image) > 10, "Missing categories");
            var allEntries = list.Items.Cast<Subject>().ToArray();
            var example =
                allEntries.FirstOrDefault(s => s.Id == 3222) ?? allEntries.First(s => s.Model is Xiv.Item);
            void Pick(Button b) =>
                b.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Pick(buttons.First(b => b.Tag as int? == -4));
            var extras = list.Items.Cast<Subject>().ToArray();
            Require(extras.Length > 0 && extras.All(e => e.Model is Xiv.EquipmentModel), "Unlisted filter");
            Log(
                $"Unlisted {extras.Length}, weapons {extras.Count(e => e.Name.StartsWith("w"))}, w0201b0040 {extras.Any(e => e.Name == "w0201b0040")}"
            );
            var matches = allEntries
                .Where(s =>
                    s.Model is Xiv.Item it
                    && (
                        it.ModelMain is { Value1: 201, Value2: 40 }
                        || it.ModelSub is { Value1: 201, Value2: 40 }
                    )
                )
                .ToArray();
            Log(
                "Model search matches "
                    + allEntries.Count(s => s.Matches("w0201b0040"))
                    + " "
                    + string.Join(" ", matches.Take(2).Select(s => s.ModelNumbers))
            );
            Log(
                "w0201b0040 installed="
                    + w.Data.Packs.FileExists("chara/weapon/w0201/obj/body/b0040/model/w0201b0040.mdl")
                    + " matches="
                    + string.Join(", ", matches.Take(6).Select(s => s.Name))
            );
            var probe =
                extras.FirstOrDefault(e => e.Name == "w0201b0040")
                ?? extras.First(e => e.Name.StartsWith("w"));
            var rawModel = probe.Load(w.Data, null, false, null, CancellationToken.None);
            Log($"{probe.Name} {rawModel.Summary}");
            Pick(buttons.First(b => b.Tag as int? == -2));
            var nested = All<WrapPanel>()
                .First(p => p != wrap && p.Children.OfType<Button>().Any(b => b.IsVisible && b.Tag is int));
            var first = nested.Children.OfType<Button>().First(b => b.IsVisible);
            int mainCount = list.ItemCount;
            Log(
                "Main hand inferred " + list.Items.OfType<Subject>().Count(e => e.Model is Xiv.EquipmentModel)
            );
            await Task.Delay(200);
            using (var screenshot = new RenderTargetBitmap(new PixelSize(1450, 900)))
            {
                screenshot.Render(w);
                screenshot.Save(Path.Combine(scratch, "weapons.png"), new PngBitmapEncoderOptions());
            }
            Pick(first);
            Require(list.ItemCount > 0 && list.ItemCount < mainCount, "Main hand category");
            Pick(buttons.First(b => b.Tag as int? == -3));
            Log(
                "Off hand inferred " + list.Items.OfType<Subject>().Count(e => e.Model is Xiv.EquipmentModel)
            );
            Require(
                list.ItemCount > 0 && nested.Children.OfType<Button>().Any(b => b.IsVisible),
                "Off hand category"
            );
            Pick(buttons[0]);
            var cat = ((Xiv.Item)example.Model).ItemUICategory!;
            var button = buttons
                .Concat(nested.Children.OfType<Button>())
                .First(b => b.Tag as int? == cat.RowId);
            button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Require(
                list.ItemCount > 0
                    && list.Items.OfType<Subject>()
                        .All(s =>
                            s.Model is Xiv.EquipmentModel
                            || ((Xiv.Item)s.Model).ItemUICategory!.RowId == cat.RowId
                        ),
                "Category filter"
            );
            list.SelectedItem = example;
            list.ScrollIntoView(example);
            await Wait(() => list.ContainerFromItem(example) != null, "Equipment row");
            var row = list.ContainerFromItem(example)!;
            var mouse = new Pointer(23, PointerType.Mouse, true);
            row.RaiseEvent(
                new TappedEventArgs(
                    InputElement.TappedEvent,
                    new PointerEventArgs(
                        InputElement.PointerReleasedEvent,
                        row,
                        mouse,
                        w,
                        default,
                        1,
                        new PointerPointProperties(),
                        KeyModifiers.None
                    )
                )
            );
            await Wait(() => All<GpuView>().Any(g => g.Model != null), "Single tap");
            var gpu = All<GpuView>().First(g => g.Model != null);
            gpu.Model!.ExportGlb(
                Path.Combine(scratch, w.Data.Partial ? "equipment-bench.glb" : "equipment.glb"),
                (p, stream) =>
                {
                    using var image = p.Bitmap();
                    image.Save(stream, new PngBitmapEncoderOptions());
                },
                CancellationToken.None
            );
            Log("GLB exported " + gpu.Model.Summary + " " + string.Join(", ", gpu.Model.Missing.Take(2)));
            var bg = All<ComboBox>().First(x => x.Items.Contains("Ivory"));
            var plane = All<ComboBox>().First(x => x.Items.Contains("Z=0"));
            bg.SelectedItem = UiText.Studio_Ivory;
            var plain = await gpu.Capture().WaitAsync(TimeSpan.FromSeconds(10));
            Log(gpu.Backend + " " + gpu.DirectError);
            Require(plain.Bgra[0] > 200, "Light background");
            Pick(All<Button>().First(b => ToolTip.GetTip(b)?.ToString()?.StartsWith("Rotate right") == true));
            var turned = await gpu.Capture().WaitAsync(TimeSpan.FromSeconds(10));
            Require(
                !turned.Bgra.SequenceEqual(plain.Bgra) && Math.Abs(gpu.Pose.Roll + MathF.PI / 2) < .001f,
                "Roll"
            );
            Pick(All<Button>().First(b => ToolTip.GetTip(b)?.ToString()?.StartsWith("Rotate left") == true));
            Require(Math.Abs(gpu.Pose.Roll) < .001f && All<ViewCube>().Any(), "Camera overlay");
            plane.SelectedIndex = 1;
            var floor = await gpu.Capture().WaitAsync(TimeSpan.FromSeconds(10));
            Require(!plain.Bgra.SequenceEqual(floor.Bgra), "Ground grid");
            await Task.Delay(300);
            using var shot = new RenderTargetBitmap(new PixelSize(1450, 900));
            shot.Render(w);
            shot.Save(Path.Combine(scratch, "equipment.png"), new PngBitmapEncoderOptions());
            plane.SelectedIndex = 2;
            var z = await gpu.Capture().WaitAsync(TimeSpan.FromSeconds(10));
            Require(!floor.Bgra.SequenceEqual(z.Bgra) && !plain.Bgra.SequenceEqual(z.Bgra), "Z grid");
            var gl = new GpuView(true)
            {
                Model = gpu.Model,
                Batches = gpu.Batches,
                Pose = gpu.Pose,
            };
            var win = new Window
            {
                Content = gl,
                Width = 500,
                Height = 450,
                ShowActivated = false,
                ShowInTaskbar = false,
                Position = new PixelPoint(-30000, -30000),
            };
            win.Show();
            try
            {
                var raw = await gl.Capture().WaitAsync(TimeSpan.FromSeconds(10));
                gl.GridPlane = 1;
                var overlay = await gl.Capture().WaitAsync(TimeSpan.FromSeconds(10));
                Require(!raw.Bgra.SequenceEqual(overlay.Bgra), "OpenGL grid");
                Log("OpenGL grid OK");
            }
            finally
            {
                win.Close();
            }
            var categories = All<ComboBox>().First(c => c.Items.Contains("Furniture"));
            foreach (int type in new[] { 1, 0, 1 })
            {
                categories.SelectedIndex = type;
                string title = type == 1 ? "All furniture" : "All equipment";
                await Wait(
                    () =>
                        All<Button>().Any(b => ToolTip.GetTip(b)?.ToString()?.StartsWith(title) == true)
                        && list.ItemCount > 0,
                    title
                );
            }
            categories.SelectedIndex = 2;
            await Wait(() => list.Items.OfType<Subject>().Any(x => x.PetName != null), "Pets list");
            var search = All<TextBox>().First(x => x.PlaceholderText == UiText.Studio_IDModelOrName);
            search.Text = list
                .Items.OfType<Subject>()
                .First(x => !string.IsNullOrWhiteSpace(x.PetName))
                .PetName;
            await Wait(
                () => list.ItemCount > 0 && list.Items.OfType<Subject>().All(x => x.Matches(search.Text!)),
                "Pet name search"
            );
            search.Text = "";
            foreach (var (type, id, code) in new[] { (2, 23, "m0001"), (3, 5, "d1003") })
            {
                categories.SelectedIndex = type;
                await Wait(
                    () => list.Items.OfType<Subject>().Any(x => x.Id == id && x.Name.Contains(code[1..])),
                    code + " list"
                );
                var beast = list.Items.OfType<Subject>().First(x => x.Id == id);
                list.SelectedItem = beast;
                list.ScrollIntoView(beast);
                await Wait(() => list.ContainerFromItem(beast) != null, code + " row");
                var cell = list.ContainerFromItem(beast)!;
                cell.RaiseEvent(
                    new TappedEventArgs(
                        InputElement.TappedEvent,
                        new PointerEventArgs(
                            InputElement.PointerReleasedEvent,
                            cell,
                            mouse,
                            w,
                            default,
                            1,
                            new PointerPointProperties(),
                            KeyModifiers.None
                        )
                    )
                );
                await Wait(
                    () => gpu.Model?.ModelPaths.Any(x => x.Contains("/" + code + "/")) == true,
                    code + " static"
                );
                var original = gpu.Model!.Parts.Select(m => m.Surface).OfType<StudioMaterial>().ToArray();
                Log(string.Join(" ", original.Select(m => m.Path + " " + m.Shader)));
                await Task.Delay(400);
                using (var materialShot = new RenderTargetBitmap(new PixelSize(1450, 900)))
                {
                    materialShot.Render(w);
                    materialShot.Save(Path.Combine(scratch, code + ".png"), new PngBitmapEncoderOptions());
                }
                await Wait(
                    () => All<ListBox>().Any(l => l.Items.OfType<PapFile.MonsterAnimation>().Any()),
                    code + " clips"
                );
                var clips = All<ListBox>().First(l => l.Items.OfType<PapFile.MonsterAnimation>().Any());
                clips.SelectedIndex = 0;
                await Wait(
                    () =>
                        All<GpuView>()
                            .Any(v =>
                                v != gpu
                                && v.IsEffectivelyVisible
                                && v.Model?.ModelPaths.Any(x => x.Contains("/" + code + "/")) == true
                            ),
                    code + " animation"
                );
                var played = All<GpuView>()
                    .First(v => v != gpu && v.IsEffectivelyVisible && v.Model != null)
                    .Model!;
                var maps = played.Parts.Select(m => m.Surface).OfType<StudioMaterial>().ToArray();
                Require(
                    original.Length > 0
                        && original.Length == maps.Length
                        && original.All(m =>
                            maps.Any(n => m.Path == n.Path && m.Color.Bgra.SequenceEqual(n.Color.Bgra))
                        ),
                    code + " material mismatch"
                );
                Log(code + " identical textures");
            }
            categories.SelectedIndex = 4;
            await Wait(() => list.Items.OfType<Subject>().Any(x => x.Model is TerrainSource), "Territories");
            var versions = All<ComboBox>()
                .First(x => x.Items.OfType<Named<int?>>().Any(n => n.Name == UiText.Common_AllExVersions));
            versions.SelectedIndex = 1;
            Require(
                list.ItemCount > 0
                    && list.Items.OfType<Subject>()
                        .All(s =>
                            ((TerrainSource)s.Model).Expansion == ((Named<int?>)versions.SelectedItem!).Value
                        ),
                "Territory expansion"
            );
            var zone =
                list.Items.OfType<Subject>().FirstOrDefault(s => s.Id == 128)
                ?? list.Items.OfType<Subject>().First();
            list.SelectedItem = zone;
            list.ScrollIntoView(zone);
            await Wait(() => list.ContainerFromItem(zone) != null, "Territory row");
            var zoneRow = list.ContainerFromItem(zone)!;
            zoneRow.RaiseEvent(
                new TappedEventArgs(
                    InputElement.TappedEvent,
                    new PointerEventArgs(
                        InputElement.PointerReleasedEvent,
                        zoneRow,
                        mouse,
                        w,
                        default,
                        1,
                        new PointerPointProperties(),
                        KeyModifiers.None
                    )
                )
            );
            await Wait(() => gpu.Model?.IsTerrain == true, "Terrain");
            var flight = All<CheckBox>().First(b => b.Content as string == UiText.Viewport_Fly);
            flight.IsChecked = true;
            w.UpdateLayout();
            var flightCenter = flight.TranslatePoint(new Point(0, flight.Bounds.Height / 2), w)!.Value.Y;
            foreach (var caption in new[] { UiText.Studio_BackgroundColor, UiText.Studio_WorldGridPlane })
            {
                var option = All<ComboBox>()
                    .First(box => box.IsEffectivelyVisible && Equals(ToolTip.GetTip(box), caption));
                var center = option.TranslatePoint(new Point(0, option.Bounds.Height / 2), w)!.Value.Y;
                Require(Math.Abs(center - flightCenter) <= 1, "Flight toolbar alignment");
            }
            var startEye = gpu.Eye;
            Require(startEye != null, "Fly camera");
            var surface = gpu.GetVisualAncestors().OfType<Border>().First(x => x.Focusable);
            surface.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.W });
            await Wait(() => gpu.Eye != startEye, "Flight movement");
            surface.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyUpEvent, Key = Key.W });
            await Task.Delay(300);
            using (var flyShot = new RenderTargetBitmap(new PixelSize(1450, 900)))
            {
                flyShot.Render(w);
                flyShot.Save(Path.Combine(scratch, "flight.png"), new PngBitmapEncoderOptions());
            }
            flight.IsChecked = false;
            Require(gpu.Eye == null, "Exit flight");
            categories.SelectedIndex = 5;
            await Wait(
                () => list.Items.OfType<Subject>().Any(x => x.Id == 41743 && x.Sheet == "Action"),
                "Action list"
            );
            var owners = All<ComboBox>().First(x => x.Items.Contains("All actions"));
            int total = list.ItemCount,
                sum = 0;
            foreach (string kind in new[] { "Player", "Mount", "Other", "Monster" })
            {
                owners.SelectedItem = kind;
                int count = list.ItemCount;
                sum += count;
                Log($"{kind} actions {count}");
                Require(count > 0, kind);
                if (kind == "Mount")
                    Require(list.Items.OfType<Subject>().Any(x => x.Id == 2437), "Mount action");
                if (kind == "Player")
                {
                    await Wait(
                        () =>
                            All<WrapPanel>()
                                .Any(x =>
                                    x.IsEffectivelyVisible
                                    && x.Children.OfType<Button>().Any(b => b.Tag is 25)
                                ),
                        "Job buttons"
                    );
                    var jobs = All<WrapPanel>()
                        .First(x =>
                            x.IsEffectivelyVisible && x.Children.OfType<Button>().Any(b => b.Tag is 25)
                        );
                    Log(
                        $"Jobs {jobs.Children.Count} images {jobs.Children.OfType<Button>().Count(b => b.Content is Image)}"
                    );
                    var blackMage = jobs.Children.OfType<Button>().First(x => x.Tag is 25);
                    Pick(blackMage);
                    Require(
                        list.ItemCount > 0
                            && list.ItemCount < count
                            && list.Items.OfType<Subject>().Any(x => x.Id == 141),
                        "Black Mage actions"
                    );
                    Pick(blackMage);
                    Require(list.ItemCount == count, "Unfilter job");
                }
            }
            Require(total == sum, "exclusive action owners");
            var spell = list.Items.OfType<Subject>().First(x => x.Id == 41743);
            list.SelectedItem = spell;
            list.ScrollIntoView(spell);
            await Wait(() => list.ContainerFromItem(spell) != null, "Monster action row");
            var actionRow = list.ContainerFromItem(spell)!;
            actionRow.RaiseEvent(
                new TappedEventArgs(
                    InputElement.TappedEvent,
                    new PointerEventArgs(
                        InputElement.PointerReleasedEvent,
                        actionRow,
                        mouse,
                        w,
                        default,
                        1,
                        new PointerPointProperties(),
                        KeyModifiers.None
                    )
                )
            );
            await Wait(
                () => All<GpuView>().Any(g => g.Model?.ModelPaths.Any(x => x.Contains("/m0172/")) == true),
                "Monster actor"
            );
            Pick(All<Button>().First(b => ToolTip.GetTip(b)?.ToString() == "Open Monster m0172"));
            await Wait(
                () =>
                    All<ListBox>()
                        .Any(l => l.SelectedItem is Subject { Model: Xiv.ModelChara { Model: 172 } })
                    && All<GpuView>().Any(g => g.Model?.ModelPaths.Any(x => x.Contains("/m0172/")) == true),
                "Jump to monster"
            );
            Log("DONE");
        }
        finally
        {
            w.Close();
        }
    }
}
