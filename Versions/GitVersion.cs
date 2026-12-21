using System.Text.Json;
using System.Text.RegularExpressions;

namespace Godbert.Versions;

sealed record GitVersion(
    string Region,
    string Label,
    string Build,
    DateOnly Date,
    long Count,
    string Items,
    string Layouts,
    int Scanner
)
{
    internal static readonly string[] Regions = ["global", "cn", "kr", "tc", "benchmark"];
    internal string Folder { get; init; } = "";

    public override string ToString() =>
        string.Format(UiText.Versions_InventorySummary, Region, Label, Build, Count);

    internal static bool Valid(string text) =>
        Regex.IsMatch(text, @"\A[A-Za-z0-9][A-Za-z0-9_.-]{0,62}(?<!\.)\z")
        && !text.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase);

    internal byte[] Load(string name, int limit)
    {
        var file = new FileInfo(Path.Combine(Folder, name));
        if (file.Length > limit || file.Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new IOException(file.FullName);
        return File.ReadAllBytes(file.FullName);
    }

    internal static GitVersion[] List(string checkout)
    {
        var root = Path.Combine(checkout, "inventories");
        if (!Directory.Exists(root))
            return [];
        var result = new List<GitVersion>();
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            MaxRecursionDepth = 2,
            AttributesToSkip = FileAttributes.ReparsePoint,
        };
        foreach (var path in Directory.EnumerateFiles(root, "version.json", options))
        {
            var dir = Path.GetDirectoryName(path)!;
            if (dir.EndsWith(".tmp", StringComparison.Ordinal))
                continue;
            if (
                new FileInfo(path).Length > 8192
                || JsonSerializer.Deserialize<GitVersion>(File.ReadAllBytes(path)) is not { } meta
                || !Regions.Contains(meta.Region)
                || string.IsNullOrEmpty(meta.Label)
                || !Valid(meta.Label)
                || meta.Scanner is < 1 or > 2
                || meta.Count is < 1 or > 12_000_000
                || meta.Build == null
                || !Regex.IsMatch(meta.Build, @"\A[0-9.]{0,40}\z")
                || meta.Items is not { Length: 64 }
                || meta.Layouts is not { Length: 64 }
                || dir != Path.Combine(root, meta.Region, meta.Label)
            )
                throw new InvalidDataException(path);
            result.Add(meta with { Folder = dir });
        }
        return result.OrderByDescending(x => x.Date).ToArray();
    }
}
