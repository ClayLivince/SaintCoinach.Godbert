using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SaintCoinach.Distribution;

public sealed record Shard(string Pack, string Sha256, int Size, int Count)
{
    public string FileName() => $"{Pack}-{Sha256}." + (Pack == "definitions" ? "zip" : "gz");
}

public sealed record Release(int SchemaVersion, long Sequence, string Revision, Shard[] Shards);

public sealed record Envelope(string Data, string Signature);

public abstract record SignedFeed(string Location, string PublicKey, string Cache)
{
    static readonly HttpClient Client = new() { Timeout = TimeSpan.FromMinutes(3) };

    static SignedFeed() => Client.DefaultRequestHeaders.UserAgent.ParseAdd("SaintCoinach.Distribution/1.0");

    public string Current => Path.Combine(Cache, "current.json");
    public string Previous => Path.Combine(Cache, "previous.json");

    public static string Digest(byte[] data) => Convert.ToHexStringLower(SHA256.HashData(data));

    public static byte[] Sign(Release release, ECDsa key)
    {
        var data = JsonSerializer.SerializeToUtf8Bytes(release);
        return JsonSerializer.SerializeToUtf8Bytes(
            new Envelope(
                Convert.ToBase64String(data),
                Convert.ToBase64String(key.SignData(data, HashAlgorithmName.SHA256))
            )
        );
    }

    public Release Verify(byte[] bytes)
    {
        var envelope = JsonSerializer.Deserialize<Envelope>(bytes)!;
        byte[] data = Convert.FromBase64String(envelope.Data);
        using var key = ECDsa.Create();
        key.ImportFromPem(PublicKey);
        if (!key.VerifyData(data, Convert.FromBase64String(envelope.Signature), HashAlgorithmName.SHA256))
            throw new CryptographicException("Untrusted release");
        var r = JsonSerializer.Deserialize<Release>(data)!;
        if (
            r.SchemaVersion != 1
            || r.Sequence < 1
            || r.Shards.Length is 0 or > 512
            || r.Shards.Select(s => s.Pack).Distinct().Count() != r.Shards.Length
        )
            throw new InvalidDataException("Invalid release");
        foreach (var s in r.Shards)
        {
            ValidatePack(s.Pack);
            if (
                !Regex.IsMatch(s.Sha256, @"\A[a-f0-9]{64}\z")
                || s.Count is < 1 or > 3000000
                || s.Size is < 1 or > 64000000
            )
                throw new InvalidDataException("Invalid shard");
        }
        return r;
    }

    public Release? Installed() => File.Exists(Current) ? Verify(File.ReadAllBytes(Current)) : null;

    async Task<byte[]> Fetch(string name, int max, CancellationToken token)
    {
        if (Path.IsPathFullyQualified(Location))
        {
            string path = Path.Combine(Location, name);
            if (new FileInfo(path).Length > max)
                throw new InvalidDataException("File too large");
            return await File.ReadAllBytesAsync(path, token);
        }
        if (
            !Uri.TryCreate(Location.TrimEnd('/') + "/" + name, UriKind.Absolute, out var uri)
            || uri.UserInfo != ""
            || uri.Query != ""
            || uri.Fragment != ""
        )
            throw new InvalidDataException("Invalid feed URL");
        if (
            (
                uri.Scheme != "https"
                || uri.Host != "github.com"
                || !uri.IsDefaultPort
                || !Regex.IsMatch(
                    uri.AbsolutePath,
                    @"^/[\w.-]+/[\w.-]+/releases/(latest/download|download/[\w.-]+)/[\w.-]+$"
                )
            )
        )
            throw new InvalidDataException("Expected a GitHub release or absolute local feed directory");
        using var response = await Client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, token);
        response.EnsureSuccessStatusCode();
        await using var input = await response.Content.ReadAsStreamAsync(token);
        using var output = new MemoryStream();
        byte[] chunk = new byte[65536];
        int size;
        while ((size = await input.ReadAsync(chunk, token)) > 0)
        {
            if (output.Length + size > max)
                throw new InvalidDataException("Download too large");
            output.Write(chunk, 0, size);
        }
        return output.ToArray();
    }

    internal static void Atomic(string path, byte[] bytes)
    {
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temp, bytes);
            File.Move(temp, path, true);
        }
        finally
        {
            File.Delete(temp);
        }
    }

    FileStream Lock()
    {
        Directory.CreateDirectory(Cache);
        return File.Open(
            Path.Combine(Cache, ".update"),
            FileMode.OpenOrCreate,
            FileAccess.ReadWrite,
            FileShare.None
        );
    }

    public async Task<Release> Update(CancellationToken token = default, IProgress<string>? progress = null)
    {
        using var guard = Lock();
        byte[] manifest = await Fetch("manifest.json", 262144, token);
        var next = Verify(manifest);
        Release? old = Installed();
        if (
            old != null
            && (
                next.Sequence < old.Sequence
                || next.Sequence == old.Sequence
                    && JsonSerializer.Serialize(next) != JsonSerializer.Serialize(old)
            )
        )
            throw new InvalidDataException("Downgrade or conflicting version");
        foreach (var s in next.Shards)
        {
            token.ThrowIfCancellationRequested();
            string path = Path.Combine(Cache, s.FileName());
            if (
                File.Exists(path)
                && new FileInfo(path).Length == s.Size
                && Digest(await File.ReadAllBytesAsync(path, token)) == s.Sha256
            )
                continue;
            progress?.Report("Downloading " + s.Pack);
            var bytes = await Fetch(s.FileName(), s.Size, token);
            if (bytes.Length != s.Size || Digest(bytes) != s.Sha256)
                throw new InvalidDataException("Checksum failed");
            ValidateAsset(s, bytes, token);
            Atomic(path, bytes);
        }
        token.ThrowIfCancellationRequested();
        Prepare(next, token);
        if (old != null && old.Sequence != next.Sequence)
            Atomic(Previous, File.ReadAllBytes(Current));
        Atomic(Current, manifest);
        return next;
    }

    public Release Rollback()
    {
        using var guard = Lock();
        var bytes = File.ReadAllBytes(Previous);
        var previous = Verify(bytes);
        foreach (var s in previous.Shards)
            if (Digest(File.ReadAllBytes(Path.Combine(Cache, s.FileName()))) != s.Sha256)
                throw new InvalidDataException("Rollback data damaged");
        Prepare(previous, default);
        var old = File.ReadAllBytes(Current);
        Atomic(Current, bytes);
        Atomic(Previous, old);
        return previous;
    }

    protected abstract void ValidatePack(string pack);

    protected abstract void ValidateAsset(Shard shard, byte[] data, CancellationToken token);

    protected virtual void Prepare(Release release, CancellationToken token) { }
}
