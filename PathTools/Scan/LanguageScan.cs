using System.Text.RegularExpressions;
using SC = SaintCoinach.IO;

namespace SaintCoinach.Paths;

public static partial class LanguageScan
{
    static readonly string[] Languages =
    [
        "ja",
        "en",
        "de",
        "fr",
        "chs",
        "cht",
        "tc",
        "ko",
        "kr",
        "kor",
        "krn",
        "chn",
        "jp",
        "cn",
        "tw",
    ];

    // Only replace whole language fields. A tag in "chsb" or "fringe" is unrelated.
    [GeneratedRegex(
        @"(?<=[/_.-])(ja|en|de|fr|chs|cht|tc|ko|kr|kor|krn|chn|jp|cn|tw)(?=[/_.-]|[0-9]+[_.])",
        RegexOptions.CultureInvariant
    )]
    private static partial Regex Marker();

    [GeneratedRegex(@"_(ja|en|de|fr|chs|cht|tc|ko|kr|kor|krn)(c?)\.scd$", RegexOptions.CultureInvariant)]
    private static partial Regex VoiceEnding();

    [GeneratedRegex(
        @"^(?<prefix>vo_npc)?(?<id>[0-9]{2,8})(?<end>_battle)?(?<lang>_)?\.scd$",
        RegexOptions.CultureInvariant
    )]
    private static partial Regex NumberedVoice();

    // Match recordings of the same line across releases. Never strip the cutscene,
    // actor, gender, clip number or other parts of the original file name.
    public static IEnumerable<string> VoiceVariants(string path)
    {
        if (!path.EndsWith(".scd", StringComparison.Ordinal) || path.Contains('~'))
            yield break;

        int slash = path.LastIndexOf('/');
        if (slash < 0)
            yield break;
        var folder = path[..slash];
        var file = path[(slash + 1)..];
        var ending = VoiceEnding().Match(file);
        if (folder.StartsWith("cut/", StringComparison.Ordinal))
        {
            if (
                !folder.Contains("/sound/", StringComparison.Ordinal)
                || !file.StartsWith("vo_", StringComparison.Ordinal)
                || !ending.Success
            )
                yield break;
            foreach (var language in Languages)
                yield return folder + "/" + file[..ending.Index] + "_" + language + ".scd";
            yield break;
        }

        if (!folder.StartsWith("sound/voice/vo_", StringComparison.Ordinal))
            yield break;
        int separator = folder.LastIndexOf('_');
        var family = Languages.Contains(folder[(separator + 1)..]) ? folder[..separator] : folder;
        if (family is "sound/voice/vo_emote" or "sound/voice/vo_battle" && !ending.Success)
        {
            yield return family + "/" + file;
            foreach (var language in Languages)
                yield return family + "_" + language + "/" + file;
            yield break;
        }
        if (!ending.Success)
            yield break;

        var stem = file[..ending.Index];
        foreach (var language in Languages)
        {
            var localized = "/" + stem + "_" + language;
            yield return family + localized + ".scd";
            if (family == "sound/voice/vo_battle")
            {
                // Chinese clients also store other languages in vo_battle_chs, with a trailing c.
                yield return family + "_chs" + localized + "c.scd";
                yield return family + "_chs" + localized + ".scd";
                yield return family + "_" + language + localized + ".scd";
            }
        }
    }

    // Fill only populated number series, in directories the installed index actually contains.
    // Emote names consist of a voice ID and a three-digit clip number.
    static IEnumerable<string> Gaps(string family, HashSet<string> files)
    {
        var series = new Dictionary<(string Prefix, int Width, string Suffix), HashSet<int>>();
        foreach (var name in files)
        {
            var m = NumberedVoice().Match(name);
            if (!m.Success)
                continue;
            var id = m.Groups["id"];
            int width = Math.Min(3, id.Length);
            var key = (name[..(id.Index + id.Length - width)], width, name[(id.Index + id.Length)..]);
            if (!series.TryGetValue(key, out var seen))
                series[key] = seen = [];
            seen.Add(int.Parse(id.Value.AsSpan(id.Length - width)));
        }
        foreach (var ((prefix, width, suffix), seen) in series)
        {
            if (seen.Count < 2)
                continue;
            int end = width == 2 ? 99 : 999;
            if (family.EndsWith("/vo_emote", StringComparison.Ordinal))
                end = Math.Min(end, seen.Max() + 16);
            for (int i = 0; i <= end; i++)
                if (!seen.Contains(i))
                    yield return prefix
                        + i.ToString("D" + width, System.Globalization.CultureInfo.InvariantCulture)
                        + suffix;
        }
    }

    // A localized folder can also change the filename convention. Learn each
    // folder's suffixes independently, including the extra c on CN battle voices.
    internal static IEnumerable<string> Expand(
        IEnumerable<string> names,
        CancellationToken token,
        Func<string, bool> directoryExists
    )
    {
        var voices = new Dictionary<string, HashSet<string>>();
        var variants = new Dictionary<string, HashSet<string>>();
        var templates = new HashSet<string>();
        var ambiguous = new Dictionary<string, string>();
        var icons = new HashSet<string>();
        var iconDirs = new Dictionary<string, string[]>();
        var neutral = new HashSet<string>();
        var localized = new HashSet<string>();
        foreach (var path in names)
        {
            token.ThrowIfCancellationRequested();
            if (
                path.StartsWith("sound/voice/", StringComparison.Ordinal)
                && path.EndsWith(".scd", StringComparison.Ordinal)
            )
            {
                int slash = path.LastIndexOf('/');
                string dir = path[..slash],
                    name = path[(slash + 1)..];
                int sep = dir.LastIndexOf('_');
                string family =
                    sep > dir.LastIndexOf('/') && Languages.Contains(dir[(sep + 1)..]) ? dir[..sep] : dir;
                if (!voices.TryGetValue(family, out var files))
                    voices[family] = files = [];
                if (!variants.TryGetValue(family, out var rules))
                    variants[family] = rules = [];
                var ending = VoiceEnding().Match(name);
                if (ending.Success)
                {
                    files.Add(name[..ending.Index] + "_.scd");
                    rules.Add(dir + "/" + ending.Groups[2].Value);
                }
                else
                    files.Add(name);
                rules.Add(dir + "/");
                continue;
            }
            int slashIndex = path.LastIndexOf('/');
            if (path.StartsWith("ui/icon/", StringComparison.Ordinal))
            {
                int bucketEnd = path.IndexOf('/', 8);
                if (bucketEnd < 0 || !path.EndsWith(".tex", StringComparison.Ordinal))
                    continue;
                string bucket = path[..bucketEnd];
                if (!iconDirs.TryGetValue(bucket, out var dirs))
                    iconDirs[bucket] = dirs = new[] { "ja", "en", "fr", "de", "chs", "cht", "ko", "kr", "tc" }
                        .Select(l => bucket + "/" + l)
                        .Where(directoryExists)
                        .ToArray();
                if (dirs.Length == 0)
                    continue;
                string icon = path[(slashIndex + 1)..].Replace("_hr1.tex", ".tex", StringComparison.Ordinal);
                if (!icons.Add(bucket + "/" + icon))
                    continue;
                foreach (var dir in dirs)
                {
                    yield return dir + "/" + icon;
                    yield return dir + "/" + icon[..^4] + "_hr1.tex";
                }
                continue;
            }
            bool ambiguousScope =
                path.StartsWith("bg/", StringComparison.Ordinal)
                || path.StartsWith("bgcommon/", StringComparison.Ordinal)
                || path.StartsWith("vfx/", StringComparison.Ordinal)
                || path.StartsWith("chara/", StringComparison.Ordinal);
            bool tagged = false;
            foreach (Match match in Marker().Matches(path))
            {
                tagged = true;
                string prefix = path[..match.Index],
                    suffix = path[(match.Index + match.Length)..];
                string key = prefix + "\0" + suffix;
                if (ambiguousScope && (ambiguous.TryAdd(key, match.Value) || ambiguous[key] == match.Value))
                    continue;
                if (!templates.Add(key))
                    continue;
                foreach (var lang in Languages)
                    yield return prefix + lang + suffix;
            }
            // Infer unmarked siblings only in folders with evidence for localized suffixes.
            if (
                path.StartsWith("ui/uld/", StringComparison.Ordinal)
                || path.StartsWith("sound/battle/", StringComparison.Ordinal)
                || path.StartsWith("common/", StringComparison.Ordinal)
                || path.StartsWith("exd/", StringComparison.Ordinal)
                || path.StartsWith("music/", StringComparison.Ordinal)
            )
            {
                int dot = path.LastIndexOf('.');
                if (dot <= slashIndex)
                    continue;
                if (tagged)
                    localized.Add(path[..slashIndex] + path[dot..]);
                else
                    neutral.Add(path);
            }
        }
        foreach (var name in neutral)
        {
            int dot = name.LastIndexOf('.');
            if (!localized.Contains(name[..name.LastIndexOf('/')] + name[dot..]))
                continue;
            int slot = name.AsSpan(0, dot).EndsWith("_hr1", StringComparison.Ordinal) ? dot - 4 : dot;
            foreach (string lang in Languages)
                yield return name[..slot] + "_" + lang + name[slot..];
        }
        foreach (var (family, files) in voices)
        {
            var rules = variants[family];
            // International folders may have no known localized counterpart yet.
            rules.Add(family + "/");
            if (rules.Any(r => r != family + "/"))
                foreach (string lang in Languages)
                    rules.Add(family + "_" + lang + "/");
            files.UnionWith(Gaps(family, files).ToArray());
            foreach (string rule in rules)
            {
                int split = rule.LastIndexOf('/') + 1;
                string folder = rule[..split],
                    tail = rule[split..];
                if (!directoryExists(folder[..^1]))
                    continue;
                foreach (string file in files)
                {
                    token.ThrowIfCancellationRequested();
                    if (file.EndsWith("_.scd", StringComparison.Ordinal))
                    {
                        foreach (string lang in Languages)
                            yield return folder + file[..^4] + lang + tail + ".scd";
                    }
                    else if (tail.Length == 0)
                        yield return folder + file;
                }
            }
        }
    }

    public static ScanResult Run(
        string game,
        string root,
        PathFeed feed,
        Action<string> log,
        CancellationToken token
    )
    {
        using var packs = PathImport.OpenClient(game);
        var local = feed.ApprovedPaths(token).ToLookup(c => c.Pack, c => c.Path);
        var batches = new List<Proposal>();
        foreach (var id in packs.InstalledPacks().Select(x => x.Identifier).Distinct())
        {
            token.ThrowIfCancellationRequested();
            string pack = $"{id.TypeKey:x2}{id.ExpansionKey:x2}{id.Number:x2}";
            var names = feed.ScanNames(pack, token).Concat(local[pack]);
            bool Present(string folder) =>
                packs
                    .InstalledVariants(id)
                    .Any(p =>
                        p.Source is not SC.IndexSource index
                        || index.Index.Directories.ContainsKey(SC.Hash.Compute(folder))
                    );
            // Index2-only installs cannot filter by folder. Probe the compact full-path
            // index before retaining strings, then leave all single-index hits pending.
            var variants = new Lazy<IReadOnlyList<SC.Pack>>(() => packs.InstalledVariants(id));
            var candidates = new HashSet<string>(StringComparer.Ordinal);
            foreach (var candidate in Expand(names, token, Present))
            {
                token.ThrowIfCancellationRequested();
                var archives = variants.Value;
                if (
                    archives.Count == 1
                    && archives[0].Source is SC.Index2Source full
                    && !full.Index.Files.ContainsKey(SC.Hash.Compute(candidate))
                )
                    continue;
                if (candidates.Add(candidate) && candidates.Count > 1_000_000)
                    throw new InvalidDataException("Too many language variants in " + pack);
            }
            if (candidates.Count == 0)
                continue;
            candidates.ExceptWith(local[pack]);
            feed.ExcludeKnown(pack, candidates, token);
            var fresh = new List<Candidate>();
            foreach (var path in candidates.Order(StringComparer.Ordinal))
            {
                token.ThrowIfCancellationRequested();
                if (path.Length > 512 || !packs.TryGetPack(path, out var archive) || !archive.Id.Equals(id))
                    continue;
                if (archive.TryConfirmPath(path, out _, out var proof))
                    fresh.Add(Candidate.Create(pack, path, proof));
            }
            foreach (var chunk in fresh.Chunk(1000))
                batches.Add(new(1, chunk));
            log($"{pack}: {fresh.Count:N0} confirmed of {candidates.Count:N0} language variants");
        }
        token.ThrowIfCancellationRequested();
        return batches.Count == 0 ? new(0, 0) : AutomaticReview.Apply(root, feed, batches, token);
    }
}
