using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Godbert.Controls;
using Godbert.Explorer;
using Godbert.Sounds;
using Godbert.Studio;
using Godbert.Workspace;
using Microsoft.Data.Sqlite;

namespace Godbert.Versions;

static partial class VersionStore
{
    const string Schema =
        @"PRAGMA journal_mode=OFF; PRAGMA synchronous=OFF; PRAGMA cache_size=-49152;
                    CREATE TABLE metadata(format INTEGER,value TEXT);
                    CREATE TABLE coverage(kind TEXT,scope TEXT,n INTEGER,warning TEXT,PRIMARY KEY(kind,scope)) WITHOUT ROWID;
                    CREATE TABLE items(kind TEXT,scope TEXT,id TEXT,caption TEXT,PRIMARY KEY(kind,scope,id)) WITHOUT ROWID;";
    public static string Home =>
        Directory.Exists(Path.Combine(InstallationPaths.Root, "LocalVersions"))
            ? Path.Combine(InstallationPaths.Root, "LocalVersions")
            : Path.Combine(Settings.Folder, "Versions");

    static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    internal static string Installation(Session s)
    {
        var root = Path.TrimEndingDirectorySeparator(s.Packs.DataDirectory.FullName);
        return Hash(OperatingSystem.IsWindows() ? root.ToUpperInvariant() : root);
    }

    internal static bool SameClient(VersionInfo a, VersionInfo b) =>
        a.Installation.Length > 0 && b.Installation.Length > 0
            ? a.Installation == b.Installation
            : string.Equals(a.Client, b.Client, StringComparison.OrdinalIgnoreCase);

    // Results from Read are newest first. Older snapshots only recorded the directory name.
    internal static Snapshot? Previous(
        Snapshot[] choices,
        string installation,
        string client,
        DateTime? before
    )
    {
        var older = choices.Where(s => before == null || s.Info.Captured < before).ToArray();
        return older.FirstOrDefault(s => installation != "" && s.Info.Installation == installation)
            ?? older.FirstOrDefault(s =>
                (installation == "" || s.Info.Installation == "")
                && string.Equals(s.Info.Client, client, StringComparison.OrdinalIgnoreCase)
            )
            ?? older.FirstOrDefault(s => !s.Info.Partial && !s.Info.TablesOnly)
            ?? older.FirstOrDefault()
            ?? choices.FirstOrDefault();
    }

    static string IndexSignature(Session s)
    {
        var root = s.Packs.DataDirectory.FullName;
        var text = new StringBuilder();
        foreach (var f in s.Packs.IndexFiles().OrderBy(x => x.FullName, StringComparer.Ordinal))
            text.Append('|')
                .Append(Path.GetRelativePath(root, f.FullName))
                .Append(':')
                .Append(f.Length)
                .Append(':')
                .Append(f.LastWriteTimeUtc.Ticks);
        return text.ToString();
    }

    public static string Stamp(Session s) => Hash(ClientInventory.Build(s.Packs) + IndexSignature(s));

    internal static bool Matches(Session s, VersionInfo info)
    {
        var build = ClientInventory.Build(s.Packs);
        var indexes = IndexSignature(s);
        return info.Stamp == Hash(build + indexes)
            || info.Stamp == Hash(build + "|" + info.Language + indexes);
    }

    static SqliteConnection Open(string file, bool write = false)
    {
        var db = new SqliteConnection(
            new SqliteConnectionStringBuilder
            {
                DataSource = file,
                Pooling = false,
                Mode = write ? SqliteOpenMode.ReadWriteCreate : SqliteOpenMode.ReadOnly,
            }.ToString()
        );
        db.Open();
        return db;
    }

    static SqliteCommand CreateCommand(SqliteConnection db, string sql, params object[] args)
    {
        var cmd = db.CreateCommand();
        cmd.CommandText = sql;
        for (int i = 0; i < args.Length; i++)
            cmd.Parameters.AddWithValue("$p" + i, args[i]);
        return cmd;
    }

    public static Snapshot[] Read(string? directory = null, Session? active = null)
    {
        var root = directory ?? Home;
        var result = new List<Snapshot>();
        if (!Directory.Exists(root))
            return [];
        foreach (var file in Directory.EnumerateFiles(root, "*.gbversion"))
        {
            try
            {
                using var db = Open(file);
                using var cmd = CreateCommand(db, "SELECT value FROM metadata WHERE format=1");
                if (
                    cmd.ExecuteScalar() is string json
                    && JsonSerializer.Deserialize<VersionInfo>(json) is { } info
                )
                    result.Add(new(file, info));
            }
            catch (Exception e)
            {
                Settings.Log($"{file}: {e.Message}");
            }
        }
        var ordered = result.OrderByDescending(x => x.Info.Captured);
        if (active == null)
            return ordered.ToArray();
        // Recognize pre-migration fingerprints without modifying the original databases.
        var build = ClientInventory.Build(active.Packs);
        var indexes = IndexSignature(active);
        var current = Hash(build + indexes);
        var legacy = Enum.GetNames<Language>().Select(lang => Hash(build + "|" + lang + indexes)).ToHashSet();
        return ordered
            .Select(s =>
                legacy.Contains(s.Info.Stamp) ? s with { Info = s.Info with { Stamp = current } } : s
            )
            .DistinctBy(s => s.Info.Stamp)
            .ToArray();
    }

    public static List<Coverage> Scopes(Snapshot snapshot)
    {
        using var db = Open(snapshot.File);
        using var cmd = CreateCommand(db, "SELECT kind,scope,n,warning FROM coverage ORDER BY kind,scope");
        using var reader = cmd.ExecuteReader();
        var result = new List<Coverage>();
        while (reader.Read())
            result.Add(
                new(reader.GetString(0), reader.GetString(1), reader.GetInt64(2), reader.GetString(3))
            );
        return result;
    }

    static string Difference(
        SqliteConnection db,
        Snapshot source,
        Snapshot baseline,
        string kind,
        CancellationToken ct
    )
    {
        const string normal =
            "NOT EXISTS (SELECT 1 FROM prior.items b WHERE b.kind=a.kind AND b.scope=a.scope AND b.id=a.id)";
        // Pre-Sounds snapshots already contain the same physical IDs in Files.
        if (kind == VersionKind.Sounds)
        {
            var voices = new VoiceComparison(ct);
            var previous = new Dictionary<string, HashSet<string>>();
            bool HasTranslation(string scope, string id, string caption)
            {
                if (!previous.TryGetValue(scope, out var keys))
                {
                    keys = ReadIds(baseline, VersionKind.Files, scope, ct, out _);
                    previous.Add(scope, keys);
                }
                return voices.Alternatives(scope, id, caption).Any(keys.Contains);
            }
            db.CreateFunction<string, string, string, bool>("has_translation", HasTranslation, true);
            return """
                NOT EXISTS (SELECT 1 FROM prior.items b WHERE b.kind IN ('Files','Sounds') AND b.scope=a.scope AND b.id=a.id)
                AND NOT has_translation(a.scope,a.id,a.caption)
                """;
        }
        if (kind != VersionKind.Studio || source.Shared == baseline.Shared)
            return normal;
        db.CreateFunction<string, string>("pathkey", PathKey, true);
        return @"CASE WHEN a.scope IN ('PAP files','AVFX files') THEN
            (a.scope,pathkey(a.id)) NOT IN (SELECT scope,pathkey(id) FROM prior.items WHERE kind='Studio' AND scope IN ('PAP files','AVFX files'))
            ELSE "
            + normal
            + " END";
    }

    public static Dictionary<string, long> Counts(
        Snapshot selected,
        Snapshot baseline,
        string kind,
        CancellationToken ct
    )
    {
        using var db = Open(selected.File);
        using (var attach = CreateCommand(db, "ATTACH DATABASE $p0 AS prior", baseline.File))
            attach.ExecuteNonQuery();
        using var cmd = CreateCommand(
            db,
            "SELECT a.scope,count(*) FROM items a WHERE a.kind=$p0 AND "
                + Difference(db, selected, baseline, kind, ct)
                + " GROUP BY a.scope",
            kind
        );
        using var interrupt = ct.Register(() => SQLitePCL.raw.sqlite3_interrupt(db.Handle!));
        using var reader = cmd.ExecuteReader();
        var result = new Dictionary<string, long>();
        while (reader.Read())
        {
            ct.ThrowIfCancellationRequested();
            result[reader.GetString(0)] = reader.GetInt64(1);
        }
        return result;
    }

    public static string Timeline(
        IEnumerable<Snapshot> snapshots,
        VersionKey item,
        CancellationToken ct,
        Action<int, int>? reportProgress = null
    )
    {
        var report = new StringBuilder();
        bool seen = false;
        var ordered = snapshots.OrderBy(s => s.Info.Captured).ToArray();
        var translations =
            item.Kind == VersionKind.Sounds
                ? new VoiceComparison(ct).Alternatives(item.Scope, item.Id, item.Caption).ToArray()
                : Array.Empty<string>();
        int inspected = 0;
        foreach (var snapshot in ordered)
        {
            ct.ThrowIfCancellationRequested();
            using var db = Open(snapshot.File);
            var historyKind = item.Kind == VersionKind.Sounds ? VersionKind.Files : item.Kind;
            bool path = IsPath(historyKind, item.Scope);
            bool hashLocal = path && !snapshot.Shared && !item.Id.Contains('/');
            if (hashLocal)
                db.CreateFunction<string, string>("pathkey", PathKey, true);
            using var cmd = CreateCommand(
                db,
                "SELECT caption FROM items WHERE kind=$p0 AND scope=$p1 AND "
                    + (hashLocal ? "pathkey(id)" : "id")
                    + "=$p2",
                historyKind,
                item.Scope,
                path && snapshot.Shared ? PathKey(item.Id) : item.Id
            );
            string state;
            var match = cmd.ExecuteScalar();
            if (match == null && translations.Length > 0)
            {
                cmd.Prepare();
                foreach (var translation in translations)
                {
                    cmd.Parameters[2].Value = translation;
                    match = cmd.ExecuteScalar();
                    if (match != null)
                        break;
                }
            }
            if (match is string caption)
            {
                state = string.Format(
                    seen ? UiText.Versions_Present : UiText.Versions_FirstObserved,
                    caption
                );
                seen = true;
            }
            else
            {
                using var section = CreateCommand(
                    db,
                    "SELECT warning FROM coverage WHERE kind=$p0 AND scope=$p1",
                    historyKind,
                    item.Scope
                );
                state =
                    section.ExecuteScalar() is "" && !snapshot.Info.Partial
                        ? UiText.Versions_NotListed
                        : UiText.Versions_NotObservedIncomplete;
            }
            report.AppendLine(snapshot.ToString()).AppendLine(state).AppendLine();
            reportProgress?.Invoke(++inspected, ordered.Length);
        }
        return report.ToString();
    }

    // Compare membership, not mutable labels, pack offsets, translations or decoded file contents.
    public static IEnumerable<VersionKey> Find(
        Snapshot selected,
        Snapshot? baseline,
        string kind,
        string scope,
        string query,
        bool exact,
        CancellationToken ct,
        int skip = 0,
        int limit = -1
    )
    {
        using var db = Open(selected.File);
        if (baseline != null)
        {
            using var attach = CreateCommand(db, "ATTACH DATABASE $p0 AS prior", baseline.File);
            attach.ExecuteNonQuery();
        }
        var sql = "SELECT a.scope,a.id,a.caption FROM items a WHERE a.kind=$p0";
        var args = new List<object> { kind };
        if (scope != "")
        {
            sql += " AND a.scope=$p1";
            args.Add(scope);
        }
        if (query != "")
        {
            var p = "$p" + args.Count;
            args.Add(query);
            sql += exact
                ? $" AND a.id={p}"
                : $" AND (instr(lower(a.id),lower({p})) OR instr(lower(a.caption),lower({p})) OR instr(lower(a.scope),lower({p})))";
        }
        if (baseline != null)
            sql += " AND " + Difference(db, selected, baseline, kind, ct);
        sql += $" ORDER BY a.scope,a.id LIMIT {limit} OFFSET {skip}";
        using var cmd = CreateCommand(db, sql, args.ToArray());
        using var interrupt = ct.Register(() => SQLitePCL.raw.sqlite3_interrupt(db.Handle!));
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            ct.ThrowIfCancellationRequested();
            yield return new(kind, r.GetString(0), r.GetString(1), r.GetString(2));
        }
    }

    public static Snapshot Capture(
        Session s,
        Settings settings,
        string label,
        string directory,
        Action<string> progress,
        CancellationToken ct,
        Action<int, int>? reportProgress = null
    )
    {
        if (string.IsNullOrWhiteSpace(label))
            throw new ArgumentException(UiText.Versions_EnterTheBuildOrPatchName);
        Directory.CreateDirectory(directory);
        var file = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".gbversion");
        var temp = file + ".tmp";
        var stamp = Stamp(s);
        var start = DateTime.UtcNow;
        long count = 0;
        VersionInfo info;
        try
        {
            using (var db = Open(temp, true))
            {
                using (var init = CreateCommand(db, Schema))
                    init.ExecuteNonQuery();
                using var tx = db.BeginTransaction();
                using var insert = CreateCommand(
                    db,
                    "INSERT OR IGNORE INTO items VALUES($p0,$p1,$p2,$p3)",
                    "",
                    "",
                    "",
                    ""
                );
                insert.Transaction = tx;
                insert.Prepare();
                void Section(string kind, string scope, Func<Action<string, string>, string> read)
                {
                    ct.ThrowIfCancellationRequested();
                    long before = count;
                    string warning;
                    insert.Parameters[0].Value = kind;
                    insert.Parameters[1].Value = scope;
                    try
                    {
                        warning = read(
                            (id, caption) =>
                            {
                                ct.ThrowIfCancellationRequested();
                                insert.Parameters[2].Value = id;
                                insert.Parameters[3].Value = caption;
                                count += insert.ExecuteNonQuery();
                            }
                        );
                    }
                    catch (Exception e)
                        when (e is not (OperationCanceledException or OutOfMemoryException or SqliteException)
                        )
                    {
                        warning = ErrorMessage(e);
                    }
                    using var save = CreateCommand(
                        db,
                        "INSERT INTO coverage VALUES($p0,$p1,$p2,$p3)",
                        kind,
                        scope,
                        count - before,
                        warning
                    );
                    save.Transaction = tx;
                    save.ExecuteNonQuery();
                }
                var names = s.Excel.InstalledSheets.Order(StringComparer.Ordinal).ToArray();
                Section(
                    VersionKind.Sheets,
                    "EXH",
                    add =>
                    {
                        foreach (var n in names)
                            add(n, "");
                        return "";
                    }
                );
                using (
                    var create = CreateCommand(
                        db,
                        "CREATE TABLE exh_layouts(name TEXT PRIMARY KEY,layout BLOB NOT NULL) WITHOUT ROWID"
                    )
                )
                {
                    create.Transaction = tx;
                    create.ExecuteNonQuery();
                }
                using var layout = CreateCommand(
                    db,
                    "INSERT INTO exh_layouts VALUES($p0,$p1)",
                    "",
                    Array.Empty<byte>()
                );
                layout.Transaction = tx;
                int index = 0;
                foreach (var name in names)
                {
                    if (index++ % 20 == 0)
                    {
                        reportProgress?.Invoke(index - 1, names.Length);
                        progress(
                            string.Format(UiText.Versions_ScanProgress, index, names.Length, name, count)
                        );
                    }
                    Section(
                        VersionKind.Rows,
                        name,
                        add =>
                        {
                            var header = s.Excel.GetHeader(name);
                            layout.Parameters[0].Value = name;
                            layout.Parameters[1].Value = EncodeLayout(Layout(s, name));
                            layout.ExecuteNonQuery();
                            var lang = s.Excel.AvailableLanguage(header, s.Game.DefaultLanguage);
                            var sheet = s.Excel.GetRawSheet(name, lang);
                            foreach (var (row, sub) in ClientInventory.Keys(sheet, ct))
                                add(sub == null ? row.ToString() : $"{row}.{sub}", "");
                            int missing = header.MissingPages(s.Packs, lang);
                            return missing > 0 ? string.Format(UiText.Versions_MissingEXDPages, missing)
                                : lang != Language.None && lang != s.Game.DefaultLanguage
                                    ? string.Format(UiText.Versions_Fallback, lang)
                                : "";
                        }
                    );
                }
                if (!s.TablesOnly)
                {
                    reportProgress?.Invoke(0, 0);
                    progress(UiText.Versions_IndexingIconsAndSets);
                    int[]? icons = null;
                    Section(
                        VersionKind.Icons,
                        "Icon",
                        add =>
                        {
                            icons = Pictures.Scan(s, ct);
                            foreach (int id in icons)
                                add(id.ToString(), $"{id / 1000:D3}000");
                            return "";
                        }
                    );
                    Section(
                        VersionKind.IconSets,
                        "Set",
                        add =>
                        {
                            if (icons == null)
                                return UiText.Versions_IconsUnavailable;
                            foreach (var set in icons.GroupBy(n => n / 1000))
                                add($"{set.Key:D3}000", settings.Remark(set.Key.ToString()));
                            return "";
                        }
                    );
                    Section(
                        VersionKind.Maps,
                        "Map",
                        add =>
                        {
                            foreach (var map in s.Tables.Map)
                                if (!string.IsNullOrEmpty(map.Id.ToString()))
                                    add(map.RowId.ToString(), map.Id.ToString());
                            return "";
                        }
                    );
                    var library = new StudioLibrary(s, settings);
                    for (int i = 0; i < StudioLibrary.Categories.Length; i++)
                    {
                        reportProgress?.Invoke(i, StudioLibrary.Categories.Length);
                        var category = StudioLibrary.Categories[i];
                        progress(string.Format(UiText.Versions_Studio, category));
                        Section(
                            VersionKind.Studio,
                            category,
                            add =>
                            {
                                foreach (
                                    var entry in i < 5 ? Subject.Browse(s, i, ct) : library.Browse(i, ct)
                                )
                                    add(VersionKey.StudioId(entry), entry.Name);
                                return i >= StudioCategory.PapFiles ? UiText.Versions_ResolvedPathsOnly
                                    : s.Partial ? UiText.Versions_PartialClientOnlyEnumerableSubjects
                                    : "";
                            }
                        );
                    }
                }
                var feed = settings.Paths is { } paths && paths.Ready ? paths.Feed() : null;
                var sounds = new Lazy<SoundCatalog>(() => new SoundCatalog(s, ct));
                int processedPacks = 0;
                foreach (var pack in s.Archives)
                {
                    reportProgress?.Invoke(processedPacks++, s.Archives.Length);
                    bool audio = SoundCatalog.IsSoundPack(pack);
                    Asset[]? soundFiles = null;
                    Dictionary<(byte, long), uint>? soundHashes = null;
                    progress(string.Format(UiText.Versions_SqPackEntries, pack.Name, count));
                    Section(
                        VersionKind.Files,
                        VersionKey.Pack(pack),
                        add =>
                        {
                            using var temporary = audio ? null : new SC.PackCollection(s.Packs.DataDirectory);
                            var packs = temporary ?? s.Packs;
                            Asset[] entries;
                            string warning = "";
                            try
                            {
                                entries = Asset.List(packs, pack, settings.Database, ct, feed);
                            }
                            catch (Exception e)
                                when (e is not (OperationCanceledException or OutOfMemoryException))
                            {
                                warning = string.Format(UiText.Versions_UnresolvedNames, ErrorMessage(e));
                                entries = Asset.List(packs, pack, "", ct);
                            }
                            var hashes = ClientInventory.FullHashes(
                                packs.GetPack(pack.Identifier, pack.DVariant),
                                ct
                            );
                            if (audio)
                            {
                                soundFiles = entries;
                                soundHashes = hashes;
                            }
                            foreach (var f in entries)
                                add(VersionKey.AssetId(f, hashes), f.Path.StartsWith('~') ? "" : f.Path);
                            return warning;
                        }
                    );
                    if (audio)
                    {
                        Section(
                            VersionKind.Sounds,
                            VersionKey.Pack(pack),
                            add =>
                            {
                                if (soundFiles == null || soundHashes == null)
                                    return UiText.Versions_PartialClientOnlyEnumerableSubjects;
                                var cache = AssetTypeCache.Attach(s, pack);
                                foreach (
                                    var item in sounds.Value.ScanPack(
                                        pack,
                                        soundFiles,
                                        soundHashes,
                                        ct,
                                        progress
                                    )
                                )
                                    add(item.Id, item.Title + "    " + item.Path);
                                cache.Flush();
                                return "";
                            }
                        );
                    }
                }
                ct.ThrowIfCancellationRequested();
                reportProgress?.Invoke(s.Archives.Length, s.Archives.Length);
                if (Stamp(s) != stamp)
                    throw new IOException(UiText.Versions_ClientChanged);
                info = new(
                    label.Trim(),
                    Path.GetFileName(settings.Root),
                    ClientInventory.Build(s.Packs),
                    stamp,
                    s.Game.DefaultLanguage.ToString(),
                    start,
                    s.Partial,
                    s.TablesOnly,
                    count,
                    Installation(s)
                );
                using var meta = CreateCommand(
                    db,
                    "INSERT INTO metadata VALUES(1,$p0)",
                    JsonSerializer.Serialize(info)
                );
                meta.Transaction = tx;
                meta.ExecuteNonQuery();
                tx.Commit();
            }
            ct.ThrowIfCancellationRequested();
            File.Move(temp, file);
            return new(file, info);
        }
        finally
        {
            if (File.Exists(temp))
                File.Delete(temp);
        }
    }
}
