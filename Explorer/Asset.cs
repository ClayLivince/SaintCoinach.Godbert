using System.Text;
using Godbert.Workspace;
using Microsoft.Data.Sqlite;

namespace Godbert.Explorer;

sealed record Asset(SC.Pack Pack, uint? Folder, uint Key, string Path, long Offset, byte Dat)
{
    // Keep the index identity immutable. Guessed names must never enter the path database.
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Asset, string> suggestedPaths =
        new();
    public bool HasPlaceholder =>
        Path.StartsWith('~') && Path.EndsWith(".bin", StringComparison.OrdinalIgnoreCase);
    public string DisplayPath => suggestedPaths.TryGetValue(this, out var name) ? name : Path;

    internal string? DetectExtension(SC.File? opened = null)
    {
        try
        {
            var cache = AssetTypeCache.For(Pack);
            if (cache != null && cache.TryRead(this, out var stored))
                return stored;
            var extension = AssetFormat.InferExtension(opened ?? Open());
            cache?.Record(this, extension);
            return extension;
        }
        catch (Exception error) when (error is not (OperationCanceledException or OutOfMemoryException))
        {
            // Empty or unreadable entries still have a usable index identity.
            return null;
        }
    }

    public string ResolveDisplayPath(SC.File? opened = null)
    {
        if (!HasPlaceholder)
            return Path;
        return suggestedPaths.GetValue(
            this,
            asset =>
            {
                var extension = asset.DetectExtension(opened);
                return string.IsNullOrEmpty(extension)
                    ? asset.Path
                    : System.IO.Path.ChangeExtension(asset.Path, extension);
            }
        );
    }

    internal void RestoreExtension(string extension)
    {
        if (HasPlaceholder)
            suggestedPaths.Add(this, System.IO.Path.ChangeExtension(Path, extension));
    }

    public bool MatchesPath(string query)
    {
        int dot = query.LastIndexOf('.');
        var name =
            HasPlaceholder
            && dot >= 0
            && Path.AsSpan(0, Path.Length - 4)
                .EndsWith(query.AsSpan(0, dot), StringComparison.OrdinalIgnoreCase)
                ? ResolveDisplayPath()
                : DisplayPath;
        return name.Contains(query, StringComparison.OrdinalIgnoreCase);
    }

    public override string ToString() => DisplayPath;

    public SC.File Open() => Pack.OpenEntry(Folder, Key);

    public static Asset[] List(
        Session s,
        PackInfo info,
        string database,
        CancellationToken token,
        SaintCoinach.Paths.PathFeed? feed = null
    )
    {
        AssetTypeCache.Attach(s, info);
        return List(s.Packs, info, database, token, feed);
    }

    public static Asset[] List(
        SC.PackCollection packs,
        PackInfo info,
        string database,
        CancellationToken token,
        SaintCoinach.Paths.PathFeed? feed = null
    )
    {
        var pack = packs.GetPack(info.Identifier, info.DVariant);
        var entries = new List<Asset>();
        var names = new Dictionary<ulong, string>();
        if (feed != null)
        {
            names = feed.Resolve(info.Id.ToString("x6"), pack.UsesFullHashes, token);
        }
        if (File.Exists(database))
        {
            try
            {
                using var connection = new SqliteConnection(
                    new SqliteConnectionStringBuilder
                    {
                        DataSource = database,
                        Mode = SqliteOpenMode.ReadOnly,
                        Pooling = false,
                    }.ToString()
                );
                connection.Open();
                var legacy = SaintCoinach.Paths.PathFeed.ReadLegacyDatabase(
                    connection,
                    info.Id,
                    pack.UsesFullHashes,
                    token
                );
                // A partial feed should not hide names that are present only in the bundled database.
                foreach (var pair in legacy)
                    names.TryAdd(pair.Key, pair.Value);
            }
            catch (SqliteException error) when (names.Count > 0)
            {
                Settings.Log($"Using path catalog only. Could not read {database}: {error.Message}");
            }
        }
        foreach (var (folder, key, offset, dat) in pack.Entries(token))
        {
            ulong identity = SC.Pack.Identity(folder, key);
            var path =
                names.GetValueOrDefault(identity)
                ?? (folder.HasValue ? $"~{folder:x8}/{key:x8}.bin" : $"~{key:x8}.bin");
            entries.Add(new(pack, folder, key, path, offset, dat));
        }
        entries.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Path, b.Path));
        return entries.ToArray();
    }

    internal static (Asset[] Hits, int Skipped) SearchContents(
        Asset[] source,
        byte[] needle,
        CancellationToken token,
        IProgress<int>? progress = null
    )
    {
        if (needle.Length == 0)
            throw new ArgumentException(UiText.Explorer_EnterTextOrHexadecimalBytes);
        var matches = new List<Asset>();
        int skipped = 0;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        foreach (var (index, item) in source.Index())
        {
            token.ThrowIfCancellationRequested();
            if (clock.ElapsedMilliseconds >= 200)
            {
                progress?.Report(index);
                clock.Restart();
            }
            try
            {
                var file = item.Open();
                if (file.CommonHeader.Length > 48L * 1024 * 1024)
                {
                    skipped++;
                    continue;
                }
                if (Data(file).AsSpan().IndexOf(needle) >= 0)
                    matches.Add(item);
            }
            catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException))
            {
                if (++skipped <= 3)
                    Settings.Log($"{item.Path}: {ex.Message}");
            }
        }
        return (matches.ToArray(), skipped);
    }

    public static string Hex(byte[] bytes, int limit = 16384, long offset = 0)
    {
        var result = new StringBuilder();
        for (int i = 0; i < Math.Min(limit, bytes.Length); i += 16)
        {
            result.Append($"{i + offset:X8}   ");
            for (int j = 0; j < 16; j++)
                result.Append(i + j < bytes.Length ? $"{bytes[i + j]:X2} " : "   ");
            result.Append("  ");
            for (int j = i; j < i + 16 && j < bytes.Length; j++)
                result.Append(bytes[j] is >= 32 and < 127 ? (char)bytes[j] : '.');
            result.AppendLine();
        }
        if (bytes.Length > limit)
            result.AppendLine(UiText.Explorer_PreviewTruncated);
        return result.ToString();
    }

    public static string ExportName(string root, string asset)
    {
        string[] parts = asset.Split('/', '\\');
        if (parts.Any(p => string.IsNullOrWhiteSpace(p) || p == ".." || p == "." || p != SafeFileName(p)))
            throw new InvalidDataException(UiText.Explorer_InvalidArchivePath);
        string full = System.IO.Path.GetFullPath(System.IO.Path.Combine(root, System.IO.Path.Combine(parts)));
        if (
            !full.StartsWith(
                System.IO.Path.GetFullPath(root) + System.IO.Path.DirectorySeparatorChar,
                StringComparison.OrdinalIgnoreCase
            )
        )
            throw new InvalidDataException(UiText.Explorer_InvalidArchivePath);
        return full;
    }

    public static byte[] Data(SC.File file)
    {
        if (file.CommonHeader.Length > 256L * 1024 * 1024)
            throw new IOException(UiText.Explorer_FileIsOverThe256MiBExtraction);
        return AssetData.Extract(file);
    }

    public static string HeaderPreview(SC.File file, string path)
    {
        var header = Header.Parse(System.IO.Path.GetFileNameWithoutExtension(path), Data(file));
        return string.Format(
                UiText.Explorer_EXHVariantColumnsBytesPerRow,
                header.Variant,
                header.ColumnCount,
                header.FixedSizeDataLength
            )
            + string.Join("  ", header.AvailableLanguages)
            + "\n\n"
            + string.Join(
                "\n",
                header.Columns.Select(c => $"{c.Index, 4}   0x{c.Offset:X4}   {c.ValueType}")
            );
    }

    public static string Describe(SC.File file)
    {
        var i = file.Index;
        return string.Format(
            UiText.Explorer_ArchiveEntryDetails,
            file.CommonHeader.FileType,
            i.DatFile,
            i.Offset,
            i.FileKey
        );
    }
}
