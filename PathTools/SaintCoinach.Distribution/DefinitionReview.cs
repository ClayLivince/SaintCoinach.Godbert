using System.Text.Json;
using System.Text.RegularExpressions;
using static SaintCoinach.Distribution.SignedFeed;

namespace SaintCoinach.Distribution;

public sealed record Change(string File, string? Before, byte[] Content);

public sealed record Submission(string Branch, string Message, Change[] Changes);

public sealed class DefinitionReview(string root, Action<string> validate)
{
    string At(params string[] names) => Path.Combine([root, .. names]);

    static string Id(string id) =>
        Regex.IsMatch(id, @"\A[a-f0-9]{64}\z") ? id : throw new InvalidDataException("Invalid ID");

    public string Head => Id(File.ReadAllText(At("HEAD")));
    public string Current => Version(Head);

    public string Version(string id) => At("versions", Id(id));

    public IEnumerable<string> Branches() =>
        Directory.Exists(At("work"))
            ? Directory
                .EnumerateDirectories(At("work"))
                .Select(x => Path.GetFileName(x))
                .Where(n => File.Exists(At("bases", n)))
            : [];

    public string Work(string branch)
    {
        if (!Regex.IsMatch(branch, @"\A[A-Za-z0-9_][A-Za-z0-9_.-]{0,63}\z") || branch.EndsWith('.'))
            throw new ArgumentException("Use a short branch name without slashes");
        return At("work", branch);
    }

    FileStream Lock()
    {
        Directory.CreateDirectory(root);
        return File.Open(At("review.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    }

    static void SaveTree(string path, IEnumerable<KeyValuePair<string, byte[]>> tree)
    {
        string tmp = path + "." + Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(tmp);
        try
        {
            foreach (var (name, data) in tree)
            {
                var file = Path.Combine(tmp, name);
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                using var stream = File.Open(file, FileMode.CreateNew);
                stream.Write(data);
            }
            Directory.Move(tmp, path);
        }
        finally
        {
            if (Directory.Exists(tmp))
                Directory.Delete(tmp, true);
        }
    }

    public static string Fingerprint(IEnumerable<KeyValuePair<string, byte[]>> tree) =>
        Digest(JsonSerializer.SerializeToUtf8Bytes(tree.Select(f => new { f.Key, Hash = Digest(f.Value) })));

    public void Initialize(string source)
    {
        using var guard = Lock();
        if (File.Exists(At("HEAD")))
            return;
        var tree = DefinitionFeed.ReadTree(source);
        var hash = Fingerprint(tree);
        var path = At("versions", hash);
        if (!Directory.Exists(path))
            SaveTree(path, tree);
        validate(path);
        if (Fingerprint(DefinitionFeed.ReadTree(path)) != hash)
            throw new IOException("Baseline changed");
        Atomic(At("HEAD"), System.Text.Encoding.ASCII.GetBytes(hash));
    }

    public string Checkout(string branch)
    {
        using var guard = Lock();
        var work = Work(branch);
        if (!Directory.Exists(work))
        {
            AtomicBase(branch);
            SaveTree(work, DefinitionFeed.ReadTree(Current));
        }
        return work;
    }

    void AtomicBase(string branch)
    {
        Directory.CreateDirectory(At("bases"));
        Atomic(At("bases", branch), File.ReadAllBytes(At("HEAD")));
    }

    public string Sync(string branch)
    {
        using var guard = Lock();
        var path = Work(branch);
        string origin = Id(File.ReadAllText(At("bases", branch)));
        if (origin == Head)
            return path;
        var original = DefinitionFeed.ReadTree(Version(origin));
        var upstream = DefinitionFeed.ReadTree(Current);
        var local = DefinitionFeed.ReadTree(path);
        if (Fingerprint(original) != origin || Fingerprint(upstream) != Head)
            throw new IOException("Damaged base");
        if (original.Keys.Except(local.Keys).Any())
            throw new IOException("Working copy has deletions");
        var incoming = new List<string>();
        foreach (var (name, bytes) in upstream)
        {
            original.TryGetValue(name, out var old);
            local.TryGetValue(name, out var actual);
            if (bytes.AsSpan().SequenceEqual(old) || bytes.AsSpan().SequenceEqual(actual))
                continue;
            if (!actual.AsSpan().SequenceEqual(old))
                throw new IOException("Both sides modified " + name + ". Resolve before syncing.");
            incoming.Add(name);
        }
        foreach (var name in incoming)
        {
            var file = Path.Combine(path, name);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            if (
                File.Exists(file)
                && (!local.TryGetValue(name, out var saved) || !saved.SequenceEqual(File.ReadAllBytes(file)))
            )
                throw new IOException("Concurrent edit: " + name);
            Atomic(file, upstream[name]);
        }
        AtomicBase(branch);
        return path;
    }

    public Submission Compare(string branch, string message)
    {
        _ = Work(branch);
        var origin = Id(File.ReadAllText(At("bases", branch)));
        var before = DefinitionFeed.ReadTree(At("versions", origin));
        if (Fingerprint(before) != origin)
            throw new IOException("Baseline changed");
        var after = DefinitionFeed.ReadTree(Work(branch));
        if (before.Keys.Except(after.Keys).Any())
            throw new IOException("Deletion requires a separate maintainer review");
        return new(
            branch,
            message,
            after
                .Where(f => !before.TryGetValue(f.Key, out var old) || !old.SequenceEqual(f.Value))
                .Select(f => new Change(
                    f.Key,
                    before.TryGetValue(f.Key, out var old) ? Digest(old) : null,
                    f.Value
                ))
                .ToArray()
        );
    }

    public static Submission Parse(byte[] data)
    {
        if (data.Length > 8388608)
            throw new InvalidDataException("Submission exceeds 8 MiB");
        var p = JsonSerializer.Deserialize<Submission>(data) ?? throw new InvalidDataException();
        if (
            string.IsNullOrWhiteSpace(p.Message)
            || p.Message.Length > 512
            || p.Changes.Length is 0 or > 500
            || p.Changes.Select(c => c.File).Distinct(StringComparer.OrdinalIgnoreCase).Count()
                != p.Changes.Length
        )
            throw new InvalidDataException("Expected a message and 1 to 500 distinct files");
        foreach (var c in p.Changes)
        {
            if (!DefinitionFeed.ValidName(c.File) || c.Content.Length > 4194304)
                throw new InvalidDataException(c.File);
            if (c.Before != null)
                Id(c.Before);
            using var json = JsonDocument.Parse(c.Content);
        }
        return p;
    }

    public string Submit(byte[] data)
    {
        Parse(data);
        using var guard = Lock();
        string id = Digest(data);
        if (File.Exists(At("decisions", id + ".json")))
            throw new IOException("Already reviewed");
        Directory.CreateDirectory(At("queue"));
        Atomic(At("queue", id + ".json"), data);
        return id;
    }

    public IEnumerable<string> Pending() =>
        Directory.Exists(At("queue"))
            ? Directory
                .EnumerateFiles(At("queue"), "*.json")
                .Select(f => Id(Path.GetFileNameWithoutExtension(f)))
                .Where(id => !File.Exists(At("decisions", id + ".json")))
            : [];

    public Submission Load(string id)
    {
        var data = File.ReadAllBytes(At("queue", Id(id) + ".json"));
        if (Digest(data) != id)
            throw new IOException("Submission changed");
        return Parse(data);
    }

    public string Verify(Submission p)
    {
        Parse(JsonSerializer.SerializeToUtf8Bytes(p));
        var tree = DefinitionFeed.ReadTree(Current);
        if (Fingerprint(tree) != Head)
            throw new IOException("Review tree modified");
        foreach (var c in p.Changes)
        {
            if (!DefinitionFeed.ValidName(c.File))
                throw new InvalidDataException(c.File);
            if ((tree.TryGetValue(c.File, out var old) ? Digest(old) : null) != c.Before)
                throw new InvalidDataException("Base changed. Rebase " + c.File);
            tree[c.File] = c.Content;
        }
        var hash = Fingerprint(tree);
        var candidate = At("versions", hash);
        if (!Directory.Exists(candidate))
            SaveTree(candidate, tree);
        if (Fingerprint(DefinitionFeed.ReadTree(candidate)) != hash)
            throw new IOException("Candidate modified");
        validate(candidate);
        return hash;
    }

    public void Decide(string id, bool approve, string reason)
    {
        using var guard = Lock();
        if (string.IsNullOrWhiteSpace(reason))
            throw new ArgumentException("Review reason required");
        var proposal = Load(id);
        var decision = At("decisions", id + ".json");
        if (File.Exists(decision))
            throw new IOException("Already reviewed");
        var before = Head;
        var after = approve ? Verify(proposal) : before;
        Directory.CreateDirectory(At("decisions"));
        Atomic(
            decision,
            JsonSerializer.SerializeToUtf8Bytes(
                new
                {
                    id,
                    before,
                    after,
                    approve,
                    reason,
                    utc = DateTimeOffset.UtcNow,
                }
            )
        );
        if (approve)
            Atomic(At("HEAD"), System.Text.Encoding.ASCII.GetBytes(after));
    }

    public Release Publish(DefinitionFeed feed, string pem)
    {
        using var guard = Lock();
        if (Fingerprint(DefinitionFeed.ReadTree(Current)) != Head)
            throw new IOException("Modified approved tree");
        return feed.Publish(Current, pem, Head);
    }
}
