using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace SaintCoinach.Paths;

public sealed record Candidate(
    string Pack,
    string Path,
    string FolderHash,
    string FileHash,
    string FullHash,
    string Evidence
)
{
    static readonly uint[] Table = Enumerable
        .Range(0, 256)
        .Select(i =>
        {
            uint v = (uint)i;
            for (int j = 0; j < 8; j++)
                v = (v >> 1) ^ ((v & 1) == 1 ? 0xedb88320u : 0);
            return v;
        })
        .ToArray();

    public static uint Hash(ReadOnlySpan<char> value)
    {
        uint crc = uint.MaxValue;
        foreach (var c in value)
        {
            if (c > 127)
                throw new InvalidDataException("Non-ASCII path");
            crc = (crc >> 8) ^ Table[(byte)(crc ^ (uint)(c is >= 'A' and <= 'Z' ? c + 32 : c))];
        }
        return crc;
    }

    public static void ValidatePath(string path)
    {
        if (
            path.Length is < 3 or > 512
            || !path.Contains('/')
            || path.Any(c => c is < ' ' or > '~' or >= 'A' and <= 'Z' || ":*?\"<>|\\".Contains(c))
            || path.Split('/')
                .Any(x => x is "" or "." or ".." || x.EndsWith('.') || x.StartsWith(' ') || x.EndsWith(' '))
        )
            throw new InvalidDataException("Invalid game path: " + path);
    }

    public static void ValidatePack(string pack)
    {
        if (!Regex.IsMatch(pack, @"\A[0-9a-f]{6}\z"))
            throw new InvalidDataException("Invalid pack");
    }

    public static Candidate Create(string pack, string path, string proof)
    {
        ValidatePack(pack);
        ValidatePath(path);
        if (proof is not ("index" or "index2" or "both"))
            throw new InvalidDataException("Invalid evidence");
        int split = path.LastIndexOf('/');
        return new(
            pack,
            path,
            Hash(path.AsSpan(0, split)).ToString("x8"),
            Hash(path.AsSpan(split + 1)).ToString("x8"),
            Hash(path).ToString("x8"),
            proof
        );
    }
}

public sealed record Proposal(int SchemaVersion, Candidate[] Paths)
{
    public static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        WriteIndented = true,
    };

    public static Proposal Parse(byte[] bytes)
    {
        if (
            bytes.Length > 1048576
            || JsonSerializer.Deserialize<Proposal>(bytes, Json)
                is not { SchemaVersion: 1, Paths.Length: > 0 and <= 1000 } p
        )
            throw new InvalidDataException("Expected 1 to 1000 paths, at most 1 MiB");
        HashSet<(string, string)> unique = [];
        foreach (var c in p.Paths)
            if (c != Candidate.Create(c.Pack, c.Path, c.Evidence) || !unique.Add((c.Pack, c.Path)))
                throw new InvalidDataException("Duplicate or hash mismatch: " + c.Path);
        return p;
    }

    public void Save(string file)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(this, Json);
        Parse(bytes);
        using var stream = File.Open(file, FileMode.CreateNew);
        stream.Write(bytes);
    }
}
