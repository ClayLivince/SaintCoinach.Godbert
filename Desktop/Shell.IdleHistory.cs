using Godbert.Icons;
using Godbert.Versions;
using Godbert.Workspace;

namespace Godbert.Desktop;

sealed partial class Shell
{
    long activity = Environment.TickCount64;
    bool scanned,
        working,
        firstCheck = true;
    long retry;
    CancellationTokenSource? idleJob;
    internal string IdleStatus { get; private set; } = UiText.Versions_WaitingForClient;

    internal void ResetIdle()
    {
        idleJob?.Cancel();
        scanned = false;
        retry = 0;
        firstCheck = true;
        activity = Environment.TickCount64;
    }

    internal void StartIdleService()
    {
        void Active() => activity = Environment.TickCount64;
        const Avalonia.Interactivity.RoutingStrategies tunnel = Avalonia
            .Interactivity
            .RoutingStrategies
            .Tunnel;
        AddHandler(PointerMovedEvent, (_, _) => Active(), tunnel, true);
        AddHandler(PointerPressedEvent, (_, _) => Active(), tunnel, true);
        AddHandler(PointerWheelChangedEvent, (_, _) => Active(), tunnel, true);
        AddHandler(KeyDownEvent, (_, _) => Active(), tunnel, true);
        Closed += (_, _) => idleJob?.Cancel();
        _ = Loop();
        async Task Loop()
        {
            try
            {
                while (!closed.IsCancellationRequested)
                {
                    await Task.Delay(5000, closed.Token);
                    if (
                        Data == null
                        || !StartupSync.IsCompleted
                        || opening
                        || working
                        || current is VersionPage { Scanning: true }
                        || (!firstCheck && Environment.TickCount64 - activity < 45000)
                        || Environment.TickCount64 < retry
                    )
                        continue;
                    if (!Preferences.IdleScan || scanned)
                        continue;
                    firstCheck = false;
                    await BackgroundHistory();
                }
            }
            catch (OperationCanceledException) when (closed.IsCancellationRequested) { }
        }
    }

    internal async Task BackgroundHistory()
    {
        if (working)
            return;
        working = true;
        using var job = CancellationTokenSource.CreateLinkedTokenSource(closed.Token);
        idleJob = job;
        var ct = job.Token;
        void Report(string text)
        {
            IdleStatus = text;
            if (current is SettingsPage p)
                p.Updates.Report(text);
        }
        try
        {
            var settings = Preferences.ConnectionCopy();
            settings.Notes = new(Preferences.Notes);
            settings.ClientDefinitions = new(Preferences.ClientDefinitions);
            settings.Clients = Preferences
                .Clients.Prepend(Preferences.Root)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            var resolved = Data.Game.DefinitionSource;
            bool capture = settings.IdleScan && !scanned;
            scanned = true;
            int added = 0,
                failed = 0;
            if (capture)
            {
                foreach (var root in settings.Clients)
                {
                    ct.ThrowIfCancellationRequested();
                    if (!Directory.Exists(root))
                    {
                        failed++;
                        continue;
                    }
                    Report(string.Format(UiText.Versions_Checking, Path.GetFileName(root)));
                    try
                    {
                        var copy = settings.ConnectionCopy();
                        copy.Root = root;
                        copy.Definitions =
                            root == settings.Root && Directory.Exists(resolved)
                                ? resolved
                                : settings.DefinitionsFor(root);
                        if (copy.Definitions == "" && Directory.Exists(settings.Git.DefinitionRoot))
                            copy.Definitions = await Task.Run(() => copy.Catalog.Resolve(copy, ct), ct);
                        using var progress = TrackProgress(ct, background: true);
                        var created = await Task.Run(() => CaptureMissing(copy, ct, progress.Report), ct);
                        if (created)
                            added++;
                    }
                    catch (Exception e) when (e is not OperationCanceledException)
                    {
                        failed++;
                        Settings.Log($"Idle scan {root}: {e.Message}");
                    }
                    if (Environment.TickCount64 - activity < 45000 && root != settings.Clients.Last())
                    {
                        scanned = false;
                        break;
                    }
                }
            }
            if (failed > 0)
            {
                scanned = false;
                retry = Environment.TickCount64 + 900000;
            }
            var note = string.Format(UiText.Versions_LocalNewFailed, added, failed);
            Report(note);
            if (added > 0 && current is SettingsPage settingsPage)
                settingsPage.Updates.RefreshScans();
            if (added > 0 && current is VersionPage page)
                page.NewHistory();
            if (added > 0 && current is IconsPage icons)
                icons.RefreshHistory();
            if (added > 0 && current is Sounds.SoundsPage soundsPage)
                soundsPage.RefreshHistory();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            Report(UiText.Common_Cancelled);
        }
        catch (Exception ex)
        {
            Report(string.Format(UiText.Versions_RetryPending, ex.Message));
            Settings.Log("History: " + ex.Message);
        }
        finally
        {
            working = false;
            idleJob = null;
        }
    }

    internal static bool CaptureMissing(
        Settings settings,
        CancellationToken ct,
        Action<int, int>? reportProgress = null
    )
    {
        Directory.CreateDirectory(settings.VersionDirectory);
        using var guard = File.Open(
            Path.Combine(settings.VersionDirectory, ".autoscan.lock"),
            FileMode.OpenOrCreate,
            FileAccess.Write,
            FileShare.None
        );
        using var session = new Session(settings.Root, settings.Definitions, settings.Language);
        var stamp = VersionStore.Stamp(session);
        var existing = VersionStore
            .Read(settings.VersionDirectory, session)
            .FirstOrDefault(v => v.Info.Stamp == stamp);
        if (
            existing != null
            && (
                session.TablesOnly
                || !session.Archives.Any(Sounds.SoundCatalog.IsSoundPack)
                || VersionStore.Scopes(existing).Any(section => section.Kind == VersionKind.Sounds)
            )
        )
            return false;
        var build = ClientInventory.Build(session.Packs);
        VersionStore.Capture(
            session,
            settings,
            build == "" ? Path.GetFileName(settings.Root) : build,
            settings.VersionDirectory,
            _ => { },
            ct,
            reportProgress
        );
        return true;
    }
}
