using Godbert.Versions;
using Godbert.Workspace;

namespace Godbert.Diagnostics;

sealed partial class Checks
{
    async Task CheckGitInventory()
    {
        var args = Environment.GetCommandLineArgs();
        var work = Directory.CreateTempSubdirectory("GitInventory-");
        try
        {
            var git = new GitSources { Paths = args[^3] };
            var config = new Settings
            {
                Git = git,
                Root = root,
                VersionDirectory = work.FullName,
            };
            Log(await git.Sync(config, token));
            Require(config.Paths?.GitRoot != "" && git.VersionRoot != "", "Git sources");
            using var game = new Session(root, "", Language.English);
            var saved = await Task.Run(() =>
                VersionStore.Capture(game, config, args[^1], work.FullName, Log, token)
            );
            Log("Local: " + saved.Info.Count);
            var entry = await Task.Run(() =>
                VersionStore.Export(saved, git.VersionRoot, args[^2], args[^1], token)
            );
            var read = GitVersion.List(git.VersionRoot).Single(x => x.Folder == entry.Folder);
            Require(entry == read, "Version metadata");
            var file = await Task.Run(() => VersionStore.Import(work.FullName, read, token));
            Require(file == VersionStore.Import(work.FullName, read, token), "Duplicate import");
            var imported = VersionStore.Read(work.FullName).Single(x => x.File == file);
            Require(
                VersionStore.ReadLayout(imported, "Item")?.Fingerprint
                    == VersionStore.Layout(game, "Item").Fingerprint,
                "Item layout"
            );
            foreach (var kind in VersionStore.Scopes(saved).Select(x => x.Kind).Distinct())
            {
                Require(
                    VersionStore.Counts(saved, imported, kind, token).Count == 0
                        && VersionStore.Counts(imported, saved, kind, token).Count == 0,
                    "Git round trip: " + kind
                );
                Log(kind + " OK");
            }
            Log("DONE");
        }
        finally
        {
            work.Delete(true);
        }
    }
}
