using Godbert.Versions;
using Godbert.Workspace;

namespace Godbert.Diagnostics;

sealed partial class Checks
{
    async Task CheckCaptureVersion()
    {
        var args = Environment.GetCommandLineArgs();
        var folder = args[^3];
        var label = args[^2];
        settings.Root = Settings.ClientRoot(root);
        if (settings.Paths is { } catalog)
            await Task.Run(() => catalog.Feed().Update(token));
        using var game = new Session(root, args[^1] == "-" ? "" : args[^1], Language.ChineseSimplified);
        var version = await Task.Run(() => VersionStore.Capture(game, settings, label, folder, Log, token));
        foreach (var g in VersionStore.Scopes(version).GroupBy(x => x.Kind))
            Log($"{g.Key}: {g.Sum(x => x.Count)} · {g.Count(x => x.Warning != "")} notices");
        foreach (var scope in VersionStore.Scopes(version).Where(s => s.Warning != "").Take(20))
            Log(scope + " " + scope.Warning);
        Log(version.File);
        Log("DONE");
    }
}
