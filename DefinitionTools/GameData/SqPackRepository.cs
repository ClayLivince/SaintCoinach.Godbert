using System.Buffers.Binary;
using System.IO.Compression;

namespace SaintCoinach.Schema.GameData;

/// <summary>
/// Minimal read-only access to the "ffxiv" SqPack repository of a client: enough to read the
/// Excel list, headers and data files (category 0x0A). Only standard (type 2) files are supported.
/// </summary>
public sealed class SqPackRepository : IDisposable
{
    private readonly string _ffxivDir;
    private readonly bool _fullPathIndex;
    private readonly Dictionary<string, Dictionary<ulong, (int Dat, long Offset)>> _indexes = new();
    private readonly Dictionary<string, FileStream> _dats = new();
    private readonly object _lock = new();

    /// <summary>Client root (the folder containing "game"), the "game" folder or the "sqpack" folder.</summary>
    public string RootPath { get; }

    public SqPackRepository(string path)
    {
        RootPath = path;
        _ffxivDir =
            ResolveFfxivDir(path)
            ?? throw new DirectoryNotFoundException($"No sqpack/ffxiv folder found under '{path}'.");
        _fullPathIndex = !File.Exists(Path.Combine(_ffxivDir, "0a0000.win32.index"));
    }

    private static string? ResolveFfxivDir(string path)
    {
        string[] candidates =
        [
            Path.Combine(path, "game", "sqpack", "ffxiv"),
            Path.Combine(path, "sqpack", "ffxiv"),
            Path.Combine(path, "ffxiv"),
            path,
        ];
        return candidates.FirstOrDefault(c =>
            File.Exists(Path.Combine(c, "0a0000.win32.index"))
            || File.Exists(Path.Combine(c, "0a0000.win32.index2"))
        );
    }

    /// <summary>Reads the game version from ffxivgame.ver if it can be found next to sqpack.</summary>
    public string? GameVersion
    {
        get
        {
            var sqpack = Directory.GetParent(_ffxivDir)!;
            var ver = Path.Combine(sqpack.Parent!.FullName, "ffxivgame.ver");
            return File.Exists(ver) ? File.ReadAllText(ver).Trim() : null;
        }
    }

    public bool FileExists(string path)
    {
        var (pack, key) = Locate(path);
        return GetIndex(pack).ContainsKey(key);
    }

    public byte[]? ReadFile(string path)
    {
        var (pack, key) = Locate(path);
        if (!GetIndex(pack).TryGetValue(key, out var entry))
            return null;
        lock (_lock)
        {
            var stream = GetDat(pack, entry.Dat);
            return ReadStandardFile(stream, entry.Offset);
        }
    }

    private (string Pack, ulong Key) Locate(string path)
    {
        path = path.Replace('\\', '/').Trim('/');
        var slash = path.LastIndexOf('/');
        if (slash < 0)
            throw new ArgumentException($"Path '{path}' has no folder.", nameof(path));
        var category = path[..path.IndexOf('/')].ToLowerInvariant();
        if (category != "exd")
            throw new NotSupportedException($"Only the exd category is supported (got '{category}').");
        if (_fullPathIndex)
            return ("0a0000", Crc32.ComputePath(path));
        var folderHash = Crc32.ComputePath(path[..slash]);
        var fileHash = Crc32.ComputePath(path[(slash + 1)..]);
        return ("0a0000", ((ulong)folderHash << 32) | fileHash);
    }

    private Dictionary<ulong, (int Dat, long Offset)> GetIndex(string pack)
    {
        lock (_lock)
        {
            if (_indexes.TryGetValue(pack, out var index))
                return index;
            index = LoadIndex(Path.Combine(_ffxivDir, $"{pack}.win32.index" + (_fullPathIndex ? "2" : "")));
            _indexes[pack] = index;
            return index;
        }
    }

    private Dictionary<ulong, (int Dat, long Offset)> LoadIndex(string file)
    {
        var data = File.ReadAllBytes(file);
        var headerOffset = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(0x0C));
        var filesOffset = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(headerOffset + 0x08));
        var filesLength = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(headerOffset + 0x0C));
        int stride = _fullPathIndex ? 8 : 16;
        var result = new Dictionary<ulong, (int, long)>(filesLength / stride);
        for (var p = filesOffset; p < filesOffset + filesLength; p += stride)
        {
            ulong key = _fullPathIndex
                ? BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(p))
                : BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(p));
            var raw = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(p + stride / 2));
            if ((raw & 1) != 0)
                continue;
            var dat = (int)((raw & 0xF) >> 1);
            var offset = (long)(raw & 0xFFFFFFF0u) * 8;
            result[key] = (dat, offset);
        }
        return result;
    }

    private FileStream GetDat(string pack, int dat)
    {
        var name = $"{pack}.win32.dat{dat}";
        if (!_dats.TryGetValue(name, out var stream))
        {
            stream = new FileStream(
                Path.Combine(_ffxivDir, name),
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read
            );
            _dats[name] = stream;
        }
        return stream;
    }

    private static byte[] ReadStandardFile(Stream stream, long offset)
    {
        Span<byte> lenBuf = stackalloc byte[4];
        stream.Position = offset;
        stream.ReadExactly(lenBuf);
        var headerLength = BinaryPrimitives.ReadInt32LittleEndian(lenBuf);
        var header = new byte[headerLength];
        stream.Position = offset;
        stream.ReadExactly(header);

        var type = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(0x04));
        if (type != 2)
            throw new NotSupportedException($"Unsupported SqPack file type {type}.");
        var rawSize = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(0x08));
        var blockCount = BinaryPrimitives.ReadInt16LittleEndian(header.AsSpan(0x14));

        var output = new byte[rawSize];
        var written = 0;
        for (var i = 0; i < blockCount; i++)
        {
            var blockOffset = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(0x18 + i * 8));
            written += ReadBlock(stream, offset + headerLength + blockOffset, output.AsSpan(written));
        }
        if (written != rawSize)
            throw new InvalidDataException($"File size mismatch ({written} != {rawSize}).");
        return output;
    }

    private static int ReadBlock(Stream stream, long position, Span<byte> destination)
    {
        const int CompressionThreshold = 32000;
        Span<byte> header = stackalloc byte[16];
        stream.Position = position;
        stream.ReadExactly(header);
        var sourceSize = BinaryPrimitives.ReadInt32LittleEndian(header[0x08..]);
        var rawSize = BinaryPrimitives.ReadInt32LittleEndian(header[0x0C..]);
        var target = destination[..rawSize];
        if (sourceSize >= CompressionThreshold)
        {
            stream.ReadExactly(target);
            return rawSize;
        }
        var compressed = new byte[sourceSize];
        stream.ReadExactly(compressed);
        using var deflate = new DeflateStream(new MemoryStream(compressed), CompressionMode.Decompress);
        deflate.ReadExactly(target);
        return rawSize;
    }

    public void Dispose()
    {
        foreach (var s in _dats.Values)
            s.Dispose();
        _dats.Clear();
    }
}
