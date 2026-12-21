using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using SaintCoinach.Distribution;

namespace SaintCoinach.Paths;

public static class Publisher
{
    public static void Publish(
        string seed,
        string approved,
        string output,
        string keyFile,
        long sequence,
        string revision
    )
    {
        Directory.CreateDirectory(output);
        using var guard = File.Open(
            Path.Combine(output, "publish.lock"),
            FileMode.OpenOrCreate,
            FileAccess.ReadWrite,
            FileShare.None
        );
        using var signer = ECDsa.Create();
        signer.ImportFromPem(File.ReadAllText(keyFile));
        string manifest = Path.Combine(output, "manifest.json");
        var feed = new PathFeed(output, signer.ExportSubjectPublicKeyInfoPem(), output);
        if (File.Exists(manifest) && feed.Verify(File.ReadAllBytes(manifest)).Sequence >= sequence)
            throw new InvalidOperationException("Sequence must increase");
        if (!Directory.EnumerateFiles(seed, "*.txt").Any())
            throw new InvalidDataException("Empty bootstrap");
        var changes = new Dictionary<string, HashSet<string>>();
        foreach (string file in Directory.EnumerateFiles(approved, "*.json", SearchOption.AllDirectories))
        foreach (var c in Proposal.Parse(File.ReadAllBytes(file)).Paths)
        {
            if (!changes.TryGetValue(c.Pack, out var set))
                changes[c.Pack] = set = new(StringComparer.Ordinal);
            set.Add(c.Path);
        }
        var packs = Directory
            .EnumerateFiles(seed, "*.txt")
            .Select(f => Path.GetFileNameWithoutExtension(f))
            .Union(changes.Keys)
            .Order();
        List<Shard> shards = [];
        foreach (string pack in packs)
        {
            Candidate.ValidatePack(pack);
            var source = Path.Combine(seed, pack + ".txt");
            var paths = File.Exists(source)
                ? File.ReadLines(source).ToHashSet(StringComparer.Ordinal)
                : new(StringComparer.Ordinal);
            if (changes.TryGetValue(pack, out var add))
            {
                var keys = new Dictionary<ulong, string>();
                var full = new Dictionary<uint, string>();
                foreach (string s in add)
                {
                    int i = s.LastIndexOf('/');
                    ulong k = ((ulong)Candidate.Hash(s.AsSpan(0, i)) << 32) | Candidate.Hash(s.AsSpan(i + 1));
                    if (!keys.TryAdd(k, s) || !full.TryAdd(Candidate.Hash(s), s))
                        throw new InvalidDataException("Proposal collision " + s);
                }
                foreach (string s in paths)
                {
                    int i = s.LastIndexOf('/');
                    ulong k = ((ulong)Candidate.Hash(s.AsSpan(0, i)) << 32) | Candidate.Hash(s.AsSpan(i + 1));
                    if (
                        keys.TryGetValue(k, out var pair) && s != pair
                        || full.TryGetValue(Candidate.Hash(s), out var path) && s != path
                    )
                        throw new InvalidDataException("Seed collision " + s);
                }
                paths.UnionWith(add);
            }
            if (paths.Count == 0)
                continue;
            using var ms = new MemoryStream();
            using (var zip = new GZipStream(ms, CompressionLevel.Fastest, true))
            using (var w = new StreamWriter(zip, new UTF8Encoding(false), 65536) { NewLine = "\n" })
                foreach (string path in paths.Order(StringComparer.Ordinal))
                {
                    Candidate.ValidatePath(path);
                    w.WriteLine(path);
                }
            var bytes = ms.ToArray();
            var shard = new Shard(pack, PathFeed.Digest(bytes), bytes.Length, paths.Count);
            string asset = Path.Combine(output, shard.FileName());
            if (!File.Exists(asset) || PathFeed.Digest(File.ReadAllBytes(asset)) != shard.Sha256)
            {
                File.WriteAllBytes(asset + ".tmp", bytes);
                File.Move(asset + ".tmp", asset, true);
            }
            shards.Add(shard);
        }
        var release = new Release(1, sequence, revision, shards.ToArray());
        var signed = PathFeed.Sign(release, signer);
        feed.Verify(signed);
        File.WriteAllBytes(manifest + ".tmp", signed);
        File.Move(manifest + ".tmp", manifest, true);
        Console.WriteLine($"Release {sequence}, {shards.Count} packs, {shards.Sum(s => s.Count)} paths");
    }
}
