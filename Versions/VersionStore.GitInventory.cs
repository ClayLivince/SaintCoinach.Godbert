using System.Text;
using System.Text.Json;
using SaintCoinach.Distribution;

namespace Godbert.Versions;

static partial class VersionStore
{
    static string PathKey(string id) => id.Contains('/') ? SignedFeed.Digest(Encoding.UTF8.GetBytes(id)) : id;

    static bool IsPath(string kind, string scope) =>
        kind == VersionKind.Studio && scope is "PAP files" or "AVFX files";

    static string PublicBuild(VersionInfo meta) =>
        meta.Build.Length <= 40 && meta.Build.All(c => char.IsAsciiDigit(c) || c == '.') ? meta.Build : "";

    public static byte[] Encode(Snapshot snapshot, CancellationToken ct)
    {
        using var memory = new MemoryStream();
        using (var output = new StreamWriter(memory, new UTF8Encoding(false), 65536) { NewLine = "\n" })
        using (var db = Open(snapshot.File))
        {
            var meta = snapshot.Info;
            string build = PublicBuild(meta);
            // SC1 requires a language token. Membership has no display language.
            output.WriteLine($"SC1\t{build}\tNone\t{(meta.Partial ? 1 : 0)}\t{(meta.TablesOnly ? 1 : 0)}");
            using var query = CreateCommand(
                db,
                "SELECT id FROM items WHERE kind=$p0 AND scope=$p1 ORDER BY id",
                "",
                ""
            );
            query.Prepare();
            foreach (var g in Scopes(snapshot))
            {
                ct.ThrowIfCancellationRequested();
                List<string>? hashes = IsPath(g.Kind, g.Scope) ? new() : null;
                output.WriteLine($"#{g.Kind}\t{g.Scope}\t{(g.Warning == "" ? 0 : 1)}");
                query.Parameters[0].Value = g.Kind;
                query.Parameters[1].Value = g.Scope;
                using var reader = query.ExecuteReader();
                while (reader.Read())
                {
                    ct.ThrowIfCancellationRequested();
                    if (hashes == null)
                        output.WriteLine(reader.GetString(0));
                    else
                        hashes.Add(PathKey(reader.GetString(0)));
                }
                if (hashes != null)
                    foreach (var id in hashes.Distinct().Order(StringComparer.Ordinal))
                        output.WriteLine(id);
            }
        }
        var bytes = memory.ToArray();
        InventoryWire.Read(bytes, ct);
        return bytes;
    }

    public static string Import(string directory, GitVersion entry, CancellationToken ct)
    {
        var key = SignedFeed.Digest(JsonSerializer.SerializeToUtf8Bytes(entry with { Folder = "" }));
        Directory.CreateDirectory(directory);
        string dest = Path.Combine(directory, "shared-" + key + ".gbversion");
        if (File.Exists(dest))
            return dest;
        var bytes = entry.Load("items.tsv", InventoryWire.Limit);
        var layouts = entry.Load("layouts.tsv", 32_000_000);
        var digest = SignedFeed.Digest(bytes);
        if (digest != entry.Items || SignedFeed.Digest(layouts) != entry.Layouts)
            throw new InvalidDataException(UiText.Versions_InventoryChecksumFailed);
        string temp = dest + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var db = Open(temp, true))
            {
                using (var init = CreateCommand(db, Schema))
                    init.ExecuteNonQuery();
                using var tx = db.BeginTransaction();
                using var insert = CreateCommand(db, "INSERT INTO items VALUES($p0,$p1,$p2,'')", "", "", "");
                insert.Transaction = tx;
                insert.Prepare();
                string kind = "",
                    scope = "",
                    warning = "";
                long total = 0,
                    n = 0;
                void Flush()
                {
                    if (kind == "")
                        return;
                    using var save = CreateCommand(
                        db,
                        "INSERT INTO coverage VALUES($p0,$p1,$p2,$p3)",
                        kind,
                        scope,
                        n,
                        warning
                    );
                    save.Transaction = tx;
                    save.ExecuteNonQuery();
                }
                var header = InventoryWire.Read(
                    bytes,
                    ct,
                    (k, s, w) =>
                    {
                        Flush();
                        kind = k;
                        scope = s;
                        n = 0;
                        warning = w ? UiText.Versions_IncompleteOnContributorClient : "";
                        insert.Parameters[0].Value = k;
                        insert.Parameters[1].Value = s;
                    },
                    id =>
                    {
                        insert.Parameters[2].Value = id;
                        insert.ExecuteNonQuery();
                        n++;
                        total++;
                    }
                );
                Flush();
                if (header.Build != entry.Build || total != entry.Count)
                    throw new InvalidDataException(UiText.Versions_InventoryMetadataMismatch);
                using (
                    var create = CreateCommand(
                        db,
                        "CREATE TABLE exh_layouts(name TEXT PRIMARY KEY, layout BLOB NOT NULL) WITHOUT ROWID"
                    )
                )
                {
                    create.Transaction = tx;
                    create.ExecuteNonQuery();
                }
                using var add = CreateCommand(
                    db,
                    "INSERT INTO exh_layouts VALUES($p0,$p1)",
                    "",
                    Array.Empty<byte>()
                );
                add.Transaction = tx;
                using var lines = new StringReader(Encoding.UTF8.GetString(layouts));
                while (lines.ReadLine() is { } line)
                {
                    ct.ThrowIfCancellationRequested();
                    if (
                        line.Split('\t') is not [var name, var hex]
                        || name.Length is 0 or > 160
                        || hex.Length > 524286
                    )
                        throw new InvalidDataException(UiText.Versions_InvalidLayout);
                    var data = Convert.FromHexString(hex);
                    DecodeLayout(name, data);
                    add.Parameters[0].Value = name;
                    add.Parameters[1].Value = data;
                    add.ExecuteNonQuery();
                }
                var info = new VersionInfo(
                    entry.Label,
                    entry.Region,
                    header.Build,
                    "shared-" + key,
                    header.Language,
                    entry.Date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc),
                    header.Partial,
                    header.TablesOnly,
                    total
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
            try
            {
                File.Move(temp, dest);
            }
            catch (IOException) when (File.Exists(dest)) { }
            return dest;
        }
        finally
        {
            File.Delete(temp);
        }
    }

    internal static GitVersion Export(
        Snapshot snapshot,
        string checkout,
        string region,
        string label,
        CancellationToken ct
    )
    {
        if (snapshot.Shared)
            throw new InvalidOperationException(UiText.Versions_ChooseALocalScan);
        if (!GitVersion.Regions.Contains(region) || !GitVersion.Valid(label))
            throw new ArgumentException(UiText.Versions_UseAPublicPatchLabelWithLetters);
        if (!Directory.Exists(Path.Combine(checkout, ".git")) && !File.Exists(Path.Combine(checkout, ".git")))
            throw new ArgumentException(UiText.Versions_SelectTheRootOfAGitCheckout);
        var root = Path.Combine(checkout, "inventories");
        if (!Directory.Exists(root))
            throw new IOException(UiText.Versions_InventoriesFolderRequired);
        foreach (var parent in new[] { root, Path.Combine(root, region) })
        {
            Directory.CreateDirectory(parent);
            if (File.GetAttributes(parent).HasFlag(FileAttributes.ReparsePoint))
                throw new IOException(parent);
        }
        var folder = Path.Combine(root, region, label);
        if (Directory.Exists(folder))
            throw new IOException(UiText.Versions_VersionAlreadyExistsExportToANew);
        var tmp = folder + "." + Guid.NewGuid().ToString("N") + ".tmp";
        Directory.CreateDirectory(tmp);
        try
        {
            var items = Encode(snapshot, ct);
            var layouts = new StringBuilder();
            using var db = Open(snapshot.File);
            using var exists = CreateCommand(
                db,
                "SELECT 1 FROM sqlite_master WHERE type='table' AND name='exh_layouts'"
            );
            if (exists.ExecuteScalar() != null)
            {
                using var cmd = CreateCommand(db, "SELECT name,layout FROM exh_layouts ORDER BY name");
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    ct.ThrowIfCancellationRequested();
                    layouts
                        .Append(r.GetString(0))
                        .Append('\t')
                        .Append(Convert.ToHexString((byte[])r[1]))
                        .Append('\n');
                }
            }
            var bytes = Encoding.UTF8.GetBytes(layouts.ToString());
            var info = snapshot.Info;
            var meta = new GitVersion(
                region,
                label,
                PublicBuild(info),
                DateOnly.FromDateTime(info.Captured),
                info.Count,
                SignedFeed.Digest(items),
                SignedFeed.Digest(bytes),
                layouts.Length == 0 ? 1 : 2
            );
            File.WriteAllBytes(Path.Combine(tmp, "items.tsv"), items);
            File.WriteAllBytes(Path.Combine(tmp, "layouts.tsv"), bytes);
            File.WriteAllText(
                Path.Combine(tmp, "version.json"),
                JsonSerializer
                    .Serialize(meta, new JsonSerializerOptions { WriteIndented = true })
                    .Replace("\r\n", "\n") + "\n"
            );
            ct.ThrowIfCancellationRequested();
            Directory.Move(tmp, folder);
            return meta with { Folder = folder };
        }
        finally
        {
            if (Directory.Exists(tmp))
                Directory.Delete(tmp, true);
        }
    }
}
