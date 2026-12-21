namespace Godbert.Diagnostics;

sealed partial class Checks
{
    async Task CheckDesktop()
    {
        await DesktopChecks.Run(root, settings, scratch, Log);
    }
}
