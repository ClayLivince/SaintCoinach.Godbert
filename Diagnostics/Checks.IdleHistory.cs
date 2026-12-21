using Godbert.Desktop;
using Godbert.Versions;
using Godbert.Workspace;

namespace Godbert.Diagnostics;

sealed partial class Checks
{
    async Task CheckIdleHistory()
    {
        settings.VersionDirectory = Path.Combine(Settings.Folder, "idle");
        settings.Clients = [root];
        var idleWindow = new Shell(null, settings, true)
        {
            ShowInTaskbar = false,
            ShowActivated = false,
            Position = new PixelPoint(-30000, -30000),
        };
        idleWindow.Show();
        try
        {
            await idleWindow.Connect(
                PageId.GitData,
                root,
                Language.ChineseSimplified,
                Environment.GetCommandLineArgs().Last()
            );
            Require(idleWindow.Data != null, "Connect");
            idleWindow.StartIdleService();
            Log("Checking first background scan");
            for (int i = 0; i < 120 && !idleWindow.IdleStatus.Contains("1 new"); i++)
                await Task.Delay(1000);
            Log(idleWindow.IdleStatus);
            Require(VersionStore.Read(settings.VersionDirectory).Length == 1, "Idle scan");
            Log("DONE");
        }
        finally
        {
            idleWindow.Close();
        }
    }
}
