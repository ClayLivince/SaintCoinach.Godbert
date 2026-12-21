using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Godbert.Explorer;
using Godbert.Versions;
using Godbert.Workspace;

namespace Godbert.Sounds;

// Keep one replaceable catalog per installation and language. Snapshots are applied separately.
sealed record SoundCatalogCache(string FileName, string Stamp)
{
    // Only the index identity and display metadata belong on disk. Never serialize an open pack.
    readonly record struct Entry(
        string Scope,
        string Id,
        uint? Folder,
        uint Key,
        string Path,
        long Offset,
        byte Dat,
        SoundCategory Category,
        string Name,
        string Numbers,
        int MusicId,
        string Maps,
        bool Inferred,
        int? CutsceneExpansion,
        CutsceneDialogue? Dialogue
    );

    public static SoundCatalogCache? Create(Session session, Settings settings)
    {
        try
        {
            var file = Path.Combine(
                Settings.Folder,
                "Sounds",
                $"{VersionStore.Installation(session)}-{session.Language}.json.gz"
            );
            var inputs = new StringBuilder("sound-catalog-v1|")
                .Append(VersionStore.Stamp(session))
                .Append('|')
                .Append(UiText.Culture?.Name ?? System.Globalization.CultureInfo.CurrentUICulture.Name);
            void IncludeFile(string path)
            {
                if (string.IsNullOrWhiteSpace(path))
                    return;
                var info = new FileInfo(path);
                inputs.Append('|').Append(info.FullName);
                if (info.Exists)
                    inputs.Append(':').Append(info.Length).Append(':').Append(info.LastWriteTimeUtc.Ticks);
            }
            void IncludeReviews(string directory)
            {
                if (Directory.Exists(directory))
                    foreach (
                        var path in Directory
                            .EnumerateFiles(directory, "*.json")
                            .Order(StringComparer.Ordinal)
                    )
                        IncludeFile(path);
            }

            IncludeFile(settings.Database);
            if (settings.Paths is { Ready: true } paths)
            {
                if (paths.GitRoot.Length > 0)
                {
                    foreach (var pack in session.Archives.Where(SoundCatalog.IsSoundPack))
                        IncludeFile(Path.Combine(paths.GitRoot, "Paths", $"{pack.Id:x6}.txt"));
                    IncludeReviews(Path.Combine(paths.GitRoot, "proposals"));
                }
                else
                {
                    IncludeFile(Path.Combine(paths.Cache, "current.json"));
                    IncludeFile(paths.KeyFile);
                }
                IncludeReviews(Path.Combine(paths.ReviewRoot, "approved"));
            }
            // Local definition edits can change names without changing any SqPack indexes.
            var definitions = session.Game.DefinitionSource;
            inputs.Append('|').Append(definitions);
            if (Directory.Exists(definitions))
                foreach (
                    var sheet in new[]
                    {
                        nameof(Xiv.BGM),
                        nameof(Xiv.Orchestrion),
                        nameof(Xiv.OrchestrionPath),
                        nameof(Xiv.BGMSituation),
                        nameof(Xiv.BGMSwitch),
                        nameof(Xiv.Map),
                        nameof(Xiv.TerritoryType),
                        nameof(Xiv.PlaceName),
                        nameof(Xiv.Cutscene),
                        nameof(Xiv.ENpcBase),
                        nameof(Xiv.ENpcResident),
                    }
                )
                    IncludeFile(Path.Combine(definitions, sheet + ".json"));
            return new(file, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(inputs.ToString()))));
        }
        catch (Exception error)
            when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Settings.Log(error.Message);
            return null;
        }
    }

    public async Task<SoundItem[]?> ReadAsync(Session session, CancellationToken token)
    {
        if (!File.Exists(FileName))
            return null;
        try
        {
            using var input = File.Open(
                FileName,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read | FileShare.Delete
            );
            var stampBytes = new byte[Stamp.Length];
            input.ReadExactly(stampBytes);
            if (!stampBytes.AsSpan().SequenceEqual(Encoding.ASCII.GetBytes(Stamp)))
                return null;
            using var compressed = new GZipStream(input, CompressionMode.Decompress);
            var packs = session
                .Archives.Where(SoundCatalog.IsSoundPack)
                .ToDictionary(
                    VersionKey.Pack,
                    info => new Lazy<SC.Pack>(() => session.Packs.GetPack(info.Identifier, info.DVariant))
                );
            var items = new List<SoundItem>();
            await foreach (
                var entry in JsonSerializer.DeserializeAsyncEnumerable<Entry>(
                    compressed,
                    cancellationToken: token
                )
            )
            {
                token.ThrowIfCancellationRequested();
                if (
                    string.IsNullOrEmpty(entry.Scope)
                    || !packs.TryGetValue(entry.Scope, out var pack)
                    || string.IsNullOrEmpty(entry.Path)
                    || string.IsNullOrEmpty(entry.Id)
                    || entry.Name == null
                    || entry.Numbers == null
                    || entry.Maps == null
                    || !Enum.IsDefined(entry.Category)
                )
                    return null;
                var asset = new Asset(
                    pack.Value,
                    entry.Folder,
                    entry.Key,
                    entry.Path,
                    entry.Offset,
                    entry.Dat
                );
                asset.RestoreExtension(".scd");
                items.Add(
                    new SoundItem(asset, entry.Scope, entry.Id, entry.Category, entry.Name)
                    {
                        Numbers = entry.Numbers,
                        MusicId = entry.MusicId,
                        Maps = entry.Maps,
                        Inferred = entry.Inferred,
                        Voice =
                            entry.Category == SoundCategory.Voice
                                ? SoundPaths.DescribeVoice(entry.Path)
                                : default,
                        CutsceneExpansion = entry.CutsceneExpansion,
                        Dialogue = entry.Dialogue,
                    }
                );
            }
            return items.Count == 0 ? null : items.ToArray();
        }
        catch (Exception error)
            when (error is IOException or UnauthorizedAccessException or InvalidDataException or JsonException
            )
        {
            Settings.Log(error.Message);
            return null;
        }
    }

    public async Task SaveAsync(SoundItem[] items, CancellationToken token)
    {
        if (items.Length == 0)
            return;
        var temporary = FileName + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FileName)!);
            try
            {
                using (var output = File.Create(temporary))
                {
                    output.Write(Encoding.ASCII.GetBytes(Stamp));
                    using var compressed = new GZipStream(output, CompressionLevel.Fastest);
                    var entries = items.Select(item => new Entry(
                        item.Scope,
                        item.Id,
                        item.File.Folder,
                        item.File.Key,
                        item.File.Path,
                        item.File.Offset,
                        item.File.Dat,
                        item.Category,
                        item.Name,
                        item.Numbers,
                        item.MusicId,
                        item.Maps,
                        item.Inferred,
                        item.CutsceneExpansion,
                        item.Dialogue
                    ));
                    await JsonSerializer.SerializeAsync(compressed, entries, cancellationToken: token);
                }
                token.ThrowIfCancellationRequested();
                File.Move(temporary, FileName, overwrite: true);
            }
            finally
            {
                File.Delete(temporary);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            Settings.Log(error.Message);
        }
    }
}
