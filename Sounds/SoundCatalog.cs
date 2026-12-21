using Godbert.Explorer;
using Godbert.Versions;
using Godbert.Workspace;

namespace Godbert.Sounds;

enum SoundCategory
{
    Bgm,
    Orchestrion,
    Voice,
    Effects,
}

sealed record SoundItem(
    Asset File,
    string Scope,
    string Id,
    SoundCategory Category,
    string Name,
    string FirstSeen = "",
    bool IsNew = false
)
{
    public string Numbers { get; init; } = "";
    public string Title => Numbers.Length == 0 ? Name : $"{Numbers}    {Name}";
    public int MusicId { get; init; } = int.MaxValue;
    public VoiceInfo Voice { get; init; }
    public int? CutsceneExpansion { get; init; }
    public CutsceneDialogue? Dialogue { get; init; }
    public string Maps { get; init; } = "";
    public bool Inferred { get; init; }
    public string Path => File.DisplayPath;
    public VersionKey Version => new(VersionKind.Sounds, Scope, Id, Title);
}

sealed class SoundCatalog
{
    public static bool IsSoundPack(PackInfo info) => info.Identifier.Type is "music" or "sound" or "cut";

    public static SoundItem[] WithHistory(
        SoundItem[] items,
        Session session,
        Settings settings,
        Snapshot? baseline,
        CancellationToken token,
        Action<int, int>? reportProgress = null
    )
    {
        var snapshots = VersionStore
            .Read(settings.VersionDirectory, session)
            .OrderBy(snapshot => snapshot.Info.Captured)
            .ToArray();
        var build = ClientInventory.Build(session.Packs);
        var result = new List<SoundItem>(items.Length);
        int compared = 0;
        var voices = new VoiceComparison(token);
        foreach (var group in items.GroupBy(item => item.Scope))
        {
            var first = new Dictionary<string, VersionInfo>();
            HashSet<string>? prior = null;
            foreach (var snapshot in snapshots)
            {
                token.ThrowIfCancellationRequested();
                if (snapshot.Info.TablesOnly)
                    continue;
                var ids = VersionStore.ReadIds(
                    snapshot,
                    VersionKind.Files,
                    group.Key,
                    token,
                    out var incomplete
                );
                if (
                    snapshot.File == baseline?.File
                    && !snapshot.Info.Partial
                    && (!incomplete || ids.Count > 0)
                    && (
                        ids.Count > 0
                        || VersionStore.Scopes(snapshot).Any(scope => scope.Kind == VersionKind.Files)
                    )
                )
                    prior = ids;
                foreach (var id in ids)
                    first.TryAdd(id, snapshot.Info);
            }
            foreach (var item in group)
            {
                token.ThrowIfCancellationRequested();
                if (compared++ % 512 == 0)
                    reportProgress?.Invoke(compared - 1, items.Length);
                var earliest = first.GetValueOrDefault(item.Id);
                bool isNew = prior != null && !prior.Contains(item.Id);
                if (snapshots.Length > 0 && (isNew || earliest != snapshots[0].Info))
                {
                    foreach (var key in voices.Alternatives(item.Scope, item.Id, item.Path))
                    {
                        if (prior?.Contains(key) == true)
                            isNew = false;
                        if (
                            first.TryGetValue(key, out var seen)
                            && (earliest == null || seen.Captured < earliest.Captured)
                        )
                            earliest = seen;
                        if (!isNew && earliest == snapshots[0].Info)
                            break;
                    }
                }
                result.Add(item with { FirstSeen = earliest?.Build ?? build, IsNew = isNew });
            }
        }
        return result
            .OrderBy(item => item.Category)
            .ThenBy(item => item.MusicId)
            .ThenBy(item => item.Path, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    bool complete = true;
    readonly Lazy<CutsceneDialogueIndex>? dialogueIndex;
    readonly Language language;
    readonly Dictionary<string, List<int>> bgmIds = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<uint, MusicReference> music = new();
    readonly ILookup<uint, MusicReference> musicByKey;

    public SoundCatalog(Session session, CancellationToken token, bool includeDialogue = false)
    {
        language = session.Language;
        if (includeDialogue)
            dialogueIndex = new(() => session.CutsceneDialogue(token));
        void ReadTable(IEnumerable<MusicReference> references)
        {
            try
            {
                foreach (var entry in references)
                {
                    token.ThrowIfCancellationRequested();
                    music.TryAdd(SC.Hash.Compute(entry.Path), entry);
                    if (!entry.Orchestrion)
                    {
                        if (!bgmIds.TryGetValue(entry.Path, out var ids))
                            bgmIds[entry.Path] = ids = [];
                        ids.Add(entry.RowId);
                    }
                }
            }
            catch (Exception error) when (error is not (OperationCanceledException or OutOfMemoryException))
            {
                complete = false;
                Settings.Log(error.Message);
            }
        }
        ReadTable(SoundPaths.OrchestrionMusic(session.GameData));
        ReadTable(SoundPaths.BackgroundMusic(session.GameData));
        musicByKey = music
            .Values.Where(entry => entry.Path.Contains('/'))
            .ToLookup(entry => SC.Hash.Compute(Path.GetFileName(entry.Path)));
    }

    public static async Task<SoundItem[]> LoadAsync(
        Session session,
        Settings settings,
        CancellationToken token,
        Action<string> report,
        bool forceScan,
        Action<int, int>? reportProgress = null
    )
    {
        token.ThrowIfCancellationRequested();
        var cache = SoundCatalogCache.Create(session, settings);
        if (!forceScan && cache != null && await cache.ReadAsync(session, token) is { } cached)
            return cached;

        var catalog = new SoundCatalog(session, token, includeDialogue: true);
        var items = catalog.Scan(session, settings, token, report, reportProgress);
        token.ThrowIfCancellationRequested();
        if (catalog.complete && cache != null && cache == SoundCatalogCache.Create(session, settings))
            await cache.SaveAsync(items, token);
        return items;
    }

    SoundItem[] Scan(
        Session session,
        Settings settings,
        CancellationToken token,
        Action<string> report,
        Action<int, int>? reportProgress
    )
    {
        var result = new List<SoundItem>();
        var packs = session.Archives.Where(IsSoundPack).ToArray();
        for (int index = 0; index < packs.Length; index++)
        {
            reportProgress?.Invoke(index, packs.Length);
            var info = packs[index];
            token.ThrowIfCancellationRequested();
            report(info.Name);
            Asset[] files;
            try
            {
                files = Asset.List(
                    session,
                    info,
                    settings.Database,
                    token,
                    settings.Paths is { Ready: true } paths ? paths.Feed() : null
                );
            }
            catch (Exception error) when (error is not (OperationCanceledException or OutOfMemoryException))
            {
                complete = false;
                Settings.Log(error.Message);
                files = Asset.List(session, info, "", token);
            }
            var pack = session.Packs.GetPack(info.Identifier, info.DVariant);
            var full = ClientInventory.FullHashes(pack, token);
            result.AddRange(ScanPack(info, files, full, token, report));
            AssetTypeCache.For(pack)?.Flush();
        }
        reportProgress?.Invoke(0, 0);
        AddMusicDetails(result, session, token);
        return result.ToArray();
    }

    static string PeriodLabel(MusicPeriod period) =>
        period switch
        {
            MusicPeriod.Day => UiText.Sounds_Day,
            MusicPeriod.Night => UiText.Sounds_Night,
            MusicPeriod.Battle => UiText.Sounds_Battle,
            MusicPeriod.Dawn => UiText.Sounds_Dawn,
            MusicPeriod.Dusk => UiText.Sounds_Dusk,
            _ => "",
        };

    void AddMusicDetails(List<SoundItem> items, Session session, CancellationToken token)
    {
        var assignments = new List<MapMusic>();
        try
        {
            foreach (var assignment in SoundPaths.MapAssignments(session.GameData))
            {
                token.ThrowIfCancellationRequested();
                assignments.Add(assignment);
            }
        }
        catch (Exception error) when (error is not (OperationCanceledException or OutOfMemoryException))
        {
            complete = false;
            Settings.Log(error.Message);
        }
        var maps = assignments.ToLookup(entry => entry.MusicId);
        var timings = new Dictionary<SoundItem, MusicTiming>();
        foreach (
            var item in items.Where(item => item.Category is SoundCategory.Orchestrion or SoundCategory.Bgm)
        )
        {
            token.ThrowIfCancellationRequested();
            try
            {
                if (
                    item.File.Open() is SC.FileDefault file
                    && MusicTiming.Read(file) is { } timing
                    && timing.Samples > 10L * timing.Rate
                )
                    timings[item] = timing;
            }
            catch (Exception error) when (error is not (OperationCanceledException or OutOfMemoryException))
            {
                complete = false;
                Settings.Log(error.Message);
            }
        }
        var rolls = timings
            .Where(pair => pair.Key.Category == SoundCategory.Orchestrion)
            .ToLookup(pair => pair.Value, pair => pair.Key);
        var songs = timings
            .Where(pair => pair.Key.Category == SoundCategory.Bgm)
            .ToLookup(pair => pair.Value);
        for (int index = 0; index < items.Count; index++)
        {
            var item = items[index];
            if (item.Category != SoundCategory.Bgm)
                continue;
            var ids = bgmIds.GetValueOrDefault(item.Path) ?? [];
            var locations = ids.SelectMany(id => maps[id])
                .Distinct()
                .GroupBy(entry => entry.Place)
                .Select(group =>
                {
                    var periods = string.Join(
                        "/",
                        group
                            .Select(entry => PeriodLabel(entry.Period))
                            .Where(label => label.Length > 0)
                            .Distinct()
                    );
                    return periods.Length == 0 ? group.Key : $"{group.Key} ({periods})";
                });
            string name = "";
            if (
                timings.TryGetValue(item, out var timing)
                && rolls[timing].Count() == 1
                && songs[timing].Count() == 1
            )
            {
                var roll = rolls[timing].First();
                if (music.TryGetValue(SC.Hash.Compute(roll.Path), out var reference))
                    name = reference.Name;
            }
            bool inferred = !string.IsNullOrWhiteSpace(name);
            var label = inferred ? "~ " + name : Path.GetFileName(item.Path);

            items[index] = item with
            {
                Name = label,
                Numbers = string.Join(", ", ids),
                Maps = string.Join("  /  ", locations),
                Inferred = inferred,
            };
        }
    }

    public IEnumerable<SoundItem> ScanPack(
        PackInfo info,
        Asset[] files,
        Dictionary<(byte, long), uint> full,
        CancellationToken token,
        Action<string> report
    )
    {
        string scope = VersionKey.Pack(info);
        if (info.Identifier.Type == "cut")
        {
            if (files.Length == 0)
                yield break;
            var subtitles = dialogueIndex?.Value.Match(files[0].Pack, language, token);
            foreach (var asset in files)
            {
                token.ThrowIfCancellationRequested();
                var line = subtitles?.GetValueOrDefault(SC.Pack.Identity(asset.Folder, asset.Key));
                if (
                    !asset.HasPlaceholder
                    && !asset.Path.Equals(line?.Path, StringComparison.OrdinalIgnoreCase)
                )
                    line = null;
                var file = asset.HasPlaceholder && line != null ? asset with { Path = line.Path } : asset;
                if (!file.ResolveDisplayPath().EndsWith(".scd", StringComparison.OrdinalIgnoreCase))
                    continue;
                // Some named voice variants are zero- or one-byte SqPack placeholders.
                // Unnamed files were already checked by ResolveDisplayPath.
                if (!file.HasPlaceholder && file.DetectExtension() != ".scd")
                    continue;
                bool dialogue =
                    file.Path.Contains("/sound/", StringComparison.OrdinalIgnoreCase)
                    && Path.GetFileName(file.Path).StartsWith("vo_", StringComparison.OrdinalIgnoreCase);
                yield return new(
                    file,
                    scope,
                    VersionKey.AssetId(file, full),
                    dialogue ? SoundCategory.Voice : SoundCategory.Effects,
                    line?.Speaker?.Name ?? Path.GetFileName(file.DisplayPath)
                )
                {
                    Dialogue = line,
                    Voice = dialogue ? SoundPaths.DescribeVoice(file.Path) : default,
                    CutsceneExpansion = dialogue ? info.Identifier.ExpansionKey : null,
                };
            }
            yield break;
        }

        foreach (var folder in files.GroupBy(file => file.Folder))
        {
            token.ThrowIfCancellationRequested();
            string? voice = null;
            if (folder.Key is uint hash)
                SoundPaths.VoiceFolders.TryGetValue(hash, out voice);
            var names = new Dictionary<uint, string>();
            if (voice != null)
            {
                report(voice);
                var missing = folder
                    .Where(file => file.HasPlaceholder)
                    .ToDictionary(
                        file => file.Key,
                        file => full.TryGetValue((file.Dat, file.Offset), out var id) ? (uint?)id : null
                    );
                names = SoundPaths.NumberedVoices(voice, missing, token);
            }
            foreach (var asset in folder)
            {
                token.ThrowIfCancellationRequested();
                var file = asset;
                MusicReference? reference = null;
                if (asset.Folder == null)
                    music.TryGetValue(asset.Key, out reference);
                else if (full.TryGetValue((asset.Dat, asset.Offset), out uint id))
                    music.TryGetValue(id, out reference);
                else
                    reference = musicByKey[asset.Key]
                        .FirstOrDefault(entry =>
                            SC.Hash.Compute(entry.Path[..entry.Path.LastIndexOf('/')]) == asset.Folder
                        );
                if (reference != null)
                    file = asset with { Path = reference.Path };
                else if (names.TryGetValue(asset.Key, out var name))
                    file = asset with { Path = name };
                if (!file.ResolveDisplayPath().EndsWith(".scd", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (file.HasPlaceholder && voice != null)
                    file = asset with { Path = $"{voice}/~{asset.Key:x8}.scd" };
                var category =
                    reference?.Orchestrion == true
                    || file.Path.Contains("/orchestrion/", StringComparison.OrdinalIgnoreCase)
                    || file.Folder == SC.Hash.Compute("music/ffxiv/orchestrion")
                        ? SoundCategory.Orchestrion
                    : voice != null
                    || file.Path.StartsWith("sound/voice/", StringComparison.OrdinalIgnoreCase)
                        ? SoundCategory.Voice
                    : reference != null || info.Identifier.Type == "music" ? SoundCategory.Bgm
                    : SoundCategory.Effects;
                string title = string.IsNullOrWhiteSpace(reference?.Name)
                    ? Path.GetFileName(file.DisplayPath)
                    : reference.Name;
                yield return new(file, scope, VersionKey.AssetId(file, full), category, title)
                {
                    Numbers = reference?.RowId.ToString() ?? "",
                    MusicId = category == SoundCategory.Bgm ? reference?.RowId ?? int.MaxValue : int.MaxValue,
                    Voice = category == SoundCategory.Voice ? SoundPaths.DescribeVoice(file.Path) : default,
                };
            }
        }
    }
}
