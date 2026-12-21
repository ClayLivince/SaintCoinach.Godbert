using System.Text.Json;

namespace SaintCoinach.Paths;

public sealed record ScanResult(int Approved, int Pending);

public static class AutomaticReview
{
    // The caller supplies fresh, in-memory index checks. Evidence in a submitted JSON is not a trust signal.
    internal static ScanResult Apply(
        string root,
        PathFeed feed,
        IEnumerable<Proposal> scans,
        CancellationToken token,
        bool existing = false
    )
    {
        Directory.CreateDirectory(root);
        using var guard = File.Open(
            Path.Combine(root, ".scan-review"),
            FileMode.OpenOrCreate,
            FileAccess.ReadWrite,
            FileShare.None
        );
        var queued = new List<(string Id, Proposal Batch, string Digest)>();
        var approved = new Dictionary<string, List<Candidate>>();
        var seen = new HashSet<(string, string)>();
        foreach (string state in new[] { "approved", "rejected", "queue" })
        {
            string folder = Path.Combine(root, state);
            if (!Directory.Exists(folder))
                continue;
            foreach (var file in Directory.EnumerateFiles(folder, "*.json"))
            {
                token.ThrowIfCancellationRequested();
                var bytes = File.ReadAllBytes(file);
                var proposal = Proposal.Parse(bytes);
                if (state == "queue" && !existing)
                    queued.Add((Path.GetFileNameWithoutExtension(file), proposal, PathFeed.Digest(bytes)));
                foreach (var c in proposal.Paths)
                {
                    if (state != "queue" || !existing)
                        seen.Add((c.Pack, c.Path));
                    if (state != "approved")
                        continue;
                    if (!approved.TryGetValue(c.Pack, out var list))
                        approved[c.Pack] = list = [];
                    list.Add(c);
                }
            }
        }
        int yes = 0,
            pending = 0;
        foreach (var group in scans.GroupBy(batch => batch.Paths[0].Pack))
        {
            token.ThrowIfCancellationRequested();
            string pack = group.Key;
            var keys = new Dictionary<ulong, string>();
            var full = new Dictionary<uint, string>();
            void Add(string path)
            {
                int slash = path.LastIndexOf('/');
                ulong k =
                    ((ulong)Candidate.Hash(path.AsSpan(0, slash)) << 32)
                    | Candidate.Hash(path.AsSpan(slash + 1));
                uint h = Candidate.Hash(path);
                if (!keys.TryAdd(k, path) && keys[k] != path)
                    keys[k] = "";
                if (!full.TryAdd(h, path) && full[h] != path)
                    full[h] = "";
            }
            foreach (var batch in group)
            foreach (var c in batch.Paths)
            {
                if (c.Pack != pack)
                    throw new InvalidDataException("Expected one pack per scan batch");
                Add(c.Path);
            }
            void Compare(string path)
            {
                int slash = path.LastIndexOf('/');
                ulong k =
                    ((ulong)Candidate.Hash(path.AsSpan(0, slash)) << 32)
                    | Candidate.Hash(path.AsSpan(slash + 1));
                uint h = Candidate.Hash(path);
                if (keys.TryGetValue(k, out var match) && match != path)
                    keys[k] = "";
                if (full.TryGetValue(h, out var other) && other != path)
                    full[h] = "";
            }
            foreach (var path in feed.Read(pack, token))
                Compare(path);
            if (approved.TryGetValue(pack, out var prior))
                foreach (var c in prior)
                    Compare(c.Path);
            bool Safe(Candidate c) =>
                (c.Evidence == "both" || feed.AcceptSingleIndex && !existing)
                && keys[Convert.ToUInt64(c.FolderHash + c.FileHash, 16)] == c.Path
                && full[Convert.ToUInt32(c.FullHash, 16)] == c.Path;
            // A queued batch can graduate when every path was verified again in this scan.
            // Never rely on the evidence field of an imported JSON file.
            if (queued.Count > 0)
            {
                var confirmed = group
                    .SelectMany(batch => batch.Paths)
                    .Where(Safe)
                    .Select(candidate => candidate.Path)
                    .ToHashSet(StringComparer.Ordinal);
                foreach (var pendingBatch in queued)
                {
                    token.ThrowIfCancellationRequested();
                    if (
                        !pendingBatch.Batch.Paths.All(candidate =>
                            candidate.Pack == pack && confirmed.Contains(candidate.Path)
                        )
                    )
                        continue;
                    Review.Decide(
                        root,
                        pendingBatch.Id,
                        true,
                        "Local scanner: paths rechecked, no collision",
                        pendingBatch.Digest
                    );
                    yes += pendingBatch.Batch.Paths.Length;
                }
            }
            foreach (var batch in group)
            {
                token.ThrowIfCancellationRequested();
                if (existing)
                {
                    if (!batch.Paths.All(Safe) || batch.Paths.Any(c => seen.Contains((pack, c.Path))))
                    {
                        pending += batch.Paths.Length;
                        continue;
                    }
                    string id = Review.Id(JsonSerializer.SerializeToUtf8Bytes(batch, Proposal.Json));
                    string path = Path.Combine(root, "queue", id + ".json");
                    var raw = File.ReadAllBytes(path);
                    if (!Proposal.Parse(raw).Paths.SequenceEqual(batch.Paths))
                        throw new InvalidDataException("Queue changed");
                    Review.Decide(
                        root,
                        id,
                        true,
                        "Local scanner: both indexes rechecked, no collision",
                        PathFeed.Digest(raw)
                    );
                    yes += batch.Paths.Length;
                    continue;
                }
                foreach (var part in batch.Paths.Where(c => seen.Add((pack, c.Path))).GroupBy(Safe))
                {
                    var fresh = part.ToArray();
                    var raw = JsonSerializer.SerializeToUtf8Bytes(new Proposal(1, fresh), Proposal.Json);
                    var status = Review.Stage(root, raw);
                    if (!status.StartsWith("queue/"))
                        continue;
                    if (!part.Key)
                    {
                        pending += fresh.Length;
                        continue;
                    }
                    Review.Decide(
                        root,
                        Review.Id(raw),
                        true,
                        "Local scanner: installed indexes match, no collision",
                        PathFeed.Digest(raw)
                    );
                    yes += fresh.Length;
                }
            }
        }
        return new(yes, pending);
    }

    public static ScanResult Scan(
        string game,
        string output,
        string root,
        PathFeed feed,
        string? definitions,
        Action<string> log,
        CancellationToken token,
        Action<int, int>? reportProgress = null
    )
    {
        var fresh = new List<Proposal>();
        ClientScanner.Run(
            [game, output, ""],
            log,
            token,
            feed,
            definitions,
            collect: fresh.Add,
            reportProgress: reportProgress
        );
        return Apply(root, feed, fresh, token);
    }

    public static ScanResult Recheck(string game, string root, string client, PathFeed feed)
    {
        var index = File.ReadLines(Path.Combine(root, "review.tsv"))
            .Skip(1)
            .Select(l => l.Split('\t'))
            .Where(x => x[3].Split(',')[0] == client)
            .ToArray();
        var batches = new List<Proposal>();
        foreach (var row in index)
        {
            if (!System.Text.RegularExpressions.Regex.IsMatch(row[0], "^[a-f0-9]{64}$"))
                throw new InvalidDataException();
            string path = Path.Combine(root, "queue", row[0] + ".json");
            if (!File.Exists(path))
                continue;
            var raw = File.ReadAllBytes(path);
            if (Review.Id(raw) != row[0])
                throw new InvalidDataException("Proposal changed");
            batches.Add(Proposal.Parse(raw));
        }
        if (batches.Count == 0)
            return new(0, 0);
        ClientScanner.Run(
            [game, Path.Combine(root, "verification"), "", "--verify", ""],
            _ => { },
            recheck: batches
        );
        return Apply(root, feed, batches, default, true);
    }
}
