using Avalonia.VisualTree;
using Godbert.Controls;
using Godbert.Data;
using Godbert.Desktop;
using Godbert.Explorer;
using Godbert.Sounds;
using Godbert.Studio;
using Godbert.Versions;

namespace Godbert.Diagnostics;

sealed partial class Checks
{
    async Task CheckClientVersions()
    {
        var args = Environment.GetCommandLineArgs();
        settings.VersionDirectory = args[^2];
        var window = new Shell(null, settings, true)
        {
            ShowActivated = false,
            ShowInTaskbar = false,
            Position = new PixelPoint(-30000, -30000),
        };
        window.Show();
        try
        {
            await window.Connect(PageId.Versions, root, Language.English, args[^1]);
            var history = VersionStore.Read(settings.VersionDirectory, window.Data);
            var current = history.First(item => item.Info.Stamp == VersionStore.Stamp(window.Data));
            var other = history.First(item =>
                item.Info.Build == current.Info.Build && item.Info.Client != current.Info.Client
            );
            var selectors = window
                .GetVisualDescendants()
                .OfType<ComboBox>()
                .Where(box => box.SelectedItem is Snapshot)
                .ToArray();
            Require(selectors.Length == 2, "Missing comparison selectors");
            selectors[1].SelectedItem = other;
            await Task.Delay(600, token);
            var labels = window
                .GetVisualDescendants()
                .OfType<TextBlock>()
                .Select(block => block.Text ?? "")
                .ToArray();
            Require(
                labels.Any(line => line.Contains(current.Info.Client) && line.Contains(current.Info.Build)),
                "Missing current build"
            );
            foreach (var snapshot in new[] { current, other })
                Require(
                    selectors.Any(box =>
                        box.GetVisualDescendants()
                            .OfType<TextBlock>()
                            .Any(block => block.Text?.Contains(snapshot.Info.Client) == true)
                    ),
                    "Missing client label " + snapshot.Info.Client
                );

            using (var progress = window.TrackProgress(token))
            {
                await Task.Run(() => progress.Report(2, 5));
                await Task.Delay(100, token);
                Require(
                    window
                        .GetVisualDescendants()
                        .OfType<ProgressBar>()
                        .Any(bar => bar.IsVisible && bar.Value == 40),
                    "No determinate progress"
                );
                using var image = new RenderTargetBitmap(
                    new PixelSize((int)window.Bounds.Width, (int)window.Bounds.Height)
                );
                image.Render((Control)window.Content!);
                image.Save(Path.Combine(scratch, "client-versions.png"), new PngBitmapEncoderOptions());
            }
            Require(
                !window.GetVisualDescendants().OfType<ProgressBar>().Any(bar => bar.IsVisible),
                "Stale progress"
            );
            Log("Current client, same-build comparison and status progress OK");

            var voices = new VoiceComparison(token);
            void Match(string path, string translation, string distinct)
            {
                static string Key(string value) => SC.Hash.Compute(value).ToString("x8");
                var scope = path.StartsWith("cut/", StringComparison.Ordinal) ? "030000" : "070000";
                var variants = voices.Alternatives(scope, Key(path), path).ToArray();
                Require(variants.Contains(Key(translation)) && !variants.Contains(Key(distinct)), path);
            }
            Match(
                "sound/voice/vo_line/8206355_en.scd",
                "sound/voice/vo_line/8206355_chs.scd",
                "sound/voice/vo_line/8206356_chs.scd"
            );
            Match(
                "sound/voice/vo_emote/7317014.scd",
                "sound/voice/vo_emote_chs/7317014.scd",
                "sound/voice/vo_emote_chs/7317015.scd"
            );
            Match(
                "sound/voice/vo_battle_chs/vo_battle_pc_ele_ma_enc.scd",
                "sound/voice/vo_battle/vo_battle_pc_ele_ma_ja.scd",
                "sound/voice/vo_battle/vo_battle_pc_ele_fa_ja.scd"
            );
            const string scene = "cut/ffxiv/sound/manfst/manfst206/vo_manfst206_100230";
            Match(scene + "_m_en.scd", scene + "_m_chs.scd", scene + "_f_chs.scd");
            Require(
                !voices.Alternatives("070000", "00000001", "sound/battle/se_en.scd").Any(),
                "Effect treated as speech"
            );
            Log("Locale variants and distinct clip, actor and effect checks OK");

            await Task.Run(
                () =>
                {
                    const string folder = "sound/voice/vo_line";
                    const string line = folder + "/8206355_en.scd";
                    var file = new Asset(
                        window.Data.Packs.GetPack(SC.PackIdentifier.Get(line)),
                        SC.Hash.Compute(folder),
                        SC.Hash.Compute(Path.GetFileName(line)),
                        line,
                        0,
                        0
                    );
                    var voice = new SoundItem(
                        file,
                        "070000",
                        SC.Hash.Compute(line).ToString("x8"),
                        SoundCategory.Voice,
                        Path.GetFileName(line)
                    );
                    var prior = VersionStore.ReadIds(other, VersionKind.Files, voice.Scope, token, out _);
                    Require(
                        !prior.Contains(voice.Id)
                            && voices.Alternatives(voice.Scope, voice.Id, line).Any(prior.Contains),
                        "Expected a translated clip"
                    );
                    var compared = SoundCatalog.WithHistory([voice], window.Data, settings, other, token);
                    Require(!compared.Single().IsNew, "Translation flagged as new on Sounds");
                    Require(
                        !VersionStore
                            .Find(current, other, VersionKind.Sounds, voice.Scope, voice.Id, true, token)
                            .Any(),
                        "Translation flagged as new on Versions"
                    );
                    Require(
                        !VersionStore
                            .Timeline([current, other], voice.Version, token)
                            .Contains(UiText.Versions_NotListed),
                        "Translation missing from timeline"
                    );
                },
                token
            );
            Log("Translated voice on Sounds, Versions and timeline OK");
        }
        finally
        {
            window.Close();
        }
        Log("DONE");
    }

    async Task CheckVersions(string database)
    {
        var window = new Shell(null, settings, true)
        {
            ShowInTaskbar = false,
            ShowActivated = false,
            Position = new PixelPoint(-30000, -30000),
        };
        window.Show();
        async Task WaitFor(Func<bool> ready, string message)
        {
            for (int i = 0; i < 200; i++)
            {
                await Task.Delay(80);
                if (ready())
                    return;
            }
            throw new InvalidOperationException(message);
        }
        IEnumerable<T> Controls<T>()
            where T : Control => window.GetVisualDescendants().OfType<T>();
        void Click(string button)
        {
            var b = Controls<Button>()
                .First(x => x.Content as string == button || ToolTip.GetTip(x) as string == button);
            Require(b.IsEnabled, button + " disabled");
            b.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        }
        try
        {
            if (settings.Paths is { } feed)
                await Task.Run(() => feed.Feed().Update(token));
            await window.Connect(
                PageId.Versions,
                root,
                Language.ChineseSimplified,
                Environment.GetCommandLineArgs().Last()
            );
            var versions = VersionStore.Read(active: window.Data);
            var selected = versions.First(v => v.Info.Stamp == VersionStore.Stamp(window.Data));
            var baseline = versions.First(v => v.Info.Client == "DawnTrail");
            Log(selected.ToString());
            if (database == "--inline")
            {
                async Task Check(string name, Func<bool> ready)
                {
                    await WaitFor(ready, name);
                    Log(name + " OK");
                }
                ComboBox Mode(string label) =>
                    Controls<ComboBox>().First(c => c.Items.Cast<object>().Contains(label));
                bool Count(string s) => Controls<TextBlock>().Any(t => t.Text?.Contains(s) == true);
                async Task Capture(string page)
                {
                    await Task.Delay(350);
                    using var shot = new RenderTargetBitmap(
                        new PixelSize((int)window.Bounds.Width, (int)window.Bounds.Height)
                    );
                    shot.Render((Control)window.Content!);
                    shot.Save(Path.Combine(scratch, page + ".png"), new PngBitmapEncoderOptions());
                }
                Require(settings.Remark("1") == "Crafting & Gathering Action", "Legacy labels");
                settings.Notes["1"] = "Local edit";
                settings.ImportRemarks(Path.Combine(InstallationPaths.Root, "IconRemarks.json"));
                Require(settings.Notes["1"] == "Local edit", "Preserve local remarks");
                Log("37 remarks and local precedence OK");
                window.Navigate(PageId.Data, "Action");
                await Check("Data loaded", () => Controls<DataGrid>().Any(d => d.Columns.Count > 0));
                Mode("New rows").SelectedItem = UiText.Data_NewRows;
                string Total(string name) => $"{new Sheet(window.Data, name, token).Keys.Length:N0} rows";
                var totalAction = Total("Action");
                var totalScaling = Total("ActionScaling");
                await Check(
                    "Action rows",
                    () => Count(totalAction) && Controls<ListBox>().Any(l => l.Items.Contains("Action"))
                );
                var tables = Controls<ListBox>().Single(x => x.Items.Cast<object>().Contains("Action"));
                await Check("Sheet list counts", () => tables.ItemTemplate != null);
                tables.ScrollIntoView("Action");
                await Check("Action badge", () => Controls<TextBlock>().Any(x => x.Text == "+3,200"));
                tables.SelectedItem = "ActionScaling";
                await Check("Subrow difference", () => Count(totalScaling));
                await Capture("inline-rows");
                Mode("New sheets").SelectedItem = UiText.Data_NewSheets;
                await Check("Sheet difference", () => tables.ItemCount == 65);
                await Capture("inline-sheets");
                Mode("New rows").SelectedIndex = 0;
                await Check("Restore all", () => tables.ItemCount == 1281);
                window.Navigate(PageId.Studio);
                await Check(
                    "Studio loaded",
                    () => Controls<ComboBox>().Any(x => x.SelectedItem as string == UiText.Studio_Equipment)
                );
                var categories = Mode("Monsters");
                categories.SelectedItem = UiText.Studio_Monsters;
                Mode("New only").SelectedItem = UiText.Studio_NewOnly;
                await Check(
                    "20 new monsters",
                    () => Controls<ListBox>().Any(x => x.ItemsSource is Subject[] && x.ItemCount == 20)
                );
                await Capture("inline-studio");
                Mode("New only").SelectedIndex = 0;
                await Check(
                    "Monster table",
                    () => Controls<ListBox>().Any(x => x.ItemsSource is Subject[] && x.ItemCount > 100)
                );
                var subjects = Controls<ListBox>().First(x => x.ItemsSource is Subject[]);
                subjects.SelectedItem = subjects.Items.OfType<Subject>().First(x => x.Id == 423);
                await Check(
                    "Monster animation index",
                    () =>
                        Controls<ListBox>()
                            .Any(x => x.ItemsSource is PapFile.MonsterAnimation[] && x.ItemCount == 4)
                );
                var animations = Controls<ListBox>().First(x => x.ItemsSource is PapFile.MonsterAnimation[]);
                animations.SelectedIndex = 0;
                await Check("Monster playback", () => Count("15 tracks"));
                await Capture("inline-monster");
                Click(UiText.Studio_BackToModel);
                Mode("New only").SelectedItem = UiText.Studio_NewOnly;
                categories.SelectedItem = "VFX";
                await Check(
                    "158 new effects",
                    () => Controls<ListBox>().Any(x => x.ItemsSource is Subject[] && x.ItemCount == 158)
                );
                window.Navigate(PageId.Icons);
                await Check("Icons loaded", () => Count("4,364 icons"));
                Mode("New icons").SelectedItem = UiText.Icons_NewIcons;
                await Check("107 new icons", () => Count("107 icons"));
                Mode("New sets").SelectedItem = UiText.Icons_NewSets;
                await Check(
                    "One new set",
                    () =>
                        Controls<ListBox>()
                            .Any(x => x.ItemCount == 2 && x.Items.Cast<object>().Contains("783000"))
                );
                Log("DONE");
                return;
            }
            foreach (var k in VersionKind.All)
            {
                var totals = await Task.Run(() => VersionStore.Counts(selected, baseline, k, token));
                Log(k + " only in target: " + totals.Values.Sum());
            }
            await WaitFor(
                () => Controls<ListBox>().Any(x => x.SelectedItem is VersionKey { Kind: "Sheets" }),
                "Sheet results"
            );
            var kind = Controls<ComboBox>().Single(x => x.SelectedItem as string == UiText.Versions_Sheets);
            kind.SelectedItem = UiText.Versions_StudioCategory;
            await WaitFor(
                () => Controls<ListBox>().Any(x => x.SelectedItem is VersionKey { Kind: "Studio" }),
                "Studio groups"
            );
            var groups = Controls<ListBox>().Single(x => x.SelectedItem is Coverage);
            groups.SelectedItem = groups.Items.Cast<Coverage>().Single(c => c.Scope == "Monsters");
            await WaitFor(
                () =>
                    Controls<ListBox>().Any(x => x.SelectedItem is VersionKey { Scope: "Monsters" })
                    && Controls<TextBox>().Any(x => x.Text?.Contains("First observed") == true),
                "Timeline"
            );
            await Task.Delay(400);
            using (
                var snap = new RenderTargetBitmap(
                    new PixelSize((int)window.Bounds.Width, (int)window.Bounds.Height)
                )
            )
            {
                snap.Render((Control)window.Content!);
                snap.Save(Path.Combine(scratch, "versions.png"), new PngBitmapEncoderOptions());
            }
            Click(UiText.Versions_FilterPage);
            await WaitFor(
                () =>
                    Controls<ListBox>()
                        .Any(x => x.SelectedItem is Subject && x.ItemCount == window.Selection?.Keys.Count),
                "Filtered Studio"
            );
            Log($"Studio filter {window.Selection!.Keys.Count}");
            Click(UiText.Shell_VersionHistory);
            await WaitFor(
                () =>
                    Controls<ListBox>()
                        .Any(x => x.SelectedItem is VersionKey { Scope: "Monsters" } && x.ItemCount == 1),
                "Reverse lookup"
            );
            var row = VersionStore.Find(selected, null, "Rows", "ActionScaling", "1.1", true, token).Single();
            window.OpenVersion(row, null);
            await WaitFor(
                () => Controls<DataGrid>().Any(x => x.SelectedItem is GridRow r && r.Key.ToString() == "1.1"),
                "Subrow"
            );
            Click(UiText.Shell_VersionHistory);
            await WaitFor(
                () =>
                    Controls<ListBox>()
                        .Any(x => x.SelectedItem is VersionKey { Id: "1.1", Scope: "ActionScaling" }),
                "Subrow history"
            );
            Log("Subrow jump and reverse OK");
            var icon = VersionStore.Find(selected, baseline, "Icons", "Icon", "", false, token).First();
            window.OpenVersion(icon, null);
            await WaitFor(() => Controls<TextBlock>().Any(x => x.Text == "Icon  " + icon.Id), "Icon jump");
            Click(UiText.Shell_VersionHistory);
            await WaitFor(
                () =>
                    Controls<ListBox>()
                        .Any(x => x.SelectedItem is VersionKey { Kind: "Icons" } v && v.Id == icon.Id),
                "Icon history"
            );
            var set = VersionStore.Find(selected, baseline, "Icon sets", "Set", "", false, token).First();
            window.OpenVersion(set, null);
            await WaitFor(
                () => Controls<ListBox>().Any(x => x.SelectedItem as string == set.Id),
                "Icon set jump"
            );
            Click(UiText.Shell_VersionHistory);
            await WaitFor(
                () =>
                    Controls<ListBox>()
                        .Any(x => x.SelectedItem is VersionKey { Kind: "Icon sets" } v && v.Id == set.Id),
                "Set history"
            );
            Log("Icon and set jump and reverse OK");
            var map = VersionStore.Find(selected, null, "Maps", "Map", "", false, token).First();
            window.OpenVersion(map, null);
            await WaitFor(
                () =>
                    Controls<ListBox>()
                        .Any(x => x.SelectedItem is Named<Xiv.Map> v && v.Value.RowId.ToString() == map.Id),
                "Map jump"
            );
            Click(UiText.Shell_VersionHistory);
            await WaitFor(
                () =>
                    Controls<ListBox>()
                        .Any(x => x.SelectedItem is VersionKey { Kind: "Maps" } v && v.Id == map.Id),
                "Map history"
            );
            Log("Map jump and reverse OK");
            var file = VersionStore
                .Find(selected, null, "Files", "0a0000", "exd/root.exl", false, token)
                .First();
            window.OpenVersion(file, null);
            await WaitFor(
                () => Controls<ListBox>().Any(x => x.SelectedItem is Asset a && a.Path == "exd/root.exl"),
                "Explorer jump"
            );
            Click(UiText.Shell_VersionHistory);
            await WaitFor(
                () => Controls<ListBox>().Any(x => x.SelectedItem is VersionKey v && v.Id == file.Id),
                "File history"
            );
            Log("File lookup OK");
            window.Navigate(PageId.GitData);
            await WaitFor(
                () => Controls<Button>().Any(b => b.Content as string == UiText.Workspace_SaveSync),
                "Git data page"
            );
            await Task.Delay(300);
            using (
                var view = new RenderTargetBitmap(
                    new PixelSize((int)window.Bounds.Width, (int)window.Bounds.Height)
                )
            )
            {
                view.Render((Control)window.Content!);
                view.Save(Path.Combine(scratch, "git-data.png"), new PngBitmapEncoderOptions());
            }
            Log("Git UI OK");
        }
        finally
        {
            window.Close();
        }
        Log("DONE");
    }
}
