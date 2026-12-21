using System.IO.Compression;
using System.Text;
using SC = SaintCoinach.IO;

namespace SaintCoinach.Paths;

public static class PathImport
{
    public const string ResLoggerUrl = "https://rl2.perchbird.dev/download/export/PathList.gz";
    const int MaxBytes = 256 * 1024 * 1024;
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(3) };

    public static async Task<ScanResult> Download(
        string game,
        string root,
        PathFeed feed,
        Action<string> log,
        CancellationToken token,
        HttpClient? client = null
    )
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromMinutes(4));
        using var response = await (client ?? Http)
            .GetAsync(ResLoggerUrl, HttpCompletionOption.ResponseHeadersRead, timeout.Token)
            .ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength > MaxBytes)
            throw new InvalidDataException("Path list too large");
        using var stream = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
        string temp = Path.GetTempFileName();
        try
        {
            await using (var file = File.Create(temp))
            {
                byte[] buffer = new byte[65536];
                int n;
                while ((n = await stream.ReadAsync(buffer, timeout.Token).ConfigureAwait(false)) > 0)
                {
                    if (file.Length + n > MaxBytes)
                        throw new InvalidDataException("Path list too large");
                    await file.WriteAsync(buffer.AsMemory(0, n), timeout.Token).ConfigureAwait(false);
                }
            }
            return Import(game, root, feed, Lines(temp, true, token), log, token);
        }
        finally
        {
            File.Delete(temp);
        }
    }

    public static IEnumerable<string> Lines(string file, bool gzip, CancellationToken token)
    {
        using var input = File.OpenRead(file);
        if (input.Length > MaxBytes)
            throw new InvalidDataException("Path list too large");
        using Stream data = gzip ? new GZipStream(input, CompressionMode.Decompress) : input;
        using var reader = new StreamReader(data, new UTF8Encoding(false, true));
        var line = new StringBuilder();
        int length = 0;
        for (int c; (c = reader.Read()) >= 0; )
        {
            if (++length > MaxBytes)
                throw new InvalidDataException("Expanded path list too large");
            if (c == '\n')
            {
                token.ThrowIfCancellationRequested();
                yield return line.ToString();
                line.Clear();
            }
            else if (line.Length > 1024)
                throw new InvalidDataException("Path list line too long");
            else
                line.Append((char)c);
        }
        if (line.Length > 0)
            yield return line.ToString();
    }

    internal static SC.PackCollection OpenClient(string game)
    {
        string sqpack = SC.PackCollection.ResolveDataDirectory(game);
        return new SC.PackCollection(sqpack);
    }

    public static ScanResult Import(
        string game,
        string root,
        PathFeed feed,
        IEnumerable<string> paths,
        Action<string> log,
        CancellationToken token
    )
    {
        using var packs = OpenClient(game);
        var installed = packs.InstalledPacks().Select(x => x.Identifier).ToHashSet();
        var groups = new Dictionary<string, HashSet<string>>();
        int total = 0,
            valid = 0,
            skipped = 0;
        foreach (string raw in paths)
        {
            token.ThrowIfCancellationRequested();
            if (++total > 5_000_000)
                throw new InvalidDataException("Too many paths");
            string path = raw.Trim().ToLowerInvariant();
            if (path.Length == 0 || path.StartsWith('#'))
                continue;
            try
            {
                Candidate.ValidatePath(path);
            }
            catch (InvalidDataException)
            {
                skipped++;
                continue;
            }
            if (!SC.PackIdentifier.TryGet(path, out var id))
            {
                skipped++;
                continue;
            }
            valid++;
            if (!installed.Contains(id))
                continue;
            string key = $"{id.TypeKey:x2}{id.ExpansionKey:x2}{id.Number:x2}";
            if (!groups.TryGetValue(key, out var group))
                groups[key] = group = new(StringComparer.Ordinal);
            group.Add(path);
        }
        if (valid == 0)
            throw new InvalidDataException("No valid game paths in source");
        log($"Read {valid:N0} paths, skipped {skipped:N0} invalid entries. Checking installed packs.");
        List<Proposal> batches = [];
        foreach (var (pack, group) in groups.OrderBy(x => x.Key))
        {
            feed.ExcludeKnown(pack, group, token);
            if (group.Count == 0)
            {
                group.TrimExcess();
                continue;
            }
            var fresh = new List<Candidate>();
            foreach (var path in group.Order(StringComparer.Ordinal))
            {
                token.ThrowIfCancellationRequested();
                if (
                    packs.TryGetPack(path, out var archive)
                    && archive.TryConfirmPath(path, out _, out var proof)
                )
                    fresh.Add(Candidate.Create(pack, path, proof));
            }
            foreach (var chunk in fresh.Chunk(1000))
                batches.Add(new(1, chunk));
            log($"{pack}: {fresh.Count:N0} confirmed of {group.Count:N0} unknown names");
            group.Clear();
            group.TrimExcess();
        }
        token.ThrowIfCancellationRequested();
        return batches.Count == 0 ? new(0, 0) : AutomaticReview.Apply(root, feed, batches, token);
    }
}
