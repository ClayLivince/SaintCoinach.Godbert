using System.Globalization;
using Godbert.Reviews;
using Microsoft.Data.Sqlite;
using SaintCoinach.Paths;

namespace Godbert.Sounds;

// Sound snapshots retain physical archive keys for playback and export. Only history
// comparisons expand a known voice path into the keys used by other language packs.
sealed class VoiceComparison(CancellationToken token)
{
    sealed record Catalog(DateTime Modified, Dictionary<ulong, string> Paths);

    static readonly System.Collections.Concurrent.ConcurrentDictionary<
        (int Pack, bool Full),
        Catalog
    > catalogs = new();

    readonly Dictionary<(int Pack, bool Full), Catalog> activeCatalogs = new();

    // Shared snapshots do not carry the names recovered by NumberedVoices. Probe
    // only numbered series actually present in this catalog, never unrelated packs.
    static IEnumerable<string> VoiceNames(IEnumerable<string> names)
    {
        const string lineFolder = "sound/voice/vo_line/";
        HashSet<string> series = [];
        foreach (var name in names)
        {
            if (!name.EndsWith(".scd", StringComparison.Ordinal))
                continue;
            if (
                name.StartsWith(lineFolder, StringComparison.Ordinal)
                && name.Length > lineFolder.Length + 7
                && name[lineFolder.Length + 7] == '_'
                && name.AsSpan(lineFolder.Length, 7).IndexOfAnyExceptInRange('0', '9') < 0
            )
                series.Add(name[..(lineFolder.Length + 4)]);
            yield return name;
        }
        foreach (var prefix in series)
            for (int number = 0; number < 1000; number++)
                yield return $"{prefix}{number:D3}_ja.scd";
    }

    static ulong ArchiveKey(string path, bool full)
    {
        if (full)
            return Candidate.Hash(path);
        int slash = path.LastIndexOf('/');
        return ((ulong)Candidate.Hash(path.AsSpan(0, slash)) << 32) | Candidate.Hash(path.AsSpan(slash + 1));
    }

    Dictionary<ulong, string> IndexVariants(Dictionary<ulong, string> known, bool full)
    {
        // A localised recording can be anonymous in BOTH inventories. A named sibling
        // still gives us a candidate key. Keep this inference in memory only.
        var variants = new Dictionary<ulong, string>();
        foreach (var path in VoiceNames(known.Values))
        {
            token.ThrowIfCancellationRequested();
            using var siblings = LanguageScan.VoiceVariants(path).GetEnumerator();
            if (!siblings.MoveNext())
                continue;
            var canonical = siblings.Current;
            var first = ArchiveKey(canonical, full);
            if (variants.TryGetValue(first, out var indexed) && indexed == canonical)
                continue;
            do
            {
                ulong key = ArchiveKey(siblings.Current, full);
                if (known.TryGetValue(key, out var existing) && existing != siblings.Current)
                    continue;
                if (!variants.TryAdd(key, canonical) && variants[key] != canonical)
                    variants[key] = "";
            } while (siblings.MoveNext());
        }
        return variants;
    }

    string Resolve(string scope, string id, string caption)
    {
        int separator = caption.LastIndexOf("    ", StringComparison.Ordinal);
        string path = separator < 0 ? caption : caption[(separator + 4)..];
        if (path.Contains('/') && !path.Contains('~'))
            return path;
        // Shared inventories contain IDs only. Resolve them against the local catalog,
        // never infer a voice from an unrelated file with a similar display title.
        var packText = scope.Split('.')[0];
        if (
            !int.TryParse(packText, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int pack)
            || !ulong.TryParse(
                id.Replace("/", ""),
                NumberStyles.HexNumber,
                CultureInfo.InvariantCulture,
                out ulong key
            )
        )
            return "";
        bool full = !id.Contains('/');
        if (activeCatalogs.TryGetValue((pack, full), out var current))
            return current.Paths.GetValueOrDefault(key, "");
        var modified = File.GetLastWriteTimeUtc(HashListDatabase.BundledPath);
        if (!catalogs.TryGetValue((pack, full), out var catalog) || catalog.Modified != modified)
        {
            Dictionary<ulong, string> names = [];
            if (File.Exists(HashListDatabase.BundledPath))
            {
                try
                {
                    using var database = new SqliteConnection(
                        new SqliteConnectionStringBuilder
                        {
                            DataSource = HashListDatabase.BundledPath,
                            Mode = SqliteOpenMode.ReadOnly,
                            Pooling = false,
                        }.ToString()
                    );
                    database.Open();
                    names = IndexVariants(PathFeed.ReadLegacyDatabase(database, pack, full, token), full);
                }
                catch (SqliteException error)
                {
                    Workspace.Settings.Log(error.Message);
                    return "";
                }
            }
            catalogs[(pack, full)] = catalog = new Catalog(modified, names);
        }
        activeCatalogs[(pack, full)] = catalog;
        return catalog.Paths.GetValueOrDefault(key, "");
    }

    public IEnumerable<string> Alternatives(string scope, string id, string caption)
    {
        if (
            !scope.StartsWith("03", StringComparison.Ordinal)
            && !scope.StartsWith("07", StringComparison.Ordinal)
        )
            yield break;
        token.ThrowIfCancellationRequested();
        string path = Resolve(scope, id, caption);
        foreach (var variant in LanguageScan.VoiceVariants(path))
        {
            if (!id.Contains('/'))
                yield return Candidate.Hash(variant).ToString("x8");
            else
            {
                int slash = variant.LastIndexOf('/');
                yield return $"{Candidate.Hash(variant.AsSpan(0, slash)):x8}/{Candidate.Hash(variant.AsSpan(slash + 1)):x8}";
            }
        }
    }
}
