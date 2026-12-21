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

    internal async Task<PathMergeResult> SyncPaths(Settings settings, CancellationToken token)
    {
        var source = Paths == "" ? ProjectPaths : Paths;
        var checkout = await GitData.Sync(source, Cache, token, "main");
        var paths = settings.Paths ??= new();
        var result = await Task.Run(
            () =>
            {
                PathFeed.FromCheckout(checkout);
                var versions = GitVersion.List(checkout);
                var merged = HashListDatabase.ImportRepository(checkout, HashListDatabase.BundledPath, token);
                foreach (var version in versions)
                {
                    token.ThrowIfCancellationRequested();
                    VersionStore.Import(settings.VersionDirectory, version, token);
                }
                return merged;
            },
            token
        );
        Paths = source;
        paths.GitRoot = checkout;
        VersionRoot = checkout;
        settings.LoadPublicRemarks();
        paths.Revision++;
        return result;
    }

    public async Task<string> Sync(Settings p, CancellationToken ct)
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
        if (Definitions != "")
            updates.Add(
                Update(
                    UiText.Common_Definitions,
                    async () =>
                    {
                        var root = Path.Combine(
                            await GitData.Sync(Definitions, Cache, ct, "v2"),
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
                        DefinitionRoot = root;
                    }
                )
            );
        if (Paths != "")
            updates.Add(Update(UiText.Workspace_PublicData, () => SyncPaths(p, ct)));
        await Task.WhenAll(updates);
        ct.ThrowIfCancellationRequested();
        p.Save();
        return notes.Count == 0 ? UiText.Workspace_NoGitSourcesConfigured : string.Join(" · ", notes);
    }
}
