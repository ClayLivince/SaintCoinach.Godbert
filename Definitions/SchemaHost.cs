using System.IO.Compression;
using Godbert.Workspace;

namespace Godbert.Definitions;

sealed class DefinitionOptions
{
    public string? OldDataPath { get; set; }
    public string? ReferencePath { get; set; }
    public string? ExdPath { get; set; }

    [System.Text.Json.Serialization.JsonIgnore]
    public string? DefinitionsPath { get; set; }

    [System.Text.Json.Serialization.JsonIgnore]
    public string? ClientPath { get; set; }

    [System.Text.Json.Serialization.JsonIgnore]
    public string? Language { get; set; }

    public static DefinitionOptions ImportPrevious()
    {
        string file = Path.Combine(Settings.Folder, "editor.json");
        if (!File.Exists(file))
            return new();
        try
        {
            return System.Text.Json.JsonSerializer.Deserialize<DefinitionOptions>(
                    File.ReadAllText(file),
                    new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true }
                ) ?? new();
        }
        catch (Exception error)
            when (error is IOException or System.Text.Json.JsonException or UnauthorizedAccessException)
        {
            Settings.Log(error.Message);
            return new();
        }
    }
}

static class SchemaHost
{
    public static DateTime LastEdit(string? path) =>
        !Directory.Exists(path)
            ? DateTime.MinValue
            : Directory
                .EnumerateFiles(path, "*.json")
                .Select(File.GetLastWriteTimeUtc)
                .DefaultIfEmpty()
                .Max();

    public static async Task<DefinitionOptions> SettingsFor(Session session, Settings pref)
    {
        var config = new DefinitionOptions
        {
            ReferencePath = pref.Editor.ReferencePath,
            ExdPath = pref.Editor.ExdPath,
            OldDataPath = pref.Editor.OldDataPath,
        };
        config.ClientPath = pref.Root;
        config.Language = session.Language.ToString();
        if (string.IsNullOrWhiteSpace(pref.Definitions) && Directory.Exists(pref.Git.DefinitionRoot))
        {
            var active = session.Game.DefinitionSource;
            if (active == pref.Git.DefinitionRoot)
                config.DefinitionsPath = active;
            else
                config.DefinitionsPath = await Task.Run(() =>
                {
                    var revision = Path.GetFileName(Path.GetDirectoryName(active))!;
                    var review = new SaintCoinach.Distribution.DefinitionReview(
                        Path.Combine(DefinitionCatalog.Home, "matched-edits", revision),
                        dir => ReleaseValidation.Validate(dir)
                    );
                    review.Initialize(active);
                    return review.Checkout(pref.Catalog.Branch);
                });
        }
        else if (pref.Catalog.UseRelease && string.IsNullOrWhiteSpace(pref.Definitions))
        {
            config.DefinitionsPath = await Task.Run(() =>
            {
                var hub = pref.Catalog.CreateReview(pref.Root);
                hub.Initialize(pref.Catalog.Baseline(pref.Root));
                return hub.Checkout(pref.Catalog.Branch);
            });
        }
        else if (Directory.Exists(pref.Definitions))
        {
            config.DefinitionsPath = pref.Definitions;
        }
        else
        {
            var folder = Path.Combine(Settings.Folder, "Definitions");
            if (!Directory.Exists(folder))
                await Task.Run(() =>
                {
                    using var zip =
                        typeof(ARealmReversed).Assembly.GetManifestResourceStream("SaintCoinach.Sheets.zip")
                        ?? throw new InvalidDataException(UiText.Definitions_MissingDefinitionBundle);
                    string temp = folder + "." + Guid.NewGuid().ToString("N");
                    try
                    {
                        ZipFile.ExtractToDirectory(zip, temp);
                        Directory.CreateDirectory(Path.Combine(temp, "config"));
                        foreach (
                            var rule in Directory.EnumerateFiles(
                                Path.Combine(AppContext.BaseDirectory, "config"),
                                "*.json"
                            )
                        )
                            File.Copy(rule, Path.Combine(temp, "config", Path.GetFileName(rule)), true);
                        if (!File.Exists(Path.Combine(temp, "Item.json")))
                            throw new InvalidDataException(UiText.Definitions_InvalidDefinitionBundle);
                        try
                        {
                            Directory.Move(temp, folder);
                        }
                        catch (IOException) when (Directory.Exists(folder)) { }
                    }
                    finally
                    {
                        if (Directory.Exists(temp))
                            Directory.Delete(temp, true);
                    }
                });
            config.DefinitionsPath = folder;
        }
        if (string.Equals(config.OldDataPath, pref.Root, StringComparison.OrdinalIgnoreCase))
            config.OldDataPath = null;
        return config;
    }
}
