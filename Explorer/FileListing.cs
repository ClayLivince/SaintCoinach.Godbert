namespace Godbert.Explorer;

enum FileOrder
{
    Ascending,
    Descending,
    Type,
}

enum FileGrouping
{
    None,
    Folder,
    Type,
}

static class FileListing
{
    static readonly StringComparer comparer = StringComparer.OrdinalIgnoreCase;

    public static string Extension(Asset asset) => Path.GetExtension(asset.DisplayPath);

    public static Asset[] Sort(IEnumerable<Asset> files, FileOrder order)
    {
        string Name(Asset file) => Path.GetFileName(file.DisplayPath);
        var sorted = order switch
        {
            FileOrder.Type => files.OrderBy(Extension, comparer).ThenBy(Name, comparer),
            FileOrder.Descending => files.OrderByDescending(Name, comparer),
            _ => files.OrderBy(Name, comparer),
        };
        return sorted.ThenBy(file => file.Path, comparer).ToArray();
    }

    public static Part[] Groups(Asset[] files, FileGrouping grouping, FileOrder order)
    {
        // Folder ranges must always refer to the original path-sorted index.
        if (grouping == FileGrouping.Folder)
            return Part.Folders(files, 0, files.Length, 0, order).ToArray();
        return files
            .GroupBy(Extension, comparer)
            .OrderBy(group => group.Key, comparer)
            .Select(group =>
            {
                var entries = Sort(group, order);
                var label =
                    group.Key.Length == 0 ? UiText.Explorer_NoExtension : group.Key.ToLowerInvariant();
                return new Part(
                    $"{label}    ({entries.Length:N0})",
                    () => entries.Select(file => new Part(file.DisplayPath, File: file)),
                    Range: new ArraySegment<Asset>(entries)
                );
            })
            .ToArray();
    }
}
