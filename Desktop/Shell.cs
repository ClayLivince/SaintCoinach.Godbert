using Avalonia.Input.Platform;
using Godbert.Controls;
using Godbert.Data;
using Godbert.Definitions;
using Godbert.Explorer;
using Godbert.Icons;
using Godbert.Maps;
using Godbert.Reviews;
using Godbert.Sounds;
using Godbert.Studio;
using Godbert.Versions;
using Godbert.Workspace;

namespace Godbert.Desktop;

sealed partial class Shell : Window
{
    internal bool IsNavigatingHistory { get; private set; }
    internal string? PreviousClient { get; private set; }
    internal Settings Preferences { get; }
    internal Session Data { get; private set; } = null!;
    internal readonly ContentControl PageTools = new() { IsVisible = false, Margin = new(12, 0, 0, 0) };
    internal readonly ContentControl Host = new();
    readonly TextBlock status = CreateLabel(UiText.Common_Ready, 13, Muted),
        title = CreateLabel(UiText.Shell_Workspace, 23);
    internal VersionSelection? Selection { get; private set; }
    internal VersionKey? FocusItem { get; private set; }
    readonly Button clearVersion,
        back,
        forward,
        versions,
        cancel;
    int running;
    readonly StackPanel nav = VerticalStack();
    readonly ComboBox clients = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    readonly ComboBox languages = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    readonly Dictionary<PageId, Button> menu = new();
    readonly CancellationTokenSource closed = new();
    PageBase? current;
    internal IconsPage? ActiveIcons => current as IconsPage;
    internal TablesPage? ActiveTables => current as TablesPage;
    bool opening,
        refreshingClients;
    PageId selected = PageId.None;

    public Shell(string? path = null, Settings? settings = null, bool test = false)
    {
        Preferences = settings ?? Settings.Load();
        InitializeTheme();
        Preferences.NormalizeClients();
        Title = UiText.Shell_GodbertSaintCoinachV2;
        Width = 1450;
        Height = 900;
        MinWidth = 1100;
        MinHeight = 680;
        Background = CanvasBg;
        clearVersion = CreateButton(UiText.Shell_ClearVersionFilter, () => Navigate(selected));
        clearVersion.IsVisible = false;
        back = Glyph.Button("\uF060", UiText.Shell_BackAltLeft, () => NavigateHistory(-1));
        forward = Glyph.Button("\uF061", UiText.Shell_ForwardAltRight, () => NavigateHistory(1));
        versions = Glyph.Button("\uF1DA", UiText.Shell_VersionHistory, () => RunTask(HistoryForSelection));
        cancel = CreateButton(UiText.Shell_CancelTask, () => current?.Cancel());
        cancel.IsVisible = false;
        var body = GridWithRows(
            "Auto,*,Auto",
            GridWithColumns(
                "Auto,*,Auto",
                HorizontalStack(title, back, forward, PageTools),
                Comparison,
                HorizontalStack(clearVersion, versions)
            ),
            Host,
            CreateStatusBar()
        );
        body.Margin = new(8, 12, 14, 8);
        Content = LayoutShell(body);
        clients.SelectionChanged += (_, _) =>
        {
            if (
                !opening
                && !refreshingClients
                && clients.SelectedItem is Named<string> entry
                && (Data == null || entry.Value != Preferences.Root)
            )
            {
                RunTask(() => Connect(selected, entry.Value));
            }
        };
        LoadClients();
        languages.SelectionChanged += (_, _) =>
        {
            if (!opening && languages.SelectedItem is Language lang && Data != null && lang != Data.Language)
            {
                RunTask(() => Connect(selected, language: lang));
            }
        };
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
                current?.Cancel();
            if (e.KeyModifiers == KeyModifiers.Alt && e.Key is Key.Left or Key.Right)
            {
                NavigateHistory(e.Key == Key.Left ? -1 : 1);
                e.Handled = true;
            }
        };
        Closing += async (_, e) =>
        {
            if (current is not SchemaPage page || closingConfirmed)
                return;
            var leaving = page.CanLeave();
            if (leaving.IsCompletedSuccessfully && leaving.Result)
            {
                RememberEditor(page);
                return;
            }
            e.Cancel = true;
            if (!await leaving || current != page)
                return;
            RememberEditor(page);
            closingConfirmed = true;
            Close();
        };
        Closed += (_, _) =>
        {
            closed.Cancel();
            ClearPages();
            current?.Dispose();
            Data?.Dispose();
        };
        if (!test)
            StartIdleService();
        if (!test)
            Opened += async (_, _) =>
            {
                try
                {
                    await StartSession(path, EnsureGit, ChooseFolder);
                    await StartupSync;
                    if (!closed.IsCancellationRequested)
                        await ImportSavedPaths(closed.Token);
                }
                catch (OperationCanceledException) when (closed.IsCancellationRequested) { }
                catch (Exception error)
                {
                    if (closed.IsCancellationRequested)
                        return;
                    Navigate(PageId.Workspace);
                    ShowError(error);
                }
            };
    }

    // The review tab may be hidden. Process previous sessions without blocking the active viewer.
    async Task ImportSavedPaths(CancellationToken token)
    {
        var config = Preferences.Paths ??= new PathSettings();
        foreach (var client in Preferences.Clients.ToArray())
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var changed = await Task.Run(
                    () =>
                    {
                        var folder = ObservedPaths.SnapshotFolder(client);
                        if (
                            !Directory.Exists(folder)
                            || !Directory.EnumerateFiles(folder, "*.txt").Any()
                            || !Directory.Exists(client)
                        )
                            return false;
                        var result = ObservedPaths.ReviewSaved(
                            client,
                            config.ReviewRoot,
                            config.ScanFeed(),
                            Settings.Log,
                            token
                        );
                        int added = HashListDatabase.MergeApproved(
                            config.ReviewRoot,
                            HashListDatabase.BundledPath,
                            token
                        );
                        return added > 0 || result.Approved > 0;
                    },
                    token
                );
                if (changed)
                    config.Revision++;
            }
            catch (Exception error) when (error is not (OperationCanceledException or OutOfMemoryException))
            {
                Settings.Log($"Could not import observed paths for {client}: {error.Message}");
            }
        }
    }

    internal Task StartupSync { get; private set; } = Task.CompletedTask;

    async Task UpdateStartupData(
        Func<Task<bool>> ensureGit,
        bool hasClient,
        TaskCompletionSource backgroundRequested,
        bool promptForPaths
    )
    {
        var git = Preferences.Git;
        try
        {
            using var progress = TrackProgress(closed.Token, background: true);
            try
            {
                await git.RestoreMissingDatabase(Preferences, closed.Token, progress.ReportStage);
            }
            catch (Exception error) when (error is not (OperationCanceledException or OutOfMemoryException))
            {
                Settings.Log("Paths cache: " + error.Message);
            }
            if (!git.AutoUpdate || closed.IsCancellationRequested)
                return;
            progress.Update(0, 0, UiText.Common_UpdatingGitData);
            if ((git.NeedsGit && !await ensureGit()) || closed.IsCancellationRequested)
                return;
            if (promptForPaths && git.NeedsPathCheckout)
            {
                await SetUpFirstPaths(progress, backgroundRequested);
                return;
            }
            using var startup = CancellationTokenSource.CreateLinkedTokenSource(closed.Token);
            bool cached =
                (git.Definitions == "" || Directory.Exists(git.DefinitionRoot))
                && (
                    git.Paths == ""
                    || (Directory.Exists(git.VersionRoot) && File.Exists(HashListDatabase.BundledPath))
                );
            startup.CancelAfter(cached ? TimeSpan.FromSeconds(45) : TimeSpan.FromMinutes(5));
            var summary = await git.Sync(Preferences, startup.Token, progress.ReportStage);
            Settings.Log(summary);
            if (!hasClient)
                SetStatus(summary);
        }
        catch (OperationCanceledException) when (closed.IsCancellationRequested) { }
        catch (Exception error)
        {
            Settings.Log("Git: " + error.Message);
            if (!hasClient && !backgroundRequested.Task.IsCompleted)
                SetStatus(error.Message);
        }
    }

    internal async Task StartSession(
        string? path,
        Func<Task<bool>> ensureGit,
        Func<string, Task<string?>> chooseFolder,
        bool promptForPaths = true
    )
    {
        var initialRoot = path ?? Preferences.Root;
        bool hasClient = !string.IsNullOrWhiteSpace(initialRoot);
        if (hasClient)
        {
            // Load the current client against the local snapshot. New definitions apply on
            // the next connection, without replacing a page the user has started editing.
            await Connect(PageId.Data, initialRoot);
            if (closed.IsCancellationRequested)
                return;
        }
        else
        {
            Navigate(PageId.Workspace);
            clients.IsEnabled = nav.IsEnabled = Host.IsEnabled = false;
        }
        // Keep the full task for shutdown and idle scans. Only the initial picker can proceed early.
        var backgroundRequested = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        StartupSync = UpdateStartupData(ensureGit, hasClient, backgroundRequested, promptForPaths);
        try
        {
            if (!hasClient)
                await Task.WhenAny(StartupSync, backgroundRequested.Task);
            if (closed.IsCancellationRequested)
                return;
            if (
                Preferences.Git.Paths == ""
                && Preferences.Paths is { } initial
                && initial.Location == Path.Combine(InstallationPaths.Root, "catalog")
                && !File.Exists(Path.Combine(initial.Cache, "current.json"))
            )
            {
                SetStatus(UiText.Shell_PreparingBundledPathCatalog);
                try
                {
                    await Task.Run(() => initial.Feed().Update(closed.Token), closed.Token);
                }
                catch (Exception e)
                {
                    Settings.Log(e.Message);
                }
                if (closed.IsCancellationRequested)
                    return;
            }
            if (closed.IsCancellationRequested)
                return;
            if (!hasClient && Preferences.Clients.Count == 0)
            {
                initialRoot = await chooseFolder(UiText.Shell_ChooseGameDirectory);
                if (closed.IsCancellationRequested)
                    return;
                if (!string.IsNullOrWhiteSpace(initialRoot))
                    await Connect(PageId.Data, initialRoot);
            }
            if (Preferences.Git.Paths == "" && Preferences.Paths is { AutoUpdate: true } paths)
                RunTask(async () =>
                {
                    try
                    {
                        await Task.Run(() => paths.ReleaseUpdates().Update(closed.Token), closed.Token);
                        paths.Revision++;
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        Settings.Log(string.Format(UiText.Shell_PathUpdateFailedUsingLocalCache, ex.Message));
                    }
                });
        }
        finally
        {
            if (!hasClient)
                clients.IsEnabled = nav.IsEnabled = Host.IsEnabled = true;
        }
    }

    bool closingConfirmed;

    void RememberEditor(SchemaPage page)
    {
        if (page.ChangedSource is not { } path)
            return;
        Preferences.Definitions = path;
        Preferences.Save();
    }

    void LoadClients()
    {
        refreshingClients = true;
        try
        {
            var paths = Preferences.Clients.Select(p => new Named<string>(Path.GetFileName(p), p)).ToArray();
            var choices = paths
                .Select(p =>
                    paths.Count(x => string.Equals(x.Name, p.Name, StringComparison.OrdinalIgnoreCase)) > 1
                        ? new Named<string>(p.Value, p.Value)
                        : p
                )
                .ToArray();
            clients.ItemsSource = choices;
            clients.SelectedItem =
                Data == null
                    ? null
                    : choices.FirstOrDefault(p =>
                        string.Equals(p.Value, Preferences.Root, StringComparison.OrdinalIgnoreCase)
                    );
            clients.PlaceholderText = UiText.Shell_AddInWorkspace;
            ToolTip.SetTip(clients, Preferences.Root);
        }
        finally
        {
            refreshingClients = false;
        }
    }

    internal void RemoveClient(string path)
    {
        if (opening)
            return;
        Preferences.ClientDefinitions.Remove(path.ToUpperInvariant());
        Preferences.Clients.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
        if (string.Equals(Preferences.Root, path, StringComparison.OrdinalIgnoreCase))
        {
            ClearPages();
            current?.Dispose();
            current = null;
            Data?.Dispose();
            Data = null!;
            clientVersion.Text = "";
            ToolTip.SetTip(clientVersion, null);
            Preferences.Root = "";
            Preferences.Definitions = Preferences.DefaultDefinitions ?? "";
            ResetHistory();
            languages.ItemsSource = null;
        }
        LoadClients();
        Preferences.Save();
        Navigate(PageId.Workspace);
        SetStatus(UiText.Shell_RemovedFromWorkspaceNoFilesWereDeleted);
    }

    internal async Task Connect(
        PageId tab,
        string? path = null,
        Language? language = null,
        string? definitions = null,
        string? database = null,
        bool confirmed = false,
        string? target = null,
        int? key = null
    )
    {
        if (opening)
            return;
        if (!confirmed && current is SchemaPage page)
        {
            if (!await page.CanLeave() || current != page)
            {
                LoadClients();
                opening = true;
                languages.SelectedItem = Data.Language;
                opening = false;
                return;
            }
            RememberEditor(page);
        }
        var location = (current as TablesPage)?.Location;
        opening = true;
        clients.IsEnabled = nav.IsEnabled = languages.IsEnabled = false;
        Host.IsEnabled = false;
        SetStatus(UiText.Shell_ReadingClientAndDefinitions);
        try
        {
            var pending = Preferences.ConnectionCopy();
            pending.Root = Settings.ClientRoot(path ?? Preferences.Root);
            pending.Language = language ?? Preferences.Language;
            pending.Definitions =
                definitions
                ?? (
                    string.Equals(pending.Root, Preferences.Root, StringComparison.OrdinalIgnoreCase)
                        ? Preferences.Definitions
                        : Preferences.DefinitionsFor(pending.Root)
                );
            pending.Database = database ?? Preferences.Database;
            if (!Directory.Exists(pending.Root))
                throw new DirectoryNotFoundException(pending.Root);
            var next = await Task.Run(async () =>
                new Session(
                    pending.Root,
                    await pending.Catalog.Resolve(pending, closed.Token),
                    pending.Language,
                    pending.Clients
                )
            );
            if (closed.IsCancellationRequested)
            {
                next.Dispose();
                return;
            }
            ResetIdle();
            ClearPages();
            current?.Dispose();
            current = null;
            Data?.Dispose();
            Data = next;
            Data.StartDiscovery(pending.Root);
            if (Preferences.Root != pending.Root && Directory.Exists(Preferences.Root))
                PreviousClient = Preferences.Root;
            Preferences.Root = pending.Root;
            var build = ClientInventory.Build(Data.Packs);
            var clientName = Path.GetFileName(Path.TrimEndingDirectorySeparator(pending.Root));
            clientVersion.Text = build.Length == 0 ? clientName : $"{clientName}  ·  {build}";
            ToolTip.SetTip(clientVersion, pending.Root + Environment.NewLine + build);
            Preferences.Definitions = pending.Definitions;
            Preferences.Database = pending.Database;
            Preferences.Language = Data.Language;
            if (!Preferences.Clients.Contains(Preferences.Root, StringComparer.OrdinalIgnoreCase))
                Preferences.Clients.Add(Preferences.Root);
            LoadClients();
            Preferences.Save();
            languages.ItemsSource = Data.SupportedLanguages;
            languages.SelectedItem = Data.Language;
            foreach (var i in new[] { PageId.Icons, PageId.Maps, PageId.Sounds, PageId.Studio })
            {
                menu[i].IsEnabled = !Data.TablesOnly;
                ToolTip.SetTip(menu[i], Data.TablesOnly ? UiText.Shell_ThisClientContainsOnlyEXDFiles : null);
            }
            ResetHistory();
            SetStatus(UiText.Shell_Connected);
            Navigate(tab, target ?? (tab == PageId.Data ? location?.Item1 : null), key ?? location?.Item2);
        }
        catch (Exception e)
        {
            LoadClients();
            if (Data != null)
                languages.SelectedItem = Data.Language;
            if (Data == null)
            {
                clients.SelectedIndex = -1;
                if (current == null)
                    Navigate(PageId.Workspace);
            }
            ShowError(e);
        }
        finally
        {
            opening = false;
            clients.IsEnabled = nav.IsEnabled = Host.IsEnabled = true;
            languages.IsEnabled = Data?.SupportedLanguages.Count > 0;
        }
    }

    async Task HistoryForSelection()
    {
        var page = current;
        var item = page == null ? null : await page.VersionItem();
        if (current == page)
            Navigate(PageId.Versions, focus: item);
    }

    public void OpenVersion(VersionKey item, VersionSelection? filter)
    {
        switch (item.Kind)
        {
            case VersionKind.Sheets:
                Navigate(PageId.Data, item.Id, focus: item, selection: filter);
                break;
            case VersionKind.Rows:
                Navigate(PageId.Data, item.Scope, focus: item, selection: filter);
                break;
            case VersionKind.IconSets:
            case VersionKind.Icons:
                Navigate(PageId.Icons, focus: item, selection: filter);
                break;
            case VersionKind.Sounds:
                Navigate(PageId.Sounds, focus: item, selection: filter);
                break;
            case VersionKind.Maps:
                Navigate(PageId.Maps, key: int.Parse(item.Id), focus: item, selection: filter);
                break;
            case VersionKind.Studio:
                Navigate(PageId.Studio, focus: item, selection: filter);
                break;
            case VersionKind.Files:
                Navigate(PageId.Explorer, focus: item, selection: filter);
                break;
        }
    }

    static bool IsCachedPage(PageId id) =>
        id is PageId.Data or PageId.Icons or PageId.Maps or PageId.Sounds or PageId.Studio or PageId.Explorer;

    public void Navigate(
        PageId id,
        string? target = null,
        int? key = null,
        Asset? asset = null,
        VersionKey? focus = null,
        VersionSelection? selection = null,
        int step = 0,
        bool sidebar = false
    )
    {
        if (current is SchemaPage page)
        {
            RunTask(async () =>
            {
                if (!await page.CanLeave() || current != page)
                    return;
                if (page.ChangedSource is { } folder)
                {
                    await Connect(id, definitions: folder, confirmed: true, target: target, key: key);
                    return;
                }
                page.Dispose();
                current = null;
                Navigate(id, target, key, asset, focus, selection, step, sidebar);
            });
            return;
        }
        if (id == PageId.LegacyReview)
            id = PageId.Review;
        if (Data == null && id != PageId.GitData)
            id = PageId.Workspace;
        else if (
            Data?.TablesOnly == true
            && id is PageId.Icons or PageId.Maps or PageId.Sounds or PageId.Studio
        )
        {
            SetStatus(UiText.Shell_ThisClientHasOnlyEXDFilesChoose);
            if (current != null)
                return;
            id = PageId.Data;
            target = null;
            key = null;
        }
        if (sidebar && selected == id && current != null)
            return;
        var destination =
            sidebar && savedPages.TryGetValue(id, out var last)
                ? last.Route
                : new Route(id, target, key, asset, focus, selection);
        if (route != null)
        {
            var origin = Capture();
            if (current != null && IsCachedPage(origin.Id) && id != origin.Id)
            {
                if (current is ExplorerPage explorer)
                    explorer.StopAudio();
                if (current is SoundsPage sounds)
                    sounds.StopAudio();
                savedPages[origin.Id] = new(
                    origin,
                    current,
                    Comparison.Content,
                    PageTools.Content,
                    status.Text
                );
                current = null;
            }
            if (step != 0)
            {
                var source = step < 0 ? history : future;
                if (!source.TryPop(out destination))
                    return;
                (step < 0 ? future : history).Push(origin);
            }
            else if ((origin with { View = null }) != destination)
            {
                history.Push(origin);
                future.Clear();
            }
        }
        savedPages.Remove(id, out var cached);
        if (cached != null && !ReferenceEquals(destination, cached.Route))
        {
            cached.Page.Dispose();
            cached = null;
        }
        IsNavigatingHistory = step != 0;
        route = destination;
        Comparison.Content = null;
        current?.Dispose();
        current = null;
        Host.Content = null;
        Selection = selection;
        FocusItem = focus;
        clearVersion.IsVisible = selection != null;
        ToolTip.SetTip(clearVersion, selection?.Description);
        versions.IsVisible = IsCachedPage(id) || id == PageId.Definitions;
        PageTools.Content = null;
        PageTools.IsVisible = id is PageId.Studio or PageId.Definitions;
        SetStatus("");
        selected = id;
        foreach (var i in menu.Keys)
        {
            menu[i].Background =
                i == (id == PageId.GitData ? PageId.Workspace : id) ? NavActive : Brushes.Transparent;
            menu[i].Foreground = i == (id == PageId.GitData ? PageId.Workspace : id) ? Gold : Ink;
        }
        title.Text =
            id == PageId.Diagnostics
                ? UiText.Shell_DefinitionDiagnostics
                : navigationItems[id == PageId.GitData ? PageId.Workspace : id].Caption;
        try
        {
            if (cached != null)
            {
                current = cached.Page;
                if (current is IconsPage icons)
                    icons.RefreshHistory();
                if (current is SoundsPage soundsPage)
                    soundsPage.RefreshHistory();
                Comparison.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                Comparison.Content = cached.Comparison;
                PageTools.Content = cached.Tools;
                Selection = destination.Filter;
                FocusItem = destination.Focus;
                clearVersion.IsVisible = Selection != null;
                ToolTip.SetTip(clearVersion, Selection?.Description);
                SetStatus(cached.Status ?? "");
            }
            else
                current = id switch
                {
                    PageId.Data => new TablesPage(this, target ?? "Item", key, destination.View),
                    PageId.Icons => new IconsPage(this, target),
                    PageId.Sounds => new SoundsPage(this),
                    PageId.Maps => new MapsPage(this, key),
                    PageId.Studio => new StudioPage(this, target, asset),
                    PageId.Explorer => new ExplorerPage(this, target),
                    PageId.Definitions => new SchemaPage(this, target),
                    PageId.Diagnostics => new DefinitionsPage(this),
                    PageId.GitData => new SettingsPage(this, true),
                    PageId.Versions => new VersionPage(this, focus),

                    PageId.Review => new ReviewCenter(this),
                    _ => new SettingsPage(this),
                };
            Host.Content = current.View;
            UpdateArrows();
        }
        catch (Exception e)
        {
            ShowError(e);
        }
        finally
        {
            IsNavigatingHistory = false;
        }
    }

    public void OpenSheet(string name, int? id = null)
    {
        Navigate(PageId.Data, name, id);
    }

    public void SetStatus(string message)
    {
        status.Text = Truncate(message.ReplaceLineEndings("  "), 350);
        ToolTip.SetTip(status, message);
    }

    public void ShowError(Exception e)
    {
        Settings.Log(e.ToString());
        SetStatus(ErrorMessage(e));
    }

    public async void RunTask(Func<Task> task)
    {
        var owner = current;
        bool finished = false;
        running++;
        async Task ShowCancel()
        {
            await Task.Delay(900);
            if (!finished && owner == current && running > 0 && !closed.IsCancellationRequested)
                cancel.IsVisible = true;
        }
        _ = ShowCancel();
        try
        {
            await task();
        }
        catch (OperationCanceledException) { }
        catch (Exception e)
        {
            ShowError(e);
        }
        finally
        {
            finished = true;
            if (--running == 0)
                cancel.IsVisible = false;
        }
    }

    public async Task<string?> ChooseFolder(string title) =>
        (await StorageProvider.OpenFolderPickerAsync(new() { Title = title }))
            .FirstOrDefault()
            ?.TryGetLocalPath();

    public async Task<string?> ChooseSavePath(string name) =>
        (
            await StorageProvider.SaveFilePickerAsync(
                new() { SuggestedFileName = SafeFileName(name), ShowOverwritePrompt = true }
            )
        )?.TryGetLocalPath();

    public async Task<string?> ChooseFile(string title) =>
        (await StorageProvider.OpenFilePickerAsync(new() { Title = title }))
            .FirstOrDefault()
            ?.TryGetLocalPath();

    public async void Copy(string? value)
    {
        try
        {
            if (Clipboard != null && value != null)
                await Clipboard.SetTextAsync(value);
        }
        catch (Exception e)
        {
            ShowError(e);
        }
    }

    public void OpenEditor(string? sheet = null) => Navigate(PageId.Definitions, sheet);
}
