using Godbert.Data;
using Godbert.Definitions;
using Godbert.Workspace;

namespace Godbert.Diagnostics;

sealed partial class Checks
{
    async Task CheckBundle()
    {
        settings.Root = root;
        Require(settings.Definitions == "" && !settings.Catalog.UseRelease, "External definitions active");
        using var local = new Session(root, "", Language.ChineseSimplified);
        var config = await SchemaHost.SettingsFor(local, settings);
        var dir = config.DefinitionsPath!;
        var count = Directory.GetFiles(dir, "*.json").Length;
        Require(
            count > 0
                && File.Exists(Path.Combine(dir, "Item.json"))
                && File.Exists(Path.Combine(dir, "config", "Actions.json")),
            "Embedded definitions missing"
        );
        Log(
            $"Offline sheets {count}, rules {Directory.GetFiles(Path.Combine(dir, "config"), "*.json").Length}"
        );
        Log(new Sheet(local, "Item", token).Status);
        if (settings.Paths is { } paths)
        {
            Require(
                paths.Location == Path.Combine(InstallationPaths.Root, "catalog"),
                "Expected offline path feed"
            );
            await paths.Feed().Update(token);
            Log("Local path feed OK");
        }
        Log("DONE");
    }
}
