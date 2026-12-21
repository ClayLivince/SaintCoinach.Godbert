using System.IO.Compression;
using System.Text;
using SaintCoinach.Distribution;

namespace SaintCoinach.Paths;

public sealed record PathFeed(string Location, string PublicKey, string Cache)
    : SignedFeed(Location, PublicKey, Cache)
{
    public string? TextRoot { get; init; }

    public static PathFeed FromCheckout(string root)
    {
        var folder = Path.Combine(root, "Paths");
        if (!Directory.Exists(folder) || !Directory.EnumerateFiles(folder, "*.txt").Any())
            throw new InvalidDataException("Missing Paths/*.txt in checkout");
        return new PathFeed(root, "", folder) { TextRoot = root };
    }

    static IEnumerable<string> TextLines(string root, string pack, CancellationToken ct)
    {
        Candidate.ValidatePack(pack);
        var file = Path.Combine(root, "Paths", pack + ".txt");
        if (File.Exists(file))
        {
            if (File.GetAttributes(file).HasFlag(FileAttributes.ReparsePoint))
                throw new IOException(file);
            string? last = null;
            foreach (var line in File.ReadLines(file))
            {
                ct.ThrowIfCancellationRequested();
                Candidate.ValidatePath(line);
                if (string.CompareOrdinal(last, line) >= 0)
                    throw new InvalidDataException("Unsorted paths: " + pack);
                yield return last = line;
            }
        }
        var proposals = Path.Combine(root, "proposals");
        if (!Directory.Exists(proposals))
            yield break;
        foreach (var path in Directory.EnumerateFiles(proposals, "*.json"))
        {
            ct.ThrowIfCancellationRequested();
            var info = new FileInfo(path);
            if (info.Length > 1048576 || info.Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new IOException(path);
            foreach (var entry in Proposal.Parse(File.ReadAllBytes(path)).Paths)
                if (entry.Pack == pack)
                    yield return entry.Path;
        }
    }

    protected override void ValidatePack(string pack) => Candidate.ValidatePack(pack);

    protected override void ValidateAsset(Shard shard, byte[] data, CancellationToken token)
    {
        foreach (var _ in Lines(shard, data, token)) { }
    }

    public static IEnumerable<string> Lines(Shard shard, byte[] bytes, CancellationToken token)
    {
        if (bytes.Length != shard.Size || Digest(bytes) != shard.Sha256)
            throw new InvalidDataException("Path checksum failed: " + shard.Pack);
        using var gz = new GZipStream(new MemoryStream(bytes), CompressionMode.Decompress);
        using var reader = new StreamReader(gz, Encoding.UTF8, false, 65536);
        int count = 0;
        long total = 0;
        string? prior = null;
        while (reader.ReadLine() is { } line)
        {
            if ((++count & 4095) == 0)
                token.ThrowIfCancellationRequested();
            if (
                count > shard.Count
                || (total += line.Length) > 256000000
                || string.CompareOrdinal(prior, line) >= 0
            )
                throw new InvalidDataException("Invalid path sort or size");
            Candidate.ValidatePath(line);
            yield return prior = line;
        }
        if (count != shard.Count)
            throw new InvalidDataException("Record count mismatch");
    }

    public IEnumerable<string> Read(string pack, CancellationToken ct = default)
    {
        if (TextRoot != null)
            return TextLines(TextRoot, pack, ct).Distinct(StringComparer.Ordinal);
        var shard = Installed()?.Shards.SingleOrDefault(s => s.Pack == pack);
        return shard == null
            ? []
            : Lines(shard, File.ReadAllBytes(Path.Combine(Cache, shard.FileName())), ct);
    }

    // Local opt-in for freshly verified paths on clients that ship only one index.
    public bool AcceptSingleIndex { get; init; }

    // Keep the public baseline independent of local decisions for future comparisons and PRs.
    public string? LocalApprovals { get; init; }

    public IEnumerable<Candidate> ApprovedPaths(CancellationToken ct)
    {
        if (LocalApprovals == null || !Directory.Exists(LocalApprovals))
            yield break;
        foreach (var file in Directory.EnumerateFiles(LocalApprovals, "*.json"))
        {
            ct.ThrowIfCancellationRequested();
            var info = new FileInfo(file);
            if (info.Length > 1048576 || info.Attributes.HasFlag(FileAttributes.ReparsePoint))
                continue;
            var bytes = File.ReadAllBytes(file);
            if (Review.Id(bytes) != Path.GetFileNameWithoutExtension(file))
                continue;
            foreach (var c in Proposal.Parse(bytes).Paths)
                yield return c;
        }
    }

    public IEnumerable<string> ScanNames(string pack, CancellationToken ct) =>
        TextRoot == null ? Read(pack, ct) : TextLines(TextRoot, pack, ct);

    public void ExcludeKnown(string pack, HashSet<string> candidates, CancellationToken ct)
    {
        var names = ScanNames(pack, ct);
        foreach (string name in names)
        {
            candidates.Remove(name);
            if (candidates.Count == 0)
                break;
        }
    }

    public Dictionary<ulong, string> Resolve(string pack, bool index2, CancellationToken ct)
    {
        Dictionary<ulong, string> names = [];
        foreach (
            var path in Read(pack, ct)
                .Concat(ApprovedPaths(ct).Where(c => c.Pack == pack).Select(c => c.Path))
        )
        {
            int slash = path.LastIndexOf('/');
            ulong key = index2
                ? Candidate.Hash(path)
                : ((ulong)Candidate.Hash(path.AsSpan(0, slash)) << 32)
                    | Candidate.Hash(path.AsSpan(slash + 1));
            if (!names.TryAdd(key, path) && names[key] != path)
                names[key] = "";
        }
        return WithoutConflicts(names);
    }

    static Dictionary<ulong, string> WithoutConflicts(Dictionary<ulong, string> names)
    {
        foreach (var key in names.Where(p => p.Value.Length == 0).Select(p => p.Key).ToArray())
            names.Remove(key);
        return names;
    }

    // A caller-owned read-only SQLite connection keeps the provider out of the paths library.
    public static Dictionary<ulong, string> ReadLegacyDatabase(
        System.Data.Common.DbConnection connection,
        int pack,
        bool fullHashes,
        CancellationToken token
    )
    {
        var names = new Dictionary<ulong, string>();
        using (var cache = connection.CreateCommand())
        {
            cache.CommandText = "PRAGMA mmap_size=536870912; PRAGMA cache_size=-32768;";
            cache.ExecuteNonQuery();
        }
        using var cmd = connection.CreateCommand();
        cmd.CommandText =
            "SELECT p.fullhash,p.folderhash,p.filehash,d.text,f.text FROM fullpaths p JOIN folders d ON d.id=p.folder JOIN filenames f ON f.id=p.file WHERE p.indexid=$pack";
        var parameter = cmd.CreateParameter();
        parameter.ParameterName = "$pack";
        parameter.Value = pack;
        cmd.Parameters.Add(parameter);
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            token.ThrowIfCancellationRequested();
            string path = reader.GetString(3) + "/" + reader.GetString(4);
            ulong key = !fullHashes
                ? ((ulong)(uint)reader.GetInt64(1) << 32) | (uint)reader.GetInt64(2)
                : (uint)reader.GetInt64(0);
            if (names.TryGetValue(key, out var existing) && existing != path)
                names[key] = "";
            else
                names.TryAdd(key, path);
        }
        return WithoutConflicts(names);
    }
}
