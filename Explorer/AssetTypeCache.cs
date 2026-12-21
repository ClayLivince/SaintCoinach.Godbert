using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Godbert.Versions;
using Godbert.Workspace;
using Microsoft.Data.Sqlite;

namespace Godbert.Explorer;

// Never store inferred paths in the shared path database. The index stamp also changes on a local repair.
sealed class AssetTypeCache
{
    static readonly ConditionalWeakTable<SC.Pack, AssetTypeCache> caches = new();
    readonly ConcurrentDictionary<long, string> extensions = new();
    readonly ConcurrentQueue<(long Id, string Extension)> pending = new();
    readonly string database;
    readonly string archive;
    readonly object writer = new();
    int scheduled;

    internal AssetTypeCache(Session session, PackInfo info)
    {
        archive = VersionKey.Pack(info);
        var directory = Path.Combine(Settings.Folder, "FileTypes", VersionStore.Installation(session)[..24]);
        database = Path.Combine(directory, VersionStore.Stamp(session)[..32] + ".sqlite");
        try
        {
            Directory.CreateDirectory(directory);
            using var db = Open();
            using var command = db.CreateCommand();
            command.CommandText =
                "CREATE TABLE IF NOT EXISTS types_v1(pack TEXT,id INTEGER,ext TEXT,PRIMARY KEY(pack,id)) WITHOUT ROWID";
            command.ExecuteNonQuery();
            command.CommandText = "SELECT id,ext FROM types_v1 WHERE pack=$pack";
            command.Parameters.AddWithValue("$pack", archive);
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var extension = reader.GetString(1);
                if (
                    extension.Length == 0
                    || extension.Length is >= 2 and <= 12
                        && extension[0] == '.'
                        && extension.Skip(1).All(char.IsAsciiLetterOrDigit)
                )
                    extensions[reader.GetInt64(0)] = extension;
            }
        }
        catch (Exception error) when (error is IOException or SqliteException or UnauthorizedAccessException)
        {
            Settings.Log(error.Message);
        }
    }

    SqliteConnection Open()
    {
        var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder
            {
                DataSource = database,
                Pooling = false,
                DefaultTimeout = 3,
            }.ToString()
        );
        connection.Open();
        return connection;
    }

    public static AssetTypeCache Attach(Session session, PackInfo info) =>
        caches.GetValue(
            session.Packs.GetPack(info.Identifier, info.DVariant),
            _ => new AssetTypeCache(session, info)
        );

    public static AssetTypeCache? For(SC.Pack pack) => caches.TryGetValue(pack, out var cache) ? cache : null;

    static long Identity(Asset file) => unchecked((long)SC.Pack.Identity(file.Folder, file.Key));

    internal bool TryRead(Asset file, out string? extension) =>
        extensions.TryGetValue(Identity(file), out extension);

    public void Record(Asset file, string? extension)
    {
        long id = Identity(file);
        if (!extensions.TryAdd(id, extension ?? ""))
            return;
        pending.Enqueue((id, extension ?? ""));
        // Coalesce visible-row probes as well as full scans into short transactions.
        if (Interlocked.Exchange(ref scheduled, 1) == 0)
            _ = FlushLater();
    }

    async Task FlushLater()
    {
        await Task.Delay(750).ConfigureAwait(false);
        Interlocked.Exchange(ref scheduled, 0);
        Flush();
    }

    public void Flush()
    {
        lock (writer)
        {
            if (pending.IsEmpty)
                return;
            try
            {
                using var db = Open();
                using var transaction = db.BeginTransaction();
                using var command = db.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = "INSERT OR REPLACE INTO types_v1 VALUES($pack,$id,$ext)";
                command.Parameters.AddWithValue("$pack", archive);
                var key = command.Parameters.Add("$id", SqliteType.Integer);
                var value = command.Parameters.Add("$ext", SqliteType.Text);
                command.Prepare();
                while (pending.TryDequeue(out var item))
                {
                    key.Value = item.Id;
                    value.Value = item.Extension;
                    command.ExecuteNonQuery();
                }
                transaction.Commit();
            }
            catch (Exception error)
                when (error is IOException or SqliteException or UnauthorizedAccessException)
            {
                Settings.Log(error.Message);
                pending.Clear();
            }
        }
    }
}
