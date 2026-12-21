namespace Godbert.Desktop;

sealed partial class Shell
{
    internal string? CompareFile,
        CompareInstallation;

    // Snapshots are immutable. Keep just the last pair while navigating between sheets.
    internal (string Current, string Prior, Dictionary<string, long> Counts)? RowCounts;
    internal readonly Dictionary<string, int> CompareModes = new();
}
