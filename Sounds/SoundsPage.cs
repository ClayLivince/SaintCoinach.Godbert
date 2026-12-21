using Avalonia.Controls.Templates;
using Avalonia.Styling;
using Godbert.Controls;
using Godbert.Desktop;
using Godbert.Explorer;
using Godbert.Versions;
using SaintCoinach.Sound;

namespace Godbert.Sounds;

enum VoiceFilter
{
    All,
    Dialogue,
    Emote,
    Battle,
    Cutscene,
}

sealed class SoundsPage : PageBase
{
    readonly InlineDiff comparison;
    readonly TextBox search = CreateTextBox(UiText.Sounds_Search);
    readonly TextBlock status = CreateLabel("", 12, Muted);
    readonly TabControl tabs = new();
    readonly ListBox list = new();
    readonly ComboBox voiceFamily = CreateComboBox(
        new Named<VoiceFilter>[]
        {
            new(UiText.Sounds_AllVoices, VoiceFilter.All),
            new(UiText.Sounds_Line, VoiceFilter.Dialogue),
            new(UiText.Sounds_Emote, VoiceFilter.Emote),
            new(UiText.Sounds_Battle, VoiceFilter.Battle),
            new(UiText.Common_Cutscene, VoiceFilter.Cutscene),
        }
    );
    readonly ComboBox expansion = new() { MaxWidth = 220 };
    readonly ComboBox language = new();
    static readonly IBrush NewSound = ColorOf("#2446CA85");
    string[] languages = [];
    readonly ContentControl player = new()
    {
        HorizontalContentAlignment = HorizontalAlignment.Stretch,
        Height = 80,
        VerticalContentAlignment = VerticalAlignment.Center,
    };
    readonly Button scan;
    readonly AudioTrackRow idlePlayer;
    AudioTrackList? tracks;
    bool playWhenReady;
    SoundItem[] catalog = [];
    CancellationTokenSource? preview;
    bool scanning;
    int pathRevision;
    bool focusPending = true;

    public SoundsPage(Shell owner)
        : base(owner)
    {
        idlePlayer = new AudioTrackRow(owner, UiText.Common_Play, null, null, _ => { });
        player.Content = idlePlayer;
        comparison = new InlineDiff(owner, "sounds", UiText.Sounds_All, UiText.Sounds_New);
        comparison.Changed += () =>
        {
            if (!scanning)
                RunOperation(() => Load(false));
        };
        scan = Glyph.Button("\uF2F9", UiText.Sounds_Scan, () => RunOperation(() => Load(true)));
        tabs.ItemsSource = new[]
        {
            UiText.Sounds_Bgm,
            UiText.Sounds_Orchestrion,
            UiText.Sounds_Voice,
            UiText.Sounds_Effects,
        }
            .Select(title => new TabItem { Header = title })
            .ToArray();
        voiceFamily.IsVisible = language.IsVisible = expansion.IsVisible = false;
        expansion.SelectionChanged += (_, _) => Filter();
        voiceFamily.SelectionChanged += (_, _) => Filter();
        language.SelectionChanged += (_, _) => Filter();
        tabs.SelectedIndex = 0;
        tabs.SelectionChanged += (_, _) => Filter();
        search.TextChanged += (_, _) => Filter();
        list.Styles.Add(
            new Style(selector => selector.OfType<ListBoxItem>())
            {
                Setters =
                {
                    new Setter(ListBoxItem.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch),
                },
            }
        );
        list.ItemTemplate = new FuncDataTemplate<SoundItem>(
            (item, _) => item == null ? null : CreateRow(item)
        );
        list.SelectionChanged += (_, _) => RunOperation(Preview);
        // A tap may arrive before or after the selected file finishes loading.
        // Restoring a selection from history should never start audio.
        list.Tapped += (_, args) =>
        {
            if (
                args.Source is not Control { DataContext: SoundItem item }
                || item != list.SelectedItem as SoundItem
            )
                return;
            if (tracks != null)
                RunOperation(tracks.PlayFirst);
            else if (preview != null)
                playWhenReady = true;
        };
        View = GridWithRows(
            "Auto,Auto,*,Auto",
            tabs,
            GridWithColumns(
                "*,Auto,Auto,Auto,Auto,Auto",
                search,
                voiceFamily,
                expansion,
                language,
                status,
                scan
            ),
            list,
            player
        );
        RunOperation(() => Load(false));
    }

    static Grid TwoLines(TextBlock primary, TextBlock secondary)
    {
        var lines = GridWithRows("22,18", primary, secondary);
        lines.RowSpacing = 0;
        return lines;
    }

    Control CreateRow(SoundItem item)
    {
        var title = CreateLabel(item.Name);
        var path = CreateLabel(item.Path, 12, Muted);
        title.TextTrimming = path.TextTrimming = TextTrimming.CharacterEllipsis;
        var build = CreateLabel(item.FirstSeen, 12, Muted);
        ToolTip.SetTip(build, UiText.Sounds_Seen);
        Control heading = title;
        Control description = path;
        if (item.CutsceneExpansion != null)
        {
            var original = CreateLabel(
                item.Dialogue?.Speaker == null ? "" : Path.GetFileName(item.Path),
                12,
                Muted
            );
            var subtitle = CreateLabel(item.Dialogue?.Text ?? "");
            original.TextTrimming = subtitle.TextTrimming = TextTrimming.CharacterEllipsis;
            heading = TwoLines(title, original);
            description = TwoLines(subtitle, path);
        }
        else if (item.Category == SoundCategory.Bgm)
        {
            string query = search.Text?.Trim() ?? "";
            string locations = item.Maps;
            if (query.Length > 0 && locations.Contains(query, StringComparison.OrdinalIgnoreCase))
                locations = string.Join(
                    "  /  ",
                    locations
                        .Split("  /  ")
                        .OrderByDescending(place => place.Contains(query, StringComparison.OrdinalIgnoreCase))
                );
            var usage = CreateLabel(locations, 12);
            usage.TextTrimming = TextTrimming.CharacterEllipsis;
            var original = CreateLabel(item.Inferred ? Path.GetFileName(item.Path) : "", 12, Muted);
            heading = TwoLines(title, original);
            description = TwoLines(usage, path);
        }
        // Keep all columns aligned even when a track has multiple IDs or no map assignments.
        if (item.Category is SoundCategory.Bgm or SoundCategory.Orchestrion)
        {
            var numbers = CreateLabel(item.Numbers);
            if (item.Category == SoundCategory.Bgm)
                heading = GridWithColumns("78,*", TwoLines(numbers, CreateLabel()), heading);
            else
                heading = GridWithColumns("78,*", numbers, heading);
        }
        var row = GridWithColumns("2*,3*,136", heading, description, build);
        var tooltip = string.Join(
            "\n",
            new[]
            {
                item.Title,
                item.Dialogue?.Text ?? "",
                item.Path,
                item.Inferred ? UiText.Sounds_Inferred : "",
                item.Maps,
            }.Where(text => text.Length > 0)
        );
        ToolTip.SetTip(
            row,
            new TextBlock
            {
                Text = tooltip,
                MaxWidth = 540,
                TextWrapping = TextWrapping.Wrap,
            }
        );
        return new Border
        {
            Child = row,
            Padding = new Thickness(4, 0),
            Background = item.IsNew ? NewSound : Brushes.Transparent,
        };
    }

    void UpdateExpansions()
    {
        var previous = (expansion.SelectedItem as Named<int?>)?.Value;
        var choices = catalog
            .Select(item => item.CutsceneExpansion)
            .OfType<int>()
            .Distinct()
            .Order()
            .Select(id => new Named<int?>(ExpansionName(id), id))
            .Prepend(new(UiText.Common_AllExVersions, null))
            .ToArray();
        expansion.ItemsSource = choices;
        expansion.SelectedItem = choices.FirstOrDefault(choice => choice.Value == previous) ?? choices[0];
    }

    void UpdateLanguages()
    {
        var selected = language.SelectedItem as string;
        languages = catalog
            .Where(item => item.Category == SoundCategory.Voice)
            .Select(item => item.Voice.Language)
            .Distinct()
            .Order()
            .ToArray();
        var choices = languages
            .Select(code => code.Length == 0 ? UiText.Sounds_Unknown : code.ToUpperInvariant())
            .Prepend(UiText.Sounds_AllLanguages)
            .ToArray();
        language.ItemsSource = choices;
        language.SelectedIndex = Math.Max(0, Array.IndexOf(choices, selected));
    }

    async Task Load(bool forceScan)
    {
        var token = BeginOperation(UiText.Sounds_Scan);
        using var scanProgress = OwnerWindow.TrackProgress(token);
        scanning = true;
        scan.IsEnabled = false;
        try
        {
            var settings = OwnerWindow.Preferences;
            int revision = settings.Paths?.Revision ?? 0;
            bool reload = forceScan || catalog.Length == 0 || pathRevision != revision;
            void Report(string name) =>
                Dispatcher.UIThread.Post(() =>
                {
                    if (scanning && !token.IsCancellationRequested)
                        status.Text = string.Format(UiText.Sounds_Scanning, name);
                });
            var items = reload
                ? await Task.Run(
                    () =>
                        SoundCatalog.LoadAsync(
                            ClientSession,
                            settings,
                            token,
                            Report,
                            forceScan || (catalog.Length > 0 && pathRevision != revision),
                            scanProgress.Report
                        ),
                    token
                )
                : catalog;
            Snapshot? baseline;
            do
            {
                baseline = comparison.Baseline;
                catalog = await Task.Run(
                    () =>
                        SoundCatalog.WithHistory(
                            items,
                            ClientSession,
                            settings,
                            baseline,
                            token,
                            scanProgress.Report
                        ),
                    token
                );
                token.ThrowIfCancellationRequested();
            } while (baseline != comparison.Baseline);
            if (reload)
            {
                pathRevision = revision;
                UpdateLanguages();
                UpdateExpansions();
            }
            if (focusPending && Initial != null)
            {
                focusPending = false;
                var focus = catalog.FirstOrDefault(item =>
                    item.Scope == Initial.Scope && item.Id == Initial.Id
                );
                if (focus != null)
                {
                    tabs.SelectedIndex = (int)focus.Category;
                    Filter(focus);
                    return;
                }
            }
            Filter();
        }
        finally
        {
            scanning = false;
            scan.IsEnabled = true;
            status.Text = string.Format(UiText.Sounds_Count, list.ItemCount);
            if (OwnerWindow.Host.Content == View)
                OwnerWindow.SetStatus(status.Text);
        }
    }

    void Filter(SoundItem? focus = null)
    {
        string query = search.Text?.Trim() ?? "";
        var category = (SoundCategory)tabs.SelectedIndex;
        bool voice = category == SoundCategory.Voice;
        language.IsVisible = voiceFamily.IsVisible = voice;
        var family = (voiceFamily.SelectedItem as Named<VoiceFilter>)?.Value ?? VoiceFilter.All;
        expansion.IsVisible = voice && family == VoiceFilter.Cutscene;
        var expansionId = (expansion.SelectedItem as Named<int?>)?.Value;
        bool MatchesVoice(SoundItem item) =>
            family switch
            {
                VoiceFilter.Cutscene => item.CutsceneExpansion is int id
                    && (expansionId == null || id == expansionId),
                VoiceFilter.Dialogue => item.CutsceneExpansion == null
                    && item.Voice.Family == VoiceFamily.Line,
                VoiceFilter.Emote => item.Voice.Family == VoiceFamily.Emote,
                VoiceFilter.Battle => item.Voice.Family == VoiceFamily.Battle,
                _ => true,
            };
        int languageIndex = language.SelectedIndex;
        bool onlyNew = comparison.Mode > 0;
        var matches = catalog
            .Where(item =>
                item.Category == category
                && (!voice || MatchesVoice(item))
                && (
                    !voice
                    || languageIndex <= 0
                    || languageIndex > languages.Length
                    || item.Voice.Language == languages[languageIndex - 1]
                )
                && (!onlyNew || item.IsNew)
                && (
                    VersionFilter == null
                    || (item.Scope == VersionFilter.Scope && VersionFilter.Keys.Contains(item.Id))
                )
                && (
                    item.Title.Contains(query, StringComparison.OrdinalIgnoreCase)
                    || item.Dialogue?.Text.Contains(query, StringComparison.OrdinalIgnoreCase) == true
                    || item.Maps.Contains(query, StringComparison.OrdinalIgnoreCase)
                    || item.Path.Contains(query, StringComparison.OrdinalIgnoreCase)
                )
            )
            .ToArray();
        list.ItemsSource = matches;
        if (!scanning)
            status.Text = string.Format(UiText.Sounds_Count, matches.Length);
        if (focus != null)
        {
            list.SelectedItem = focus;
            list.ScrollIntoView(focus);
        }
    }

    internal override Task<VersionKey?> VersionItem() =>
        Task.FromResult((list.SelectedItem as SoundItem)?.Version);

    internal void RefreshHistory()
    {
        comparison.Refresh(OwnerWindow);
        if (!scanning && pathRevision != (OwnerWindow.Preferences.Paths?.Revision ?? 0))
            RunOperation(() => Load(true));
    }

    internal void StopAudio()
    {
        playWhenReady = false;
        tracks?.StopAudio();
    }

    async Task Preview()
    {
        preview?.Cancel();
        preview = null;
        StopAudio();
        tracks = null;
        player.Content = idlePlayer;
        if (list.SelectedItem is not SoundItem selected)
            return;
        using var request = CancellationTokenSource.CreateLinkedTokenSource(Lifetime.Token);
        preview = request;
        var token = request.Token;
        try
        {
            var sound = await Task.Run(
                () =>
                {
                    var file = selected.File.Open();
                    if (file.CommonHeader.Length > 128L << 20)
                        throw new IOException(UiText.Explorer_LargeSCDUseExtract);
                    return new ScdFile(file);
                },
                token
            );
            if (token.IsCancellationRequested)
                return;
            tracks = new AudioTrackList(OwnerWindow, sound, selected.Path, Lifetime.Token);
            player.Content = tracks;
            if (playWhenReady && OwnerWindow.Host.Content == View)
            {
                playWhenReady = false;
                await tracks.PlayFirst();
            }
        }
        catch (Exception) when (token.IsCancellationRequested) { }
        finally
        {
            if (preview == request)
                preview = null;
        }
    }

    public override void Dispose()
    {
        StopAudio();
        preview?.Cancel();
        base.Dispose();
    }
}
