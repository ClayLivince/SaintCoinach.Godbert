using Avalonia.VisualTree;
using Godbert.Desktop;
using Godbert.Explorer;
using Godbert.Reviews;
using Godbert.Workspace;
using Microsoft.Data.Sqlite;
using SaintCoinach.Paths;

namespace Godbert.Diagnostics;

sealed partial class Checks
{
    async Task CheckSidebarSettings()
    {
        var preferences = new Settings { Database = Path.Combine(Settings.Folder, "custom.db") };
        var window = new Shell(null, preferences, true)
        {
            ShowInTaskbar = false,
            ShowActivated = false,
            Position = new PixelPoint(-30000, -30000),
        };
        window.Show();
        try
        {
            window.Navigate(PageId.Workspace);
            await Task.Delay(150);
            var controls = window.GetVisualDescendants().OfType<Control>().ToArray();
            Button Menu(string name) =>
                controls
                    .OfType<Button>()
                    .Single(button => Avalonia.Automation.AutomationProperties.GetName(button) == name);
            CheckBox Toggle(string name) =>
                controls.OfType<CheckBox>().Single(box => Equals(box.Content, name));
            var sidebarSelectors = controls
                .OfType<ComboBox>()
                .Where(box =>
                    box.GetVisualParent() is StackPanel stack
                    && stack.Children.OfType<TextBlock>().Any(label => label.Text == UiText.Shell_GAMECLIENT)
                )
                .ToArray();
            Require(
                sidebarSelectors.Length == 2
                    && sidebarSelectors[0].Bounds.Width > 0
                    && sidebarSelectors[0].Bounds.Width == sidebarSelectors[1].Bounds.Width,
                "Sidebar selector widths"
            );
            var review = Menu(UiText.Shell_ReviewCenter);
            var definitions = Menu(UiText.Common_Definitions);
            Require(!review.IsVisible && definitions.IsVisible, "Default visibility");
            Toggle(UiText.Workspace_ShowReviewCenter).IsChecked = true;
            Toggle(UiText.Workspace_ShowDefinitions).IsChecked = false;
            var saved = Settings.Load();
            Require(
                review.IsVisible
                    && !definitions.IsVisible
                    && saved.ShowReviewCenter
                    && !saved.ShowDefinitions,
                "Sidebar change or persistence"
            );
            Log("Default, live and saved sidebar visibility OK");
            Toggle(UiText.Workspace_ShowReviewCenter).IsChecked = false;
            var tabs = controls.OfType<TabControl>().Single();
            Require(
                tabs.ItemCount == 4
                    && !tabs
                        .Items.OfType<TabItem>()
                        .Any(item =>
                            Equals(item.Header, UiText.Shell_GitHubPRs)
                            || Equals(item.Header, UiText.Shell_Sources)
                        ),
                "Maintenance tabs in Workspace"
            );
            void Capture(string name)
            {
                using var image = new RenderTargetBitmap(
                    new PixelSize((int)window.Bounds.Width, (int)window.Bounds.Height)
                );
                image.Render((Control)window.Content!);
                image.Save(Path.Combine(scratch, name + ".png"), new PngBitmapEncoderOptions());
            }
            Capture("general");
            tabs.SelectedIndex = 1;
            await Task.Delay(240);
            var expanders = tabs.GetVisualDescendants().OfType<Expander>().ToArray();
            Require(
                expanders.Length == 3 && expanders.All(item => !item.IsExpanded),
                "Advanced updates must start collapsed"
            );
            Capture("updates");
            tabs.SelectedItem = tabs
                .Items.OfType<TabItem>()
                .Single(item => Equals(item.Header, UiText.Review_Paths));
            await Task.Delay(150);
            var actions = tabs.GetVisualDescendants().OfType<Button>().ToArray();
            foreach (
                var action in new[]
                {
                    UiText.Paths_ScanClient,
                    UiText.Paths_ScanOtherLanguages,
                    UiText.Paths_FetchResLogger2,
                    UiText.Paths_CloneProject,
                    UiText.Paths_ExportDatabase,
                }
            )
                Require(
                    actions.Any(button => Equals(button.Content, action)),
                    "Missing Workspace action " + action
                );
            Require(
                !review.IsVisible
                    && !actions.Any(button => Equals(button.Content, UiText.Common_ApproveLocally)),
                "Review tools exposed in Workspace"
            );
            Capture("paths");
            var reset = actions.Single(button => Equals(button.Content, UiText.Paths_UseBundled));
            Require(
                reset.IsVisible
                    && tabs.GetVisualDescendants()
                        .OfType<TextBlock>()
                        .Any(label => label.Text == preferences.Database),
                "Missing custom database"
            );
            reset.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Require(
                !reset.IsVisible
                    && Settings.Load().Database == HashListDatabase.BundledPath
                    && preferences.Paths?.Revision == 1,
                "Restore bundled database"
            );
            Log("Workspace Paths actions and database reset available with Review Center hidden");
            Log("DONE");
        }
        finally
        {
            window.Close();
        }
    }

    async Task CheckLocalPaths()
    {
        var work = Directory.CreateTempSubdirectory("GodbertPaths-").FullName;
        var source = SC.PackCollection.ResolveDataDirectory(root);
        var folder = Path.Combine(source, "ffxiv");
        var database = Path.Combine(work, "hashlist.db");
        Require(File.Exists(HashListDatabase.BundledPath), "No bundled database");
        File.Copy(HashListDatabase.BundledPath, database);
        var window = new Shell(null, new Settings(), true)
        {
            ShowInTaskbar = false,
            ShowActivated = false,
            Position = new PixelPoint(-30000, -30000),
        };
        window.Show();
        try
        {
            foreach (var mode in new[] { "both", "index", "index2" })
            {
                var client = Path.Combine(work, mode);
                Directory.CreateDirectory(client);
                foreach (var extension in new[] { "dat0", "index", "index2" })
                {
                    if (extension != "dat0" && mode != "both" && extension != mode)
                        continue;
                    var name = "0a0000.win32." + extension;
                    File.Copy(Path.Combine(folder, name), Path.Combine(client, name));
                }
                await window.Connect(PageId.Data, client, Language.ChineseSimplified, target: "Item");
                var data = window.Data;
                Require(
                    data != null
                        && data.TablesOnly
                        && data.Packs.DataDirectory.FullName == client
                        && ClientInventory.Build(data.Packs) == "",
                    "Loose tables " + mode
                );
                var items = data!.Tables.Item;
                Require(items[1].Name.ToString().Length > 0, "Item row");
                Log($"{mode}: {data.Excel.InstalledSheets.Count()} sheets, Item 1 {items[1].Name}");
                var config = new PathSettings
                {
                    ReviewRoot = Path.Combine(work, mode + "-reviews"),
                    Cache = Path.Combine(work, "empty"),
                };
                var feed = config.ScanFeed();
                const string path = "exd/item.exh";
                var pending = new Proposal(1, [Candidate.Create("0a0000", path, "index2")]);
                Review.Stage(
                    config.ReviewRoot,
                    System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(pending, Proposal.Json)
                );
                var result = PathImport.Import(
                    client,
                    config.ReviewRoot,
                    feed,
                    [path, path, "exd/not-a-sheet.exh", "exd/action.exh"],
                    Log,
                    token
                );
                Require(result == new ScanResult(2, 0), "Approval of queued and fresh paths: " + result);
                Require(
                    PathImport.Import(client, config.ReviewRoot, feed, [path], Log, token)
                        == new ScanResult(0, 0),
                    "Repeated path approval"
                );
                if (mode != "both")
                    continue;
                using (var connection = new SqliteConnection("Data Source=" + database + ";Pooling=False"))
                {
                    connection.Open();
                    using var command = connection.CreateCommand();
                    command.CommandText = "DELETE FROM fullpaths WHERE indexid=655360 AND fullhash=$hash";
                    command.Parameters.AddWithValue("$hash", unchecked((int)Candidate.Hash(path)));
                    command.ExecuteNonQuery();
                }
                int added = HashListDatabase.MergeApproved(config.ReviewRoot, database, token);
                Require(
                    added > 0 && HashListDatabase.MergeApproved(config.ReviewRoot, database, token) == 0,
                    "Hashlist replay"
                );
                var pack = data.Archives.Single();
                Require(
                    Asset.List(data, pack, database, token).Any(asset => asset.Path == path),
                    "Missing merged database entry"
                );
                var resolved = Asset.List(data, pack, database, token, feed);
                Require(
                    resolved.Any(asset => asset.Path == "exd/achievement.exh"),
                    "Partial feed hid DB names"
                );
                var snapshots = Directory.CreateDirectory(ObservedPaths.SnapshotFolder(client));
                var snapshot = Path.Combine(snapshots.FullName, Guid.NewGuid().ToString("N") + ".txt");
                File.WriteAllLines(snapshot, [path, "exd/achievement.exh"]);
                var reviewed = ObservedPaths.ReviewSaved(client, config.ReviewRoot, feed, Log, token);
                Require(reviewed == new ScanResult(1, 0) && !File.Exists(snapshot), "Observed path cleanup");
                window.Preferences.Paths = config;
                var sample = new Proposal(1, [Candidate.Create("0a0000", "exd/quest.exh", "index")]);
                Review.Stage(
                    config.ReviewRoot,
                    System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(sample, Proposal.Json)
                );
                using var page = new PathsPage(window);
                var controls = page.View.GetVisualDescendants().OfType<Control>().ToArray();
                var history = controls
                    .OfType<CheckBox>()
                    .Single(box => Equals(box.Content, UiText.Paths_ShowApproved));
                var batches = controls.OfType<ListBox>().Single();
                Require(batches.ItemCount == 1, "Approved batches in the pending queue");
                history.IsChecked = true;
                int approvedCount = Directory
                    .GetFiles(Path.Combine(config.ReviewRoot, "approved"), "*.json")
                    .Length;
                Require(
                    approvedCount > 0 && batches.ItemCount == approvedCount + 1,
                    "Missing approval history"
                );
                history.IsChecked = false;
                Require(batches.ItemCount == 1, "Pending filter was not restored");
                Log("Approval, snapshot cleanup, pending filter and hashlist fallback OK");
            }
            CheckPathMerge(work);
            Log("DONE");
        }
        finally
        {
            window.Close();
            Directory.Delete(work, true);
        }
    }

    void CheckPathMerge(string work)
    {
        var checkout = Path.Combine(work, "catalog");
        Directory.CreateDirectory(Path.Combine(checkout, ".git"));
        var folder = Directory.CreateDirectory(Path.Combine(checkout, "Paths")).FullName;
        var database = Path.Combine(work, "sample.db");
        var pack = Path.Combine(folder, "0a0000.txt");
        File.WriteAllText(pack, "exd/action.exh\nexd/../invalid.exh\n");
        try
        {
            HashListDatabase.ImportRepository(checkout, database, token);
            throw new InvalidOperationException("Published invalid first import");
        }
        catch (InvalidDataException) { }
        Require(
            !File.Exists(database) && !Directory.EnumerateFiles(work, "sample.db.*").Any(),
            "Partial database left behind"
        );
        File.WriteAllText(pack, "exd/action.exh\nexd/item.exh\n");
        using var cancellation = new CancellationTokenSource();
        try
        {
            HashListDatabase.ImportRepository(
                checkout,
                database,
                cancellation.Token,
                (_, _) => cancellation.Cancel()
            );
            throw new InvalidOperationException("Published cancelled first import");
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        Require(!File.Exists(database), "Cancelled database left behind");
        var progress = new List<(int, int)>();
        Require(
            HashListDatabase.ImportRepository(
                checkout,
                database,
                token,
                (done, total) => progress.Add((done, total))
            ) == new PathMergeResult(2, 1, 0)
                && progress.SequenceEqual([(0, 1), (1, 1)]),
            "Git import and pack progress"
        );
        using var connection = new SqliteConnection(
            "Data Source=" + database + ";Mode=ReadOnly;Pooling=False"
        );
        connection.Open();
        using var query = connection.CreateCommand();
        query.CommandText = "SELECT value FROM dbinfo WHERE key = 'version'";
        Require(Convert.ToInt32(query.ExecuteScalar()) == 9, "Unexpected hashlist format");
        Require(HashListDatabase.ImportRepository(checkout, database, token).Added == 0, "Git import replay");
        File.WriteAllText(pack, "exd/achievement.exh\n");
        Require(
            HashListDatabase.ExportRepository(database, checkout, token) == new PathMergeResult(2, 1, 0),
            "Git export"
        );
        var stamp = File.GetLastWriteTimeUtc(pack);
        Require(
            File.ReadAllText(pack) == "exd/achievement.exh\nexd/action.exh\nexd/item.exh\n"
                && HashListDatabase.ExportRepository(database, checkout, token).ChangedPacks == 0
                && File.GetLastWriteTimeUtc(pack) == stamp,
            "Sorted union and untouched replay"
        );
        File.AppendAllText(pack, "exd/../invalid.exh\n");
        try
        {
            HashListDatabase.ImportRepository(checkout, database, token);
            throw new InvalidOperationException("Accepted invalid path list");
        }
        catch (InvalidDataException) { }
        query.CommandText = "SELECT COUNT(*) FROM fullpaths";
        Require(Convert.ToInt32(query.ExecuteScalar()) == 2, "Invalid pack was not rolled back");
        Log("Database / Git round trip, replay and invalid input rollback OK");
    }

    async Task CheckFirstRun()
    {
        var arguments = Environment.GetCommandLineArgs();
        string source = arguments[^1];
        var profile = Settings.Load(useProjectDefaults: true);
        Require(
            profile.Git.Definitions == GitSources.Project().Definitions
                && profile.Git.Paths == GitSources.ProjectPaths
                && profile.Git.AutoUpdate,
            "Expected packaged defaults"
        );
        Require(profile.Root == "" && profile.Clients.Count == 0, "Expected an empty profile");
        Log(File.Exists(profile.Database) ? "Bundled hashlist" : "Starting without hashlist");
        // Inject a disposable local source for the startup test without changing configured remotes.
        var publicData = arguments[^2] == "--first-run" ? "" : arguments[^2];
        profile.Git.Paths = publicData;
        profile.Git.Definitions = source;
        profile.IdleScan = false;

        async Task RunStartup(
            Settings config,
            bool allowGit,
            bool expectPicker,
            string? selection,
            bool expectClone
        )
        {
            var window = new Shell(null, config, true)
            {
                ShowInTaskbar = false,
                ShowActivated = false,
                Position = new PixelPoint(-30000, -30000),
            };
            window.Show();
            try
            {
                bool checkedGit = false,
                    picked = false;
                var gitReady = new TaskCompletionSource<bool>(
                    TaskCreationOptions.RunContinuationsAsynchronously
                );
                Task<bool> EnsureGit()
                {
                    checkedGit = true;
                    return expectPicker ? Task.FromResult(allowGit) : gitReady.Task;
                }
                Task<string?> ChooseFolder(string title)
                {
                    Require(
                        checkedGit && !picked && title == UiText.Shell_ChooseGameDirectory,
                        "Unexpected picker order"
                    );
                    picked = true;
                    Require(
                        File.Exists(Path.Combine(config.Git.DefinitionRoot, "Item.json")) == expectClone,
                        "Definition availability at folder prompt"
                    );
                    return Task.FromResult(selection);
                }
                await window
                    .StartSession(null, EnsureGit, ChooseFolder, promptForPaths: false)
                    .WaitAsync(TimeSpan.FromMinutes(6));
                if (!expectPicker)
                {
                    // Keep Git pending until the local sheet is visibly populated and usable.
                    try
                    {
                        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                        while (window.ActiveTables?.CaptureView() is not { ColumnCount: > 0, RowCount: > 0 })
                            await Task.Delay(50, deadline.Token);
                        Require(
                            checkedGit && !window.StartupSync.IsCompleted && window.Host.IsEnabled,
                            "Local sheet blocked by Git"
                        );
                        Require(
                            window
                                .GetVisualDescendants()
                                .OfType<ProgressBar>()
                                .Any(bar => bar.IsVisible && bar.IsIndeterminate),
                            "Missing Git status progress"
                        );
                    }
                    finally
                    {
                        gitReady.TrySetResult(allowGit);
                    }
                }
                await window.StartupSync;
                Require(checkedGit && picked == expectPicker, "Startup prompts");
                if (expectPicker && selection == null)
                    Require(window.Data == null && config.Root == "", "Cancelled picker changed client");
                else
                {
                    Require(
                        window.Data != null && window.Data.Tables.Item[1].Name.ToString().Length > 0,
                        "Startup did not open Item"
                    );
                    // Connecting starts the first sheet load asynchronously. Exercise the rendered grid
                    // before closing the session and disposing the underlying game streams.
                    bool IsSheetVisible() =>
                        window.ActiveTables?.CaptureView() is { ColumnCount: > 0, RowCount: > 0 };
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                    while (!IsSheetVisible() && !timeout.IsCancellationRequested)
                        await Task.Delay(50);
                    Require(IsSheetVisible(), "First sheet did not populate");
                }
            }
            finally
            {
                window.Close();
            }
        }

        await RunStartup(profile, false, true, null, false);
        Log("No Git, offline and cancelled folder picker OK");
        profile.Git.Definitions = source + "-missing";
        await RunStartup(profile, true, true, root, false);
        Log("Unavailable repository, bundled definitions OK");
        var clean = new Settings
        {
            IdleScan = false,
            Git = new GitSources
            {
                Definitions = source,
                AutoUpdate = true,
                Paths = publicData,
            },
        };
        await RunStartup(clean, true, true, null, true);
        var saved = Settings.Load();
        Require(
            saved.Git.DefinitionRoot.StartsWith(
                Path.Combine(Settings.Folder, "portable", "Data", "Git") + Path.DirectorySeparatorChar,
                StringComparison.OrdinalIgnoreCase
            ),
            "Expected portable checkout"
        );
        Log("Definitions selected before prompt, cancellation kept checkout");
        await RunStartup(saved, true, true, root, true);
        saved = Settings.Load();
        Require(
            saved.Root == Settings.ClientRoot(root)
                && saved.Git.Paths == publicData
                && saved.Git.DefinitionRoot == clean.Git.DefinitionRoot,
            "First connection was not saved"
        );
        await RunStartup(saved, true, false, null, true);
        if (publicData != "")
            Require(
                saved.Paths?.Ready == true
                    && saved.Git.VersionRoot != ""
                    && File.Exists(HashListDatabase.BundledPath),
                "Public checkout was not saved"
            );
        Log("Saved client reopened without prompting and Git sources persisted");
        Log("DONE");
    }

    async Task CheckGitStartup()
    {
        var args = Environment.GetCommandLineArgs();
        var config = new Settings
        {
            Root = root,
            IdleScan = false,
            Git = new GitSources
            {
                Definitions = args[^2],
                Paths = args[^1],
                AutoUpdate = true,
            },
        };
        var window = new Shell(null, config, true)
        {
            ShowInTaskbar = false,
            ShowActivated = false,
            Position = new PixelPoint(-30000, -30000),
        };
        window.Show();
        try
        {
            await window.StartSession(null, window.EnsureGit, window.ChooseFolder, promptForPaths: false);
            Require(window.Data != null, "Client unavailable during sync");
            await window.StartupSync.WaitAsync(TimeSpan.FromMinutes(6));
            Require(
                window.Data != null
                    && config.Paths?.Ready == true
                    && Directory.Exists(config.Git.DefinitionRoot),
                "Startup sync"
            );
            Log("Startup definitions " + config.Git.DefinitionRoot);
            Log("Startup paths " + config.Paths!.GitRoot);
            Require(window.Data!.Tables.Item[1].Name.ToString().Length > 0, "Missing item after startup");
            var saved = Settings.Load();
            Require(
                saved.Git.AutoUpdate && saved.Paths?.GitRoot == config.Paths.GitRoot,
                "Saved Git sources"
            );
            Log("Startup sync OK");
            var second = await saved.Git.Sync(saved, token);
            Log(second);
            Require(
                second.Contains(string.Format(UiText.Workspace_OK, UiText.Workspace_PublicData))
                    && second.Contains(string.Format(UiText.Workspace_OK, UiText.Common_Definitions)),
                "Failed to fetch clean checkouts on restart"
            );
            Require(
                File.Exists(Path.Combine(await saved.Catalog.Resolve(saved, token), "Item.json"))
                    && saved.Paths!.Ready,
                "Missing data on second sync"
            );
            Log("DONE");
        }
        finally
        {
            window.Close();
        }
    }
}
