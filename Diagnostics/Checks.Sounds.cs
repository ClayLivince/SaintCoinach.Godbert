using Avalonia.VisualTree;
using Godbert.Controls;
using Godbert.Desktop;
using Godbert.Explorer;
using Godbert.Sounds;
using Godbert.Versions;

namespace Godbert.Diagnostics;

sealed partial class Checks
{
    async Task CheckSounds()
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
            var elapsed = System.Diagnostics.Stopwatch.StartNew();
            await window.Connect(
                PageId.Sounds,
                root,
                Language.ChineseSimplified,
                Environment.GetCommandLineArgs().Last()
            );
            var controls = window.Host.GetVisualDescendants();
            for (
                int attempt = 0;
                attempt < 1200
                    && !controls.OfType<ListBox>().Any(box => box.ItemsSource is SoundItem[] { Length: > 0 });
                attempt++
            )
                await Task.Delay(100, token);
            Log($"Initial connection and sound scan {elapsed.Elapsed}");
            var list = controls.OfType<ListBox>().Single(box => box.ItemsSource is SoundItem[]);
            var tabs = controls.OfType<TabControl>().Single();
            var all = new List<SoundItem>();
            await Task.Delay(100, token);
            var initialHeight = list.Bounds.Height;
            Require(controls.OfType<AudioTrackRow>().Count() == 1, "Idle player visible");
            bool HasTracks() => controls.OfType<AudioTrackList>().Any();

            foreach (var category in Enum.GetValues<SoundCategory>())
            {
                tabs.SelectedIndex = (int)category;
                await Task.Delay(100, token);
                var group = (SoundItem[])list.ItemsSource!;
                Require(
                    group.Length > 0 && group.All(item => item.Category == category),
                    "Sounds tab " + category
                );
                all.AddRange(group);
                Log(
                    $"{category} {group.Length} known {group.Count(entry => !entry.Path.Contains('~'))} sample {group.First().Title} {group.First().Path}"
                );
                if (category == SoundCategory.Bgm)
                {
                    Require(
                        group
                            .Select(item => item.MusicId)
                            .SequenceEqual(group.Select(item => item.MusicId).Order()),
                        "BGM numeric order"
                    );
                    Log(
                        $"BGM inferred {group.Count(item => item.Inferred)}, maps {group.Count(item => item.Maps.Length > 0)}"
                    );
                    foreach (var song in group.Where(item => item.Inferred && item.Maps.Length > 0).Take(4))
                        Log(song.Title + " " + song.Maps);
                    Require(
                        group.Any(item => item.Maps.Contains(UiText.Sounds_Day))
                            && group.Any(item => item.Maps.Contains(UiText.Sounds_Night)),
                        "Day and night maps"
                    );
                    var heights = list.GetVisualDescendants()
                        .OfType<ListBoxItem>()
                        .Where(row => row.Bounds.Height > 0)
                        .Select(row => row.Bounds.Height)
                        .Distinct()
                        .ToArray();
                    Require(heights.Length == 1, "Uniform BGM rows");
                    Log($"BGM row height {heights[0]}");
                    var visible = list.GetVisualDescendants()
                        .OfType<ListBoxItem>()
                        .Where(row => row.Bounds.Height > 0 && row.DataContext is SoundItem)
                        .ToArray();
                    foreach (
                        var column in new Func<SoundItem, string>[]
                        {
                            item => item.Name,
                            item => item.Path,
                            item => item.FirstSeen,
                        }
                    )
                    {
                        var positions = visible
                            .Select(row =>
                            {
                                var text = column((SoundItem)row.DataContext!);
                                var label = row.GetVisualDescendants()
                                    .OfType<TextBlock>()
                                    .First(block => block.Text == text);
                                return label.TranslatePoint(default, list)!.Value.X;
                            })
                            .ToArray();
                        Require(
                            positions.Max() - positions.Min() < 1,
                            "Misaligned music column: " + string.Join(", ", positions)
                        );
                    }
                    using var image = new RenderTargetBitmap(
                        new PixelSize((int)window.Bounds.Width, (int)window.Bounds.Height)
                    );
                    image.Render((Control)window.Content!);
                    image.Save(Path.Combine(scratch, "sounds.png"), new PngBitmapEncoderOptions());
                    var search = controls
                        .OfType<TextBox>()
                        .Single(box => box.PlaceholderText == UiText.Sounds_Search);
                    string place = group
                        .First(item => item.Maps.Contains("(" + UiText.Sounds_Day + ")"))
                        .Maps.Split(" (")[0]
                        .Split("  /  ")
                        .Last();
                    search.Text = place;
                    await Task.Delay(100, token);
                    var results = (SoundItem[])list.ItemsSource!;
                    Require(
                        results.Length > 0
                            && results.All(item =>
                                item.Maps.Contains(place)
                                || item.Title.Contains(place)
                                || item.Path.Contains(place)
                            ),
                        "Map name search"
                    );
                    Log($"Map search {place}: {results.Length} tracks");
                    search.Text = "";
                    await Task.Delay(100, token);
                }
                if (category == SoundCategory.Voice)
                {
                    list.SelectedItem = group.First(item => item.Path.EndsWith("/8201003_ja.scd"));
                    for (int attempt = 0; attempt < 100 && !HasTracks(); attempt++)
                        await Task.Delay(50, token);
                    Require(HasTracks(), "Voice preview");
                    Require(list.Bounds.Height == initialHeight, "Single-track layout");
                    Log("Voice player OK");
                    var filters = controls
                        .OfType<ComboBox>()
                        .Where(box => box.IsEffectivelyVisible)
                        .ToArray();
                    var family = filters.Single(box => box.Items.OfType<Named<VoiceFilter>>().Any());
                    void SelectFamily(VoiceFilter filter) =>
                        family.SelectedItem = family
                            .Items.OfType<Named<VoiceFilter>>()
                            .Single(item => item.Value == filter);
                    var language = filters.Single(box => box.Items.Contains(UiText.Sounds_AllLanguages));
                    SelectFamily(VoiceFilter.Cutscene);
                    var expansion = controls
                        .OfType<ComboBox>()
                        .Single(box =>
                            box.IsEffectivelyVisible
                            && box.Items.OfType<Named<int?>>()
                                .Any(item => item.Name == UiText.Common_AllExVersions)
                        );
                    var cutscenes = (SoundItem[])list.ItemsSource!;
                    Require(
                        cutscenes.SequenceEqual(group.Where(item => item.Path.StartsWith("cut/"))),
                        "Cutscene category"
                    );
                    language.SelectedItem = "CHS";
                    var lines = (SoundItem[])list.ItemsSource!;
                    Require(
                        lines.SequenceEqual(cutscenes.Where(item => item.Voice.Language == "chs")),
                        "Cutscene language"
                    );
                    var voiceSearch = controls
                        .OfType<TextBox>()
                        .Single(box => box.PlaceholderText == UiText.Sounds_Search);
                    await CheckDialogueSearch(window, voiceSearch, list, lines);
                    var versions = expansion
                        .Items.OfType<Named<int?>>()
                        .Where(choice => choice.Value.HasValue)
                        .ToArray();
                    Require(
                        versions
                            .Select(choice => choice.Value)
                            .SequenceEqual(
                                cutscenes.Select(item => item.CutsceneExpansion).Distinct().Order()
                            ),
                        "Installed cutscene expansions"
                    );
                    foreach (var version in versions)
                    {
                        expansion.SelectedItem = version;
                        var prefix = version.Value == 0 ? "cut/ffxiv/" : $"cut/ex{version.Value}/";
                        var subset = (SoundItem[])list.ItemsSource!;
                        Require(
                            subset.SequenceEqual(
                                lines.Where(item => item.Path.StartsWith(prefix, StringComparison.Ordinal))
                            ),
                            "Cutscene expansion " + version.Name
                        );
                        Log($"Cutscene {version.Name} CHS {subset.Length}");
                    }
                    if (((SoundItem[])list.ItemsSource!).FirstOrDefault() is { } dialogue)
                    {
                        list.SelectedItem = dialogue;
                        for (int attempt = 0; attempt < 100 && !HasTracks(); attempt++)
                            await Task.Delay(50, token);
                        Require(HasTracks(), "Cutscene preview");
                        Log($"Cutscene preview {dialogue.Path}");
                    }
                    SelectFamily(VoiceFilter.Dialogue);
                    var regular = (SoundItem[])list.ItemsSource!;
                    Require(
                        !expansion.IsVisible
                            && regular.Length > 0
                            && regular.All(item =>
                                item.Voice == new VoiceInfo(VoiceFamily.Line, "chs")
                                && item.CutsceneExpansion == null
                            ),
                        "Dialogue excludes cutscenes"
                    );
                    SelectFamily(VoiceFilter.Emote);
                    var emotes = (SoundItem[])list.ItemsSource!;
                    Require(
                        emotes.Length > 0
                            && emotes.All(item => item.Voice == new VoiceInfo(VoiceFamily.Emote, "chs")),
                        "Voice filters"
                    );
                    list.SelectedIndex = 0;
                    list.SelectedIndex = -1;
                    list.SelectedIndex = 1;
                    for (int attempt = 0; attempt < 100 && !HasTracks(); attempt++)
                        await Task.Delay(50, token);
                    Require(HasTracks(), "Player after selection reset");
                    Log("Voice filters and preview cancellation OK");
                    list.ScrollIntoView(list.SelectedItem!);
                    await Task.Delay(100, token);
                    var row = list.ContainerFromItem(list.SelectedItem!)!;
                    var mouse = new Pointer(29, PointerType.Mouse, true);
                    // Confirm that a tap starts decoding, then cancel before the audio device opens.
                    row.RaiseEvent(
                        new TappedEventArgs(
                            InputElement.TappedEvent,
                            new PointerEventArgs(
                                InputElement.PointerReleasedEvent,
                                row,
                                mouse,
                                window,
                                default,
                                1,
                                new PointerPointProperties(),
                                KeyModifiers.None
                            )
                        )
                    );
                    bool started = controls
                        .OfType<AudioTrackRow>()
                        .SelectMany(track => track.GetVisualDescendants())
                        .OfType<Button>()
                        .Any(button => ToolTip.GetTip(button) as string == UiText.Common_Pause);
                    list.SelectedIndex = -1;
                    Require(started, "Single tap starts audio");
                    Log("Single tap starts audio OK");
                }
            }
            foreach (var effect in all.Where(item => item.Category == SoundCategory.Effects).Take(300))
            {
                if (effect.File.Open().CommonHeader.Length > 1048576)
                    continue;
                var scd = new SaintCoinach.Sound.ScdFile(effect.File.Open());
                int valid = scd.Entries.Count(entry => entry != null);
                if (valid < 2)
                    continue;
                list.SelectedItem = effect;
                for (
                    int attempt = 0;
                    attempt < 100 && controls.OfType<AudioTrackRow>().Count() < valid;
                    attempt++
                )
                    await Task.Delay(50, token);
                Require(controls.OfType<AudioTrackRow>().Count() >= valid, "Multi-entry SCD");
                Require(list.Bounds.Height == initialHeight, "Multi-track layout");
                Log($"Multi-entry {effect.Path} {valid} tracks OK");
                break;
            }
            var unknown = all.First(item => item.File.HasPlaceholder);
            var archive = window.Data.Archives.First(pack => VersionKey.Pack(pack) == unknown.Scope);
            foreach (
                var family in all.Where(item => item.Category == SoundCategory.Voice)
                    .GroupBy(item =>
                        item.Path.StartsWith("cut/") ? item.Scope : Path.GetDirectoryName(item.Path)
                    )
            )
                Log(
                    $"{family.Key}: {family.Count()} unresolved {family.Count(item => item.Path.Contains('~'))}, example {family.First().Title}"
                );
            var cache = new AssetTypeCache(window.Data, archive);
            Require(
                cache.TryRead(unknown.File, out var extension) && extension == ".scd",
                "Reopen type cache"
            );
            Log("Type cache OK");
            await Task.Run(() => CheckSoundCatalogCache(window.Data.Language, all));
            CheckSoundHistory(
                window,
                all.Where(item => item.Category == SoundCategory.Voice)
                    .Take(2)
                    .OrderBy(item => item.Id)
                    .ToArray()
            );
        }
        finally
        {
            window.Close();
        }
    }

    async Task CheckSoundCatalogCache(Language language, List<SoundItem> original)
    {
        using var session = new Workspace.Session(root, Environment.GetCommandLineArgs().Last(), language);
        var cache = SoundCatalogCache.Create(session, settings)!;
        Require(File.Exists(cache.FileName), "Missing sound catalog: " + cache.FileName);
        var elapsed = System.Diagnostics.Stopwatch.StartNew();
        var restored = await SoundCatalog.LoadAsync(
            session,
            settings,
            token,
            name => throw new InvalidOperationException($"Unexpected scan of {name}"),
            forceScan: false
        );
        Log(
            $"Restored {restored.Length} sounds in {elapsed.ElapsedMilliseconds} ms, {new FileInfo(cache.FileName).Length} bytes"
        );
        Require(restored.Length == original.Count, "Sound count changed");
        var expected = original.ToDictionary(item => (item.Scope, item.File.Folder, item.File.Key));
        foreach (var item in restored)
        {
            var before = expected[(item.Scope, item.File.Folder, item.File.Key)];
            Require(
                item.Path == before.Path
                    && item.File == (before.File with { Pack = item.File.Pack })
                    && item == (before with { File = item.File, FirstSeen = "", IsNew = false }),
                "Changed cached sound " + item.Path
            );
        }
        foreach (var group in restored.GroupBy(item => item.Category))
            Require(group.First().File.Open() is SC.FileDefault, "Open restored sound " + group.Key);
        var outdated = cache with { Stamp = new string('-', cache.Stamp.Length) };
        Require(await outdated.ReadAsync(session, token) == null, "Outdated catalog was reused");
        File.WriteAllText(cache.FileName, cache.Stamp + "invalid payload");
        Require(await cache.ReadAsync(session, token) == null, "Broken catalog was reused");
        Log("Sound cache roundtrip and invalidation OK");
    }

    async Task CheckDialogueSearch(Shell window, TextBox search, ListBox list, SoundItem[] lines)
    {
        var subs = lines.Where(item => item.Dialogue is { Text.Length: > 0 }).ToArray();
        Log(
            $"Cutscene subtitles {subs.Length}/{lines.Length}, bound {subs.Count(item => item.Dialogue!.Speaker != null)}"
        );
        foreach (var item in lines.Where(item => item.Dialogue == null).Take(4))
            Log($"No subtitle {item.Path}");
        const string voiceFile = "vo_voiceman_03001_000010_m_chs.scd";
        var sample = lines.FirstOrDefault(item => item.Path.EndsWith(voiceFile, StringComparison.Ordinal));
        if (sample == null)
            return;
        string name = window.Data.Tables.ENpcResident[1004145].Singular.ToString();
        string line = window
            .Data.GameData.GetRawSheet("cut_scene/030/VoiceMan_03001")[0]
            .GetRaw(1)
            .ToString()!
            .Trim();
        Require(
            sample.Title == name
                && sample.Dialogue?.Text == line
                && sample.Dialogue.Speaker?.ResidentId == 1004145,
            "VoiceMan text and localized speaker"
        );
        // Both command tracks reference 0xFF000006, but in different CUTBs.
        var other = lines.FirstOrDefault(item => item.Path.EndsWith("vo_voiceman_07000_000030_m_chs.scd"));
        if (other != null)
            Require(
                other.Dialogue?.Speaker?.ResidentId == 1036997
                    && other.Title == window.Data.Tables.ENpcResident[1036997].Singular.ToString(),
                "Participant IDs are local to the cutscene"
            );
        Require(
            lines
                .Where(item => item.Dialogue?.Speaker == null)
                .All(item => item.Title == Path.GetFileName(item.Path)),
            "Unbound speakers retain the filename"
        );
        var opening = lines.FirstOrDefault(item => item.Path.EndsWith("vo_manfst000_000010_m_chs.scd"));
        if (opening != null)
            Require(
                opening.Dialogue is { Text.Length: > 0, Speaker: null }
                    && opening.Title == Path.GetFileName(opening.Path),
                "Opening quest dialogue"
            );
        foreach (string query in new[] { name, line[..Math.Min(6, line.Length)], voiceFile })
        {
            search.Text = query;
            await Task.Delay(100, token);
            var matches = (SoundItem[])list.ItemsSource!;
            Require(
                matches.Contains(sample)
                    && matches.Length < lines.Length
                    && matches.All(item => item.Voice.Language == "chs" && item.CutsceneExpansion != null),
                "Cutscene search " + query
            );
            Log($"Cutscene search {query} {matches.Length}");
        }
        search.Text = "";
        await Task.Delay(100, token);
    }

    void CheckSoundHistory(Shell window, SoundItem[] samples)
    {
        var directory = Directory
            .CreateDirectory(Path.Combine(scratch, Guid.NewGuid().ToString("N")))
            .FullName;
        var scope = samples[0].Scope;
        var oldId = samples[0].Id;
        var newId = samples[1].Id;
        void Import(bool current)
        {
            var build = current ? "2.0" : "1.0";
            var ids = current ? oldId + "\n" + newId : oldId;
            var body = $"SC1\t{build}\tNone\t0\t0\n#Files\t{scope}\t0\n{ids}\n#Sheets\tEXH\t0\nItem\n";
            if (current)
                body += $"#Sounds\t{scope}\t0\n{ids}\n";
            var bytes = System.Text.Encoding.UTF8.GetBytes(body);
            File.WriteAllBytes(Path.Combine(directory, "items.tsv"), bytes);
            File.WriteAllBytes(Path.Combine(directory, "layouts.tsv"), []);
            var version = new GitVersion(
                "cn",
                build,
                build,
                new DateOnly(2026, 1, current ? 2 : 1),
                current ? 5 : 2,
                SaintCoinach.Distribution.SignedFeed.Digest(bytes),
                SaintCoinach.Distribution.SignedFeed.Digest(Array.Empty<byte>()),
                1
            )
            {
                Folder = directory,
            };
            VersionStore.Import(directory, version, token);
        }
        Import(false);
        Import(true);
        var snapshots = VersionStore.Read(directory);
        var latest = snapshots.First();
        var prior = snapshots.Last();
        var changes = VersionStore.Find(latest, prior, VersionKind.Sounds, scope, "", false, token).ToArray();
        Require(changes.Length == 1 && changes[0].Id == newId, "File-only baseline");
        Require(
            VersionStore.Counts(latest, prior, VersionKind.Sounds, token)[scope] == 1,
            "Sound version totals"
        );
        VersionStore.Encode(latest, token);
        var history = SoundCatalog.WithHistory(
            samples,
            window.Data,
            new Workspace.Settings { VersionDirectory = directory },
            prior,
            token
        );
        Require(
            history.Single(item => item.IsNew).Id == newId
                && history.Single(item => !item.IsNew).FirstSeen == "1.0",
            "Inline comparison"
        );
        Log("Sounds snapshot roundtrip and legacy baseline OK");
    }
}
