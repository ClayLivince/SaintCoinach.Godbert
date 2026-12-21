using Godbert.Workspace;
using SaintCoinach.Paths;

namespace Godbert.Reviews;

sealed class PathSettings
{
    public string Location { get; set; } = "";
    public string KeyFile { get; set; } = "";
    public string Cache { get; set; } = Path.Combine(Settings.Folder, "paths");
    public string ReviewRoot { get; set; } = Path.Combine(Settings.Folder, "reviews");
    public string Repository { get; set; } = "";
    public bool AutoUpdate { get; set; }
    public string GitRoot { get; set; } = "";

    // Cached views use this session-only revision after local approvals and feed changes.
    internal int Revision { get; set; }

    [System.Text.Json.Serialization.JsonIgnore]
    public bool Ready =>
        GitRoot != ""
            ? Directory.Exists(Path.Combine(GitRoot, "Paths"))
            : File.Exists(Path.Combine(Cache, "current.json"));

    public PathFeed Feed() =>
        (GitRoot == "" ? Signed() : PathFeed.FromCheckout(GitRoot)) with
        {
            LocalApprovals = Path.Combine(ReviewRoot, "approved"),
        };

    public PathFeed ScanFeed() =>
        (
            Ready
                ? Feed()
                : new PathFeed("", "", Cache) { LocalApprovals = Path.Combine(ReviewRoot, "approved") }
        ) with
        {
            AcceptSingleIndex = true,
        };

    internal const string ProjectRepository = "ClayLivince/SaintCoinach.Paths";
    internal const string ProjectReleases =
        "https://github.com/" + ProjectRepository + "/releases/latest/download";

    // The bundled catalog seeds an offline install. Subsequent updates use its pinned key
    // and cache, so existing shards are reused and older manifests cannot replace it.
    public PathFeed ReleaseUpdates(bool fromProject = false)
    {
        var feed = Signed();
        return fromProject || Location == Path.Combine(InstallationPaths.Root, "catalog")
            ? feed with
            {
                Location = ProjectReleases,
            }
            : feed;
    }

    public PathFeed Signed()
    {
        if (!File.Exists(KeyFile))
            throw new FileNotFoundException(UiText.Paths_ChooseTheTrustedPublicKeyFirst);
        var key = File.ReadAllText(KeyFile);
        if (!key.StartsWith("-----BEGIN PUBLIC KEY-----"))
            throw new InvalidDataException(UiText.Common_SelectAPublicPEMKey);
        return new(Location, key, Cache);
    }
}
