using System.Text.Json;
using Godbert.Data;
using Godbert.Definitions;
using Godbert.Reviews;
using Godbert.Versions;

namespace Godbert.Workspace;

sealed class Settings
{
    public DefinitionOptions Editor { get; set; } = DefinitionOptions.ImportPrevious();
    public DefinitionCatalog Catalog { get; set; } = new();
    public PathSettings? Paths { get; set; }
    public string Root { get; set; } = "";
    public bool IdleScan { get; set; } = true;
    public GitSources Git { get; set; } = new();
    public AccessKeys Access { get; set; } = new();
    public string VersionDirectory { get; set; } = VersionStore.Home;

    [System.Text.Json.Serialization.JsonPropertyName("Database")]
    public string DatabaseOverride { get; set; } = "";

    [System.Text.Json.Serialization.JsonIgnore]
    public string Database
    {
        get => string.IsNullOrWhiteSpace(DatabaseOverride) ? HashListDatabase.BundledPath : DatabaseOverride;
        set =>
            DatabaseOverride = string.Equals(
                value,
                HashListDatabase.BundledPath,
                StringComparison.OrdinalIgnoreCase
            )
                ? ""
                : value;
    }
    public string Definitions { get; set; } = "";
    public Dictionary<string, string> ClientDefinitions { get; set; } = new();
    public string? DefaultDefinitions { get; set; }

    public string DefinitionsFor(string root) =>
        ClientDefinitions.GetValueOrDefault(root.ToUpperInvariant()) ?? DefaultDefinitions ?? Definitions;

    public void RememberDefinitions()
    {
        if (Root.Length != 0)
            ClientDefinitions[Root.ToUpperInvariant()] = Definitions;
    }

    public List<string> Clients { get; set; } = [];
    public bool ManagedClients { get; set; }

    public Settings ConnectionCopy() => (Settings)MemberwiseClone();

    public static string ClientRoot(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new ArgumentException(UiText.Shell_ChooseAGameDirectory);
        var dir = new DirectoryInfo(path.Trim().Trim('"'));
        if (
            dir.Name.Equals("ffxiv", StringComparison.OrdinalIgnoreCase)
            && dir.Parent?.Name.Equals("sqpack", StringComparison.OrdinalIgnoreCase) == true
        )
            dir = dir.Parent;
        if (
            dir.Name.Equals("sqpack", StringComparison.OrdinalIgnoreCase)
            && dir.Parent != null
            && Directory.Exists(Path.Combine(dir.FullName, "ffxiv"))
        )
            dir = dir.Parent;
        if (
            dir.Name.Equals("game", StringComparison.OrdinalIgnoreCase)
            && dir.Parent != null
            && Directory.Exists(Path.Combine(dir.FullName, "sqpack", "ffxiv"))
        )
            dir = dir.Parent;
        return Path.TrimEndingDirectorySeparator(dir.FullName);
    }

    internal void NormalizeClients()
    {
        // Only migrate the exact development defaults. Preserve the active client and any user additions.
        if (
            !ManagedClients
            && Clients
                .Take(4)
                .SequenceEqual(
                    new[]
                    {
                        "D:/Games/FFXIV/DawnTrail",
                        "D:/Games/SquareEnix",
                        "D:/Projects/FFXIV/0aCli/kr",
                        "D:/Projects/FFXIV/0aCli/tc",
                    },
                    StringComparer.OrdinalIgnoreCase
                )
        )
            Clients.RemoveRange(0, 4);
        ManagedClients = true;
        DefaultDefinitions ??= Definitions;
        static string Normalize(string path)
        {
            try
            {
                return ClientRoot(path);
            }
            catch (Exception)
            {
                return path;
            }
        }
        if (!string.IsNullOrWhiteSpace(Root))
            Root = Normalize(Root);
        Clients = Clients
            .Append(Root)
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Select(Normalize)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public Language Language { get; set; }
    public Dictionary<string, TableLayout> TableLayouts { get; set; } = new();
    public List<string> Bookmarks { get; set; } = [];
    public Dictionary<string, CharacterPreset> Characters { get; set; } = new();
    public string SelectedCharacter { get; set; } = "";
    public string SelectedRider { get; set; } = "";
    public Dictionary<int, string> Passengers { get; set; } = [];
    public HashSet<string> StarredIconSets { get; set; } = [];
    public Dictionary<string, string> Notes { get; set; } = [];
    public bool FolderView { get; set; } = true;
    public bool GroupFilesByType { get; set; }
    public Godbert.Explorer.FileOrder ExplorerSort { get; set; }
    public string Theme { get; set; } = "System";
    public bool PathGitConfigured { get; set; }
    public bool ShowReviewCenter { get; set; }
    public bool ShowDefinitions { get; set; } = true;
    public bool CompactSidebar { get; set; }
    public int StudioBackground { get; set; }
    public bool NearbyModelsOnly { get; set; }
    public double StudioSidebarWidth { get; set; } = 273;
    public int StudioGrid { get; set; }
    public double IconSetsWidth { get; set; } = 230;
    public double IconPreviewWidth { get; set; } = 300;
    public double IconWindowWidth { get; set; } = 640;
    public double IconWindowHeight { get; set; } = 540;
    public bool DataIconHighRes { get; set; }
    public bool HighRes { get; set; }
    public bool Hq { get; set; }
    public static readonly string Folder =
        Environment.GetCommandLineArgs().Contains("--check")
            ? Path.Combine(Path.GetTempPath(), "Godbert.Checks", Environment.ProcessId.ToString())
        : File.Exists(Path.Combine(InstallationPaths.Root, "test-profile.enabled"))
            ? Path.Combine(InstallationPaths.Root, "TestProfile")
        : Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Godbert.V2"
        );
    static string Config => Path.Combine(Folder, "settings.json");

    public static Settings Load() =>
        Load(useProjectDefaults: !Environment.GetCommandLineArgs().Contains("--check"));

    internal static Settings Load(bool useProjectDefaults)
    {
        var settings = ReadSettings();
        if (
            !File.Exists(Config)
            && File.Exists(Path.Combine(InstallationPaths.Root, "project-git.enabled"))
            && useProjectDefaults
        )
        {
            settings.Git = GitSources.Project();
        }
        // Upgrade previous portable defaults once, preserving custom data sources and offline setups.
        if (useProjectDefaults && !settings.PathGitConfigured)
        {
            if (
                settings.Git.AutoUpdate
                && settings.Git.Definitions == GitSources.Project().Definitions
                && settings.Git.Paths == ""
                && (
                    settings.Paths == null
                    || settings.Paths.Location == ""
                    || settings.Paths.Location.EndsWith("catalog", StringComparison.OrdinalIgnoreCase)
                )
            )
                settings.Git.Paths = GitSources.ProjectPaths;
            settings.PathGitConfigured = true;
        }
        settings.NormalizeClients();
        settings.LoadPublicRemarks();
        var dir = Path.Combine(InstallationPaths.Root, "catalog");
        // Public release keys ship independently of any network response.
        var defKey = Path.Combine(dir, "definitions-public.pem");
        if (settings.Catalog.PublicKey == "" && File.Exists(defKey))
        {
            settings.Catalog.PublicKey = File.ReadAllText(defKey);
            settings.Catalog.AutoUpdate = settings.Catalog.UseRelease = true;
        }
        var pathKey = Path.Combine(dir, "paths-public.pem");
        if (settings.Paths == null && File.Exists(pathKey))
        {
            settings.Paths = new PathSettings
            {
                Repository = PathSettings.ProjectRepository,
                Location = PathSettings.ProjectReleases,
                KeyFile = pathKey,
                AutoUpdate = true,
                Cache = Path.Combine(
                    Folder,
                    "paths",
                    SaintCoinach.Distribution.SignedFeed.Digest(File.ReadAllBytes(pathKey))
                ),
            };
        }
        var key = Path.Combine(dir, "public.pem");
        if (
            settings.Git.Paths == ""
            && (
                settings.Paths == null
                || settings.Paths.Location == ""
                || settings.Paths.Location.EndsWith("catalog") && !File.Exists(settings.Paths.KeyFile)
            )
            && File.Exists(key)
            && File.Exists(Path.Combine(dir, "manifest.json"))
        )
            settings.Paths = new PathSettings
            {
                Repository = PathSettings.ProjectRepository,
                Location = dir,
                KeyFile = key,
                AutoUpdate = false,
                Cache = Path.Combine(
                    Folder,
                    "paths",
                    SaintCoinach.Distribution.SignedFeed.Digest(File.ReadAllBytes(key))
                ),
            };
        return settings;
    }

    Dictionary<string, string> publicNotes = [];

    internal string Remark(string id) =>
        Notes.GetValueOrDefault(id) ?? publicNotes.GetValueOrDefault(id) ?? "";

    internal void LoadPublicRemarks()
    {
        var defaults = new Settings();
        if (Git.VersionRoot != "")
            defaults.ImportRemarks(Path.Combine(Git.VersionRoot, "metadata", "IconRemarks.json"));
        defaults.ImportRemarks(Path.Combine(InstallationPaths.Root, "IconRemarks.json"));
        publicNotes = defaults.Notes;
    }

    public int ImportRemarks(string file)
    {
        if (!File.Exists(file))
            return 0;
        int added = 0;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(file));
            foreach (var entry in doc.RootElement.EnumerateObject())
            {
                if (!int.TryParse(entry.Name, out int id) || id < 0 || id % 1000 != 0)
                    continue;
                string Field(string key) =>
                    entry.Value.ValueKind == JsonValueKind.Object
                    && entry.Value.TryGetProperty(key, out var value)
                    && value.ValueKind == JsonValueKind.String
                        ? value.GetString()?.Trim() ?? ""
                        : "";
                var remark = string.Join(
                    " — ",
                    new[] { Field("label"), Field("note") }.Where(t => t != "").Distinct()
                );
                if (remark != "" && Notes.TryAdd((id / 1000).ToString(), remark))
                    added++;
            }
        }
        catch (Exception ex)
            when (ex
                    is IOException
                        or UnauthorizedAccessException
                        or JsonException
                        or InvalidOperationException
            )
        {
            Log(ex.Message);
        }
        return added;
    }

    static Settings ReadSettings()
    {
        try
        {
            if (File.Exists(Config))
                return JsonSerializer.Deserialize<Settings>(File.ReadAllText(Config)) ?? new();
            var local = Path.Combine(InstallationPaths.Root, "Godbert.local.json");
            if (File.Exists(local) && !Environment.GetCommandLineArgs().Contains("--check"))
            {
                using var legacy = JsonDocument.Parse(File.ReadAllBytes(local));
                if (legacy.RootElement.TryGetProperty("Paths", out var paths))
                    return new Settings { Paths = paths.Deserialize<PathSettings>() };
            }
        }
        catch (Exception e)
        {
            Log(e.Message);
        }
        return new();
    }

    public void Save() => TrySave();

    public bool TrySave()
    {
        try
        {
            RememberDefinitions();
            Directory.CreateDirectory(Folder);
            File.WriteAllText(
                Config + ".tmp",
                JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true })
            );
            File.Move(Config + ".tmp", Config, true);
            return true;
        }
        catch (Exception e)
        {
            Log(e.Message);
            return false;
        }
    }

    public static void Log(string message)
    {
        try
        {
            Directory.CreateDirectory(Folder);
            File.AppendAllText(Path.Combine(Folder, "godbert.log"), $"{DateTime.Now:u}  {message}\n");
        }
        catch { }
    }
}
