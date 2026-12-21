using Microsoft.Data.Sqlite;
using SaintCoinach.Paths;

namespace Godbert.Reviews;

internal sealed record PathMergeResult(int Added, int ChangedPacks, int Skipped);

static partial class HashListDatabase
{
    readonly record struct PathHashes(uint Full, uint Folder, uint File)
    {
        public ulong Pair => ((ulong)Folder << 32) | File;

        public static PathHashes FromPath(string path)
        {
            var split = path.LastIndexOf('/');
            return new(
                Candidate.Hash(path),
                Candidate.Hash(path.AsSpan(0, split)),
                Candidate.Hash(path.AsSpan(split + 1))
            );
        }
    }

    // Existing catalogs can contain legitimate collisions. Keep both existing names,
    // but never add a new ambiguous mapping on the strength of a single index.
    sealed class PackIndex
    {
        readonly HashSet<PathHashes> known = [];
        readonly HashSet<uint> full = [];
        readonly HashSet<ulong> pairs = [];

        public void Record(PathHashes hashes)
        {
            known.Add(hashes);
            full.Add(hashes.Full);
            pairs.Add(hashes.Pair);
        }

        public bool Contains(PathHashes hashes) => known.Contains(hashes);

        public bool Conflicts(PathHashes hashes) => full.Contains(hashes.Full) || pairs.Contains(hashes.Pair);
    }

    static string PathsFolder(string checkout)
    {
        var folder = Path.Combine(checkout, "Paths");
        if (Directory.Exists(folder) && File.GetAttributes(folder).HasFlag(FileAttributes.ReparsePoint))
            throw new IOException(folder);
        return folder;
    }

    static IEnumerable<string> ReadPack(string file, CancellationToken token)
    {
        var info = new FileInfo(file);
        if (info.Attributes.HasFlag(FileAttributes.ReparsePoint) || info.Length > 256_000_000)
            throw new InvalidDataException(file);
        string? last = null;
        foreach (var path in File.ReadLines(file))
        {
            token.ThrowIfCancellationRequested();
            Candidate.ValidatePath(path);
            if (string.CompareOrdinal(last, path) >= 0)
                throw new InvalidDataException(file);
            yield return last = path;
        }
    }

    static string PackDigest(string path)
    {
        if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
            throw new IOException(path);
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(stream));
    }

    internal static PathMergeResult ImportRepository(
        string checkout,
        string database,
        CancellationToken token,
        Action<int, int>? reportProgress = null
    )
    {
        var folder = PathsFolder(checkout);
        var files = Directory.GetFiles(folder, "*.txt");
        if (files.Length == 0)
            throw new InvalidDataException(folder);
        int changed = 0,
            skipped = 0;
        int imported = Merge(
            database,
            token,
            writer =>
            {
                int added = 0;
                for (int position = 0; position < files.Length; position++)
                {
                    token.ThrowIfCancellationRequested();
                    reportProgress?.Invoke(position, files.Length);
                    var file = files[position];
                    var pack = Path.GetFileNameWithoutExtension(file);
                    Candidate.ValidatePack(pack);
                    var digest = PackDigest(file);
                    if (!writer.BeginBatch($"git:{pack}:{digest}"))
                        continue;
                    int packNumber = Convert.ToInt32(pack, 16);
                    var index = writer.ReadPackIndex(packNumber, token);
                    int before = added;
                    foreach (var path in ReadPack(file, token))
                    {
                        var hashes = PathHashes.FromPath(path);
                        if (index.Contains(hashes))
                            continue;
                        if (index.Conflicts(hashes))
                        {
                            skipped++;
                            continue;
                        }
                        added += writer.Add(packNumber, path, hashes);
                        index.Record(hashes);
                    }
                    if (PackDigest(file) != digest)
                        throw new IOException(file);
                    if (added > before)
                        changed++;
                }
                return added;
            }
        );
        reportProgress?.Invoke(files.Length, files.Length);
        return new(imported, changed, skipped);
    }

    static PathHashes ReadHashes(SqliteDataReader reader) =>
        new((uint)reader.GetInt64(0), (uint)reader.GetInt64(1), (uint)reader.GetInt64(2));

    internal static PathMergeResult ExportRepository(
        string database,
        string checkout,
        CancellationToken token
    )
    {
        string git = Path.Combine(checkout, ".git");
        if (!Directory.Exists(git) && !File.Exists(git))
            throw new IOException(UiText.Paths_SelectYourPathsForkCheckout);
        var folder = PathsFolder(checkout);
        using var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder
            {
                DataSource = database,
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false,
            }.ToString()
        );
        connection.Open();
        using (var cache = connection.CreateCommand())
        {
            cache.CommandText = "PRAGMA mmap_size=536870912; PRAGMA cache_size=-32768;";
            cache.ExecuteNonQuery();
        }
        using var transaction = connection.BeginTransaction(deferred: true);
        using var query = connection.CreateCommand();
        query.Transaction = transaction;
        query.CommandText = "SELECT DISTINCT indexid FROM fullpaths ORDER BY indexid";
        var packs = new List<int>();
        using (var reader = query.ExecuteReader())
        {
            while (reader.Read())
            {
                var id = reader.GetInt64(0);
                if (id is < 0 or > 0xffffff)
                    throw new InvalidDataException(database);
                packs.Add((int)id);
            }
        }
        query.CommandText = """
            SELECT p.fullhash,p.folderhash,p.filehash,d.text,f.text
            FROM fullpaths p JOIN folders d ON d.id=p.folder JOIN filenames f ON f.id=p.file
            WHERE p.indexid=$pack
            """;
        var packParameter = query.Parameters.Add("$pack", SqliteType.Integer);
        var changes = new List<(string File, string Temp, string? Original)>();
        int added = 0,
            skipped = 0;
        Directory.CreateDirectory(folder);
        try
        {
            foreach (var pack in packs)
            {
                token.ThrowIfCancellationRequested();
                string file = Path.Combine(folder, $"{pack:x6}.txt");
                var original = File.Exists(file) ? PackDigest(file) : null;
                var paths = new HashSet<string>(StringComparer.Ordinal);
                var index = new PackIndex();
                if (original != null)
                {
                    foreach (var path in ReadPack(file, token))
                    {
                        paths.Add(path);
                        index.Record(PathHashes.FromPath(path));
                    }
                }
                int before = paths.Count;
                packParameter.Value = pack;
                using (var rows = query.ExecuteReader())
                {
                    while (rows.Read())
                    {
                        token.ThrowIfCancellationRequested();
                        var path = (rows.GetString(3) + "/" + rows.GetString(4))
                            .Replace('\\', '/')
                            .ToLowerInvariant();
                        if (paths.Contains(path))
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
                        var hashes = PathHashes.FromPath(path);
                        if (hashes != ReadHashes(rows) || index.Conflicts(hashes))
                        {
                            skipped++;
                            continue;
                        }
                        paths.Add(path);
                        index.Record(hashes);
                    }
                }
                if (paths.Count == before)
                    continue;
                added += paths.Count - before;
                string temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
                changes.Add((file, temp, original));
                using var writer = new StreamWriter(temp, false, new System.Text.UTF8Encoding(false), 65536)
                {
                    NewLine = "\n",
                };
                foreach (var path in paths.Order(StringComparer.Ordinal))
                {
                    token.ThrowIfCancellationRequested();
                    writer.WriteLine(path);
                }
            }
            // Complete validation and staging before replacing any tracked files.
            foreach (var change in changes)
            {
                if ((File.Exists(change.File) ? PackDigest(change.File) : null) != change.Original)
                    throw new IOException(change.File);
            }
            token.ThrowIfCancellationRequested();
            foreach (var change in changes)
                File.Move(change.Temp, change.File, overwrite: change.Original != null);
            return new(added, changes.Count, skipped);
        }
        finally
        {
            foreach (var change in changes)
                File.Delete(change.Temp);
        }
    }
}
