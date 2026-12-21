namespace SaintCoinach.Distribution;

public static class InstallationPaths
{
    // A portable launcher lives one level above the managed entry point.
    // Regular builds and dotnet-hosted tools keep their existing base directory.
    public static string Root { get; } = ResolveRoot();

    static string ResolveRoot()
    {
        var managedDirectory = new DirectoryInfo(AppContext.BaseDirectory);
        if (
            managedDirectory.Name.Equals("lib", StringComparison.OrdinalIgnoreCase)
            && managedDirectory.Parent is { } parent
            && string.Equals(
                parent.FullName,
                Path.GetDirectoryName(Environment.ProcessPath),
                StringComparison.OrdinalIgnoreCase
            )
        )
            return parent.FullName;
        return AppContext.BaseDirectory;
    }
}
