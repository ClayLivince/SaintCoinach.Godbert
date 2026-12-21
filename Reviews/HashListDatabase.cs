using Microsoft.Data.Sqlite;
using SaintCoinach.Paths;

namespace Godbert.Reviews;

static partial class HashListDatabase
{
    internal static string BundledPath => Path.Combine(InstallationPaths.Root, "hashlist.db");

    // The legacy database uses signed CRC-64/XZ IDs for folder and file names.
    static readonly ulong[] Checksums = Enumerable
        .Range(0, 256)
        .Select(value =>
        {
            ulong checksum = (ulong)value;
            for (int bit = 0; bit < 8; bit++)
                checksum = (checksum >> 1) ^ ((checksum & 1) != 0 ? 0xC96C5795D7870F42UL : 0UL);
            return checksum;
        })
        .ToArray();

    internal static long NameId(string text)
    {
        ulong checksum = ulong.MaxValue;
        foreach (char character in text)
            checksum = Checksums[(byte)(checksum ^ character)] ^ (checksum >> 8);
        return unchecked((long)~checksum);
    }

    // Only update our own copy. A custom database selected in Workspace stays read-only.
    // The approved JSON files are the durable journal if a write fails or an upgrade replaces the DB.
    internal static int MergeApproved(string reviewRoot, string database, CancellationToken token)
    {
        string folder = Path.Combine(reviewRoot, "approved");
        if (!Directory.Exists(folder))
            return 0;
        return Merge(
            database,
            token,
            writer =>
            {
                int added = 0;
                foreach (var file in new DirectoryInfo(folder).EnumerateFiles("*.json"))
                {
                    token.ThrowIfCancellationRequested();
                    if (file.Length > 1048576 || file.Attributes.HasFlag(FileAttributes.ReparsePoint))
                        continue;
                    var batch = Path.GetFileNameWithoutExtension(file.Name);
                    if (!writer.BeginBatch(batch))
                        continue;
                    var bytes = File.ReadAllBytes(file.FullName);
                    if (Review.Id(bytes) != batch)
                        throw new InvalidDataException(file.Name);
                    foreach (var path in Proposal.Parse(bytes).Paths)
                    {
                        token.ThrowIfCancellationRequested();
                        added += writer.Add(
                            Convert.ToInt32(path.Pack, 16),
                            path.Path,
                            PathHashes.FromPath(path.Path)
                        );
                    }
                }
                return added;
            }
        );
    }

    static int Merge(string database, CancellationToken token, Func<DatabaseWriter, int> merge)
    {
        token.ThrowIfCancellationRequested();
        if (File.Exists(database))
            return WriteDatabase(database, token, merge, create: false);

        // Readers must never see a half-built database, even if import is cancelled.
        var temporary = database + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            int added = WriteDatabase(temporary, token, merge, create: true);
            token.ThrowIfCancellationRequested();
            try
            {
                File.Move(temporary, database);
                return added;
            }
            catch (IOException) when (File.Exists(database))
            {
                // A concurrent scan finished first. Merge into its database without replacing it.
                return WriteDatabase(database, token, merge, create: false);
            }
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    static int WriteDatabase(
        string database,
        CancellationToken token,
        Func<DatabaseWriter, int> merge,
        bool create
    )
    {
        using var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder
            {
                DataSource = database,
                Mode = create ? SqliteOpenMode.ReadWriteCreate : SqliteOpenMode.ReadWrite,
                Pooling = false,
            }.ToString()
        );
        connection.Open();
        if (create)
        {
            // The first import inserts millions of names in hash order. Keep their index pages in memory.
            using var initialize = connection.CreateCommand();
            initialize.CommandText = """
                PRAGMA cache_size=-131072;
                CREATE TABLE dbinfo ("key" STRING PRIMARY KEY NOT NULL, value STRING NOT NULL);
                INSERT INTO dbinfo VALUES ('version', 9);
                CREATE TABLE filenames (id INTEGER NOT NULL PRIMARY KEY, text STRING NOT NULL);
                CREATE TABLE folders (id INTEGER PRIMARY KEY NOT NULL, text STRING NOT NULL);
                CREATE TABLE fullpaths (
                    indexid INTEGER NOT NULL, fullhash INTEGER NOT NULL,
                    folderhash INTEGER NOT NULL, filehash INTEGER NOT NULL,
                    folder INTEGER REFERENCES folders(id) NOT NULL,
                    file INTEGER NOT NULL REFERENCES filenames(id),
                    PRIMARY KEY (indexid,fullhash,folderhash,filehash)
                );
                """;
            initialize.ExecuteNonQuery();
        }
        using var transaction = connection.BeginTransaction();
        SqliteCommand Prepare(string sql, params string[] parameters)
        {
            var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = sql;
            foreach (string name in parameters)
                command.Parameters.Add(
                    name,
                    name is "$text" or "$batch" ? SqliteType.Text : SqliteType.Integer
                );
            command.Prepare();
            return command;
        }
        using var createBatchLog = Prepare(
            "CREATE TABLE IF NOT EXISTS godbert_merged(batch TEXT PRIMARY KEY) WITHOUT ROWID"
        );
        createBatchLog.ExecuteNonQuery();
        using var remember = Prepare("INSERT OR IGNORE INTO godbert_merged VALUES ($batch)", "$batch");
        using var folders = Prepare(
            "INSERT OR IGNORE INTO folders(id,text) VALUES ($id,$text)",
            "$id",
            "$text"
        );
        using var files = Prepare(
            "INSERT OR IGNORE INTO filenames(id,text) VALUES ($id,$text)",
            "$id",
            "$text"
        );
        using var insert = Prepare(
            """
            INSERT OR IGNORE INTO fullpaths(indexid,fullhash,folderhash,filehash,folder,file)
            VALUES ($pack,$fullHash,$folderHash,$fileHash,$folder,$file)
            """,
            "$pack",
            "$fullHash",
            "$folderHash",
            "$fileHash",
            "$folder",
            "$file"
        );
        var writer = new DatabaseWriter(connection, transaction, remember, folders, files, insert);
        int added = merge(writer);
        token.ThrowIfCancellationRequested();
        transaction.Commit();
        return added;
    }

    sealed class DatabaseWriter(
        SqliteConnection connection,
        SqliteTransaction transaction,
        SqliteCommand remember,
        SqliteCommand folders,
        SqliteCommand files,
        SqliteCommand insert
    )
    {
        public bool BeginBatch(string batch)
        {
            remember.Parameters["$batch"].Value = batch;
            return remember.ExecuteNonQuery() != 0;
        }

        public PackIndex ReadPackIndex(int pack, CancellationToken token)
        {
            using var query = connection.CreateCommand();
            query.Transaction = transaction;
            query.CommandText = "SELECT fullhash,folderhash,filehash FROM fullpaths WHERE indexid=$pack";
            query.Parameters.AddWithValue("$pack", pack);
            var index = new PackIndex();
            using var rows = query.ExecuteReader();
            while (rows.Read())
            {
                token.ThrowIfCancellationRequested();
                index.Record(ReadHashes(rows));
            }
            return index;
        }

        static long AddName(SqliteCommand command, string text)
        {
            var id = NameId(text);
            command.Parameters["$id"].Value = id;
            command.Parameters["$text"].Value = text;
            command.ExecuteNonQuery();
            return id;
        }

        public int Add(int pack, string path, PathHashes hashes)
        {
            int split = path.LastIndexOf('/');
            insert.Parameters["$pack"].Value = pack;
            insert.Parameters["$fullHash"].Value = unchecked((int)hashes.Full);
            insert.Parameters["$folderHash"].Value = unchecked((int)hashes.Folder);
            insert.Parameters["$fileHash"].Value = unchecked((int)hashes.File);
            insert.Parameters["$folder"].Value = AddName(folders, path[..split]);
            insert.Parameters["$file"].Value = AddName(files, path[(split + 1)..]);
            return insert.ExecuteNonQuery();
        }
    }
}
