using System.IO.Compression;

namespace SaintCoinach.Distribution;

public static class GitRuntime
{
    const string Version = "2.56.1.2";
    const string Url =
        "https://github.com/git-for-windows/git/releases/download/v2.56.1.windows.2/MinGit-"
        + Version
        + "-64-bit.zip";
    const string Sha = "e9a9cad9be796c049d2bf709aadb728d85615011675b8e0c67548bda66f30d28";
    static string PrivateRoot =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Godbert.V2",
            "tools",
            "MinGit-" + Version
        );

    public static string? Find()
    {
        var exe = OperatingSystem.IsWindows() ? "git.exe" : "git";
        var paths = (Environment.GetEnvironmentVariable("PATH") ?? "")
            .Split(Path.PathSeparator)
            .Select(p => p.Trim('"'))
            .Where(Path.IsPathFullyQualified)
            .Select(p => Path.Combine(p, exe));
        if (OperatingSystem.IsWindows())
            paths = paths.Concat(
                new[]
                {
                    Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                        "Git",
                        "cmd",
                        exe
                    ),
                    Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                        "Programs",
                        "Git",
                        "cmd",
                        exe
                    ),
                    Path.Combine(InstallationPaths.Root, "tools", "MinGit", "cmd", exe),
                    Path.Combine(PrivateRoot, "cmd", exe),
                }
            );
        return paths.FirstOrDefault(File.Exists);
    }

    public static async Task Install(CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows() || !Environment.Is64BitOperatingSystem)
            throw new PlatformNotSupportedException("Install Git for your platform.");
        if (Find() != null)
            return;
        using var client = new HttpClient
        {
            Timeout = TimeSpan.FromMinutes(4),
            MaxResponseContentBufferSize = 54_000_000,
        };
        var bytes = await client.GetByteArrayAsync(Url, ct);
        await InstallArchive(bytes, PrivateRoot, ct);
    }

    static async Task PublishInstallation(string staging, string destination, CancellationToken token)
    {
        // Windows can briefly lock a freshly extracted executable. Retry just the rename,
        // keeping the verified files and never replacing an existing installation.
        const int maxRetries = 5;
        for (int retry = 0; ; retry++)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                Directory.Move(staging, destination);
                return;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                if (File.Exists(Path.Combine(destination, "cmd", "git.exe")))
                    return;
                if (retry >= maxRetries || Directory.Exists(destination))
                    throw;
                await Task.Delay(TimeSpan.FromMilliseconds(100 * (1 << retry)), token);
            }
        }
    }

    static async Task InstallArchive(byte[] bytes, string destination, CancellationToken ct)
    {
        if (SignedFeed.Digest(bytes) != Sha)
            throw new InvalidDataException("Invalid MinGit checksum.");
        var tmp = destination + "-" + Guid.NewGuid().ToString("N");
        try
        {
            await Task.Run(
                () =>
                {
                    ZipFile.ExtractToDirectory(new MemoryStream(bytes), tmp);
                    ct.ThrowIfCancellationRequested();
                    if (!File.Exists(Path.Combine(tmp, "cmd", "git.exe")))
                        throw new IOException("Invalid MinGit package.");
                },
                ct
            );
            await PublishInstallation(tmp, destination, ct);
        }
        finally
        {
            if (Directory.Exists(tmp))
                Directory.Delete(tmp, true);
        }
    }
}
