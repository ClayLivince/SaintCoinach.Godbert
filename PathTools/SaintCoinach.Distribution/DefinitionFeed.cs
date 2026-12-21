using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace SaintCoinach.Distribution;

public sealed record DefinitionFeed(string Location, string PublicKey, string Cache, Action<string> Validate)
    : SignedFeed(Location, PublicKey, Cache)
{
    protected override void ValidatePack(string pack)
    {
        if (pack != "definitions")
            throw new InvalidDataException("Expected a definitions release");
    }

    public static bool ValidName(string path) =>
        Regex.IsMatch(path, @"\A(?:(?:layouts|config)/)?[A-Za-z0-9_][A-Za-z0-9_.-]*\.json\z");

    public static SortedDictionary<string, byte[]> ReadTree(string folder)
    {
        var files = new SortedDictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var sub in new[] { "", "layouts", "config" })
        {
            var dir = Path.Combine(folder, sub);
            if (!Directory.Exists(dir))
                continue;
            if (File.GetAttributes(dir).HasFlag(FileAttributes.ReparsePoint))
                throw new IOException(dir);
            foreach (var file in Directory.EnumerateFiles(dir, "*.json"))
            {
                var name = Path.GetRelativePath(folder, file).Replace('\\', '/');
                if (!ValidName(name) || File.GetAttributes(file).HasFlag(FileAttributes.ReparsePoint))
                    throw new IOException(name);
                files.Add(name, File.ReadAllBytes(file));
            }
        }
        if (!files.ContainsKey("Item.json"))
            throw new InvalidDataException("Missing Item.json");
        return files;
    }

    protected override void ValidateAsset(Shard shard, byte[] data, CancellationToken token)
    {
        using var zip = new ZipArchive(new MemoryStream(data));
        long total = 0;
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (zip.Entries.Count != shard.Count)
            throw new InvalidDataException("Invalid ZIP entry count");
        foreach (var entry in zip.Entries)
        {
            token.ThrowIfCancellationRequested();
            if (
                !ValidName(entry.FullName)
                || !paths.Add(entry.FullName)
                || entry.Length > 4194304
                || (total += entry.Length) > 67108864
            )
                throw new InvalidDataException("Invalid definition entry " + entry.FullName);
        }
    }

    public string Folder(Release r) => Path.Combine(Cache, "trees", r.Shards.Single().Sha256);

    public void CheckInstalled(Release r, CancellationToken token) => Prepare(r, token);

    protected override void Prepare(Release r, CancellationToken token)
    {
        var shard = r.Shards.Single();
        var bytes = File.ReadAllBytes(Path.Combine(Cache, shard.FileName()));
        if (Digest(bytes) != shard.Sha256)
            throw new InvalidDataException("Bad definition ZIP");
        ValidateAsset(shard, bytes, token);
        var dir = Folder(r);
        using var zip = new ZipArchive(new MemoryStream(bytes));
        if (Directory.Exists(dir))
        {
            var tree = ReadTree(dir);
            if (tree.Count != zip.Entries.Count)
                throw new InvalidDataException("Modified cache");
            foreach (var e in zip.Entries)
            {
                using var input = e.Open();
                if (
                    !tree.TryGetValue(e.FullName, out var file)
                    || file.Length != e.Length
                    || !SHA256.HashData(input).SequenceEqual(SHA256.HashData(file))
                )
                    throw new InvalidDataException("Modified cache: " + e.FullName);
            }
            Validate(dir);
            return;
        }
        var temp = dir + "." + Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(temp);
        try
        {
            zip.ExtractToDirectory(temp);
            Validate(temp);
            token.ThrowIfCancellationRequested();
            Directory.Move(temp, dir);
        }
        finally
        {
            if (Directory.Exists(temp))
                Directory.Delete(temp, true);
        }
    }

    public Release Publish(string folder, string privatePem, string revision, long? sequence = null)
    {
        if (!Path.IsPathFullyQualified(Location))
            throw new IOException("Select a local output folder");
        Directory.CreateDirectory(Location);
        using var guard = File.Open(
            Path.Combine(Location, "publish.lock"),
            FileMode.OpenOrCreate,
            FileAccess.ReadWrite,
            FileShare.None
        );
        using var signer = ECDsa.Create();
        signer.ImportFromPem(privatePem);
        var manifest = Path.Combine(Location, "manifest.json");
        long last = File.Exists(manifest) ? Verify(File.ReadAllBytes(manifest)).Sequence : 0;
        long next = sequence ?? checked(last + 1);
        if (next <= last)
            throw new InvalidOperationException("Release must advance");
        var files = ReadTree(folder);
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, true))
            foreach (var (path, file) in files)
            {
                var entry = zip.CreateEntry(path);
                entry.LastWriteTime = new DateTimeOffset(2000, 1, 1, 0, 0, 0, TimeSpan.Zero);
                using var output = entry.Open();
                output.Write(file);
            }
        var data = stream.ToArray();
        var shard = new Shard("definitions", Digest(data), data.Length, files.Count);
        var release = new Release(1, next, revision, [shard]);
        var signed = Sign(release, signer);
        Verify(signed);
        ValidateAsset(shard, data, default);
        var temp = Path.Combine(Cache, "verify-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            ZipFile.ExtractToDirectory(new MemoryStream(data), temp);
            Validate(temp);
        }
        finally
        {
            Directory.Delete(temp, true);
        }
        Atomic(Path.Combine(Location, shard.FileName()), data);
        Atomic(manifest, signed);
        return release;
    }
}
