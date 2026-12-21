using Godbert.Reviews;
using Godbert.Versions;
using SaintCoinach.Distribution;
using SaintCoinach.Paths;

namespace Godbert.Workspace;

sealed class GitSources
{
    public string Definitions { get; set; } = "";
    public string Paths { get; set; } = "";
    public string DefinitionRoot { get; set; } = "";
    public string VersionRoot { get; set; } = "";
    public bool AutoUpdate { get; set; }
    internal bool NeedsGit =>
        new[] { Definitions, Paths }.Any(s => s.Length > 0 && !Path.IsPathFullyQualified(s));
    internal bool NeedsPathCheckout =>
        Paths != ""
        && !Path.IsPathFullyQualified(Paths)
        && (VersionRoot == "" || !Directory.Exists(Path.Combine(VersionRoot, "Paths")));

    static readonly Lazy<string> Storage = new(() =>
    {
        var fallback = Path.Combine(Settings.Folder, "git");
        if (Directory.Exists(fallback))
            return fallback;
        // Keep test checkouts separate from any installation next to the executable.
        var program = Environment.GetCommandLineArgs().Contains("--check")
            ? Path.Combine(Settings.Folder, "portable")
            : InstallationPaths.Root;
        try
        {
            var folder = Path.Combine(program, "Data", "Git");
            Directory.CreateDirectory(folder);
            using var probe = new FileStream(
                Path.Combine(folder, Guid.NewGuid().ToString("N")),
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                1,
                FileOptions.DeleteOnClose
            );
            return folder;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return fallback;
        }
    });
    static string Cache => Storage.Value;

    internal const string ProjectPaths = "https://github.com/ClayLivince/SaintCoinach.Paths.git";

    // Local database and bundled definitions remain available when either remote is offline.
    internal static GitSources Project() =>
        new()
        {
            Definitions = "https://github.com/ClayLivince/SaintCoinach.Definitions.git",
            Paths = ProjectPaths,
            AutoUpdate = true,
        };

    internal async Task RestoreMissingDatabase(
        Settings settings,
        CancellationToken token,
        Action<string, int, int> progress
    )
    {
        // A previous checkout can rebuild a missing database even without Git or a network.
        var checkout = Path.IsPathFullyQualified(Paths) ? Paths : VersionRoot;
        if (
            Paths == ""
            || checkout == ""
            || File.Exists(HashListDatabase.BundledPath)
            || !Directory.Exists(Path.Combine(checkout, "Paths"))
        )
            return;
        await Task.Run(
            () =>
                HashListDatabase.ImportRepository(
                    checkout,
                    HashListDatabase.BundledPath,
                    token,
                    (done, total) => progress(UiText.Workspace_PathPacks, done, total)
                ),
            token
        );
        if (settings.Paths is { } paths)
            paths.Revision++;
    }

    internal async Task<PathMergeResult> SyncPaths(
        Settings settings,
        CancellationToken token,
        Action<string, int, int>? progress = null
    )
    {
        var configuredSource = Paths;
        var source = configuredSource == "" ? ProjectPaths : configuredSource;
        var checkout = await GitData.Sync(
            source,
            Cache,
            token,
            "main",
            (done, total) => progress?.Invoke(UiText.Workspace_GitPaths, done, total)
        );
        if (Paths != configuredSource)
            throw new OperationCanceledException();
        var result = await ImportPaths(settings, checkout, token, progress);
        if (Paths != configuredSource)
            return result;
        Paths = source;
        var paths = settings.Paths ??= new();
        paths.GitRoot = checkout;
        VersionRoot = checkout;
        settings.LoadPublicRemarks();
        paths.Revision++;
        return result;
    }

    static Task<PathMergeResult> ImportPaths(
        Settings settings,
        string checkout,
        CancellationToken token,
        Action<string, int, int>? progress
    )
    {
        return Task.Run(
            () =>
            {
                PathFeed.FromCheckout(checkout);
                var versions = GitVersion.List(checkout);
                var merged = HashListDatabase.ImportRepository(
                    checkout,
                    HashListDatabase.BundledPath,
                    token,
                    (done, total) => progress?.Invoke(UiText.Workspace_PathPacks, done, total)
                );
                for (int index = 0; index < versions.Length; index++)
                {
                    token.ThrowIfCancellationRequested();
                    progress?.Invoke(UiText.Common_Versions, index, versions.Length);
                    VersionStore.Import(settings.VersionDirectory, versions[index], token);
                }
                if (versions.Length > 0)
                    progress?.Invoke(UiText.Common_Versions, versions.Length, versions.Length);
                return merged;
            },
            token
        );
    }

    public async Task<string> Sync(
        Settings p,
        CancellationToken ct,
        Action<string, int, int>? progress = null,
        bool includePaths = true
    )
    {
        var notes = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var updates = new List<Task>();
        async Task Update(string name, Func<Task> action)
        {
            try
            {
                await action();
                notes.Enqueue(string.Format(UiText.Workspace_OK, name));
            }
            catch (Exception ex) when (!ct.IsCancellationRequested && ex is not OutOfMemoryException)
            {
                var message = string.Format(UiText.Workspace_Failed, name, ex.Message);
                notes.Enqueue(message);
                Settings.Log(message);
            }
        }
        var definitionSource = Definitions;
        if (definitionSource != "")
            updates.Add(
                Update(
                    UiText.Common_Definitions,
                    async () =>
                    {
                        var root = Path.Combine(
                            await GitData.Sync(
                                definitionSource,
                                Cache,
                                ct,
                                "v2",
                                (done, total) =>
                                    progress?.Invoke(UiText.Workspace_GitDefinitions, done, total)
                            ),
                            "Definitions"
                        );
                        await Task.Run(
                            () =>
                            {
                                DefinitionFeed.ReadTree(root);
                                ReleaseValidation.Validate(root);
                            },
                            ct
                        );
                        if (Definitions == definitionSource)
                            DefinitionRoot = root;
                    }
                )
            );
        if (includePaths && Paths != "")
            updates.Add(Update(UiText.Workspace_PublicData, () => SyncPaths(p, ct, progress)));
        await Task.WhenAll(updates);
        ct.ThrowIfCancellationRequested();
        p.Save();
        return notes.Count == 0 ? UiText.Workspace_NoGitSourcesConfigured : string.Join(" · ", notes);
    }
}
