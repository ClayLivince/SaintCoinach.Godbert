using Godbert.Controls;
using Godbert.Desktop;
using Godbert.Workspace;
using SaintCoinach.Paths;

namespace Godbert.Reviews;

sealed class PathsPage : PageBase
{
    readonly ListBox list = new();
    readonly CheckBox showApproved = new() { Content = UiText.Paths_ShowApproved };
    readonly TextBox search = CreateTextBox(UiText.Paths_ScanBatchFilter);
    Named<string>[] batches = [];
    Dictionary<string, string> descriptions = [];
    readonly TextBox details = CreateOutputBox(),
        reason = CreateTextBox(UiText.Paths_ReviewNote);
    readonly TextBlock release = CreateLabel("", 13, Accent),
        count = CreateLabel("", 13, Muted);
    PathSettings Config => OwnerWindow.Preferences.Paths!;
    byte[]? chosen;
    string? selectedFile,
        verified;
    bool busy;
    readonly bool workspace;
    Action? refreshCheckout;

    public PathsPage(Shell w, bool workspace = false)
        : base(w)
    {
        OwnerWindow.Preferences.Paths ??= new();
        this.workspace = workspace;
        if (workspace)
        {
            View = CreateWorkspaceView();
            View.AttachedToVisualTree += (_, _) => Refresh();
            return;
        }
        list.SelectionChanged += (_, _) =>
        {
            if (list.SelectedItem is Named<string> n)
                RunOperation(() => Select(n.Value));
        };
        var header = GridWithColumns(
            "*,Auto,Auto,Auto",
            release,
            CreateButton(UiText.Paths_FetchResLogger2, () => RunJob(() => ImportPaths(true))),
            CreateButton(UiText.Paths_Update, () => RunJob(Update), true),
            CreateButton(UiText.Common_Rollback, () => RunJob(Rollback))
        );
        showApproved.IsCheckedChanged += (_, _) => Refresh();
        search.TextChanged += (_, _) => Filter();
        var scanClient = CreateButton(UiText.Paths_ScanClient, () => RunJob(Scan), true);
        ToolTip.SetTip(scanClient, UiText.Paths_ScanClientScope);
        var queue = GridWithRows(
            "Auto,Auto,*,Auto",
            GridWithColumns("*,Auto", count, showApproved),
            search,
            list,
            HorizontalStack(
                CreateButton(UiText.Common_Refresh, Refresh),
                CreateButton(
                    UiText.Paths_LoadJSON,
                    () =>
                        RunOperation(async () =>
                        {
                            if (await OwnerWindow.ChooseFile(UiText.Paths_OpenAPathProposal) is { } file)
                                await Select(file);
                        })
                ),
                scanClient
            )
        );
        var review = GridWithRows(
            "Auto,*,Auto,Auto",
            HorizontalStack(
                CreateButton(UiText.Common_Verify, () => RunJob(Verify)),
                CreateButton(UiText.Paths_ExportToGit, () => RunJob(Export)),
                CreateButton(UiText.Common_ForkCreatePR, () => RunJob(Submit))
            ),
            details,
            reason,
            HorizontalStack(
                CreateButton(UiText.Common_ApproveLocally, () => RunJob(() => Decide(true))),
                CreateButton(UiText.Common_RejectLocally, () => RunJob(() => Decide(false))),
                CreateButton(UiText.Paths_PublishLocal, () => RunJob(Publish))
            )
        );
        View = GridWithRows(
            "Auto,Auto,*",
            header,
            HorizontalStack(
                CreateButton(UiText.Paths_ScanOtherLanguages, () => RunJob(ScanLanguages)),
                CreateButton(UiText.Paths_ReviewObservedPaths, () => RunJob(() => ImportPaths(false))),
                CreateButton(UiText.Paths_ImportTxtGz, () => RunJob(ImportFile))
            ),
            GridWithColumns("2*,3*", CreateCard(queue), CreateCard(review))
        );
        Refresh();
        View.AttachedToVisualTree += (_, _) =>
        {
            if (Lifetime.IsCancellationRequested || busy)
                return;
            if (ClientSession?.Discoveries != null)
                RunJob(() => ImportPaths(false));
            else
                RunJob(() => MergeApprovals(false, Lifetime.Token));
        };
    }

    Control CreateWorkspaceView()
    {
        var scan = CreateButton(UiText.Paths_ScanClient, () => RunJob(Scan), true);
        ToolTip.SetTip(scan, UiText.Paths_ScanClientScope);
        var tools = VerticalStack(
            HorizontalStack(
                scan,
                CreateButton(UiText.Paths_ScanOtherLanguages, () => RunJob(ScanLanguages)),
                CreateButton(UiText.Paths_FetchResLogger2, () => RunJob(() => ImportPaths(true)))
            ),
            HorizontalStack(
                CreateButton(UiText.Paths_ImportObserved, () => RunJob(() => ImportPaths(false))),
                CreateButton(UiText.Paths_ImportTxtGz, () => RunJob(ImportFile))
            )
        );
        tools.IsEnabled = ClientSession != null;
        var update = CreateButton(UiText.Paths_UpdateProject, () => RunJob(UpdateRepository), true);
        var checkout = CreateLabel("", 13, Muted);
        var copy = CreateButton(UiText.Paths_CopyCheckout, () => OwnerWindow.Copy(Config.GitRoot));
        void RefreshCheckout()
        {
            var git = OwnerWindow.Preferences.Git;
            bool connected = Directory.Exists(Config.GitRoot);
            copy.IsVisible = connected;
            checkout.Text =
                connected ? Config.GitRoot
                : git.Paths == "" ? GitSources.ProjectPaths
                : git.Paths;
            ToolTip.SetTip(checkout, checkout.Text);
            update.Content =
                Path.IsPathFullyQualified(git.Paths) ? UiText.Paths_ImportCheckout
                : connected ? UiText.Paths_UpdateProject
                : UiText.Paths_CloneProject;
        }
        refreshCheckout = RefreshCheckout;
        var export = CreateButton(
            UiText.Paths_ExportDatabase,
            () => RunJob(() => ExportDatabase(HashListDatabase.BundledPath))
        );
        ToolTip.SetTip(export, UiText.Paths_ExportHint);
        var exportCustom = CreateButton(
            UiText.Paths_ExportCustom,
            () => RunJob(() => ExportDatabase(OwnerWindow.Preferences.Database))
        );
        exportCustom.IsVisible = !string.IsNullOrWhiteSpace(OwnerWindow.Preferences.DatabaseOverride);
        details.Text = ClientSession == null ? UiText.Shell_NoClientConnected : UiText.Paths_VerificationHint;
        details.Height = 150;
        return new ScrollViewer
        {
            Content = VerticalStack(
                DatabaseSettings(exportCustom),
                CreateCard(
                    VerticalStack(
                        GridWithColumns(
                            "*,Auto,Auto",
                            CreateLabel(UiText.Paths_PublicData, 16, Accent),
                            copy,
                            update
                        ),
                        checkout,
                        CreateLabel(UiText.Paths_RepositoryHint, 13, Muted),
                        HorizontalStack(export, exportCustom)
                    )
                ),
                CreateCard(VerticalStack(CreateLabel(UiText.Paths_LocalTools, 16, Accent), tools)),
                details
            ),
        };
    }

    async Task ExportDatabase(string database)
    {
        if (await OwnerWindow.ChooseFolder(UiText.Paths_SelectYourPathsForkCheckout) is not { } checkout)
            return;
        var token = BeginOperation(UiText.Paths_ExportingDatabase);
        using var operationProgress = OwnerWindow.TrackProgress(token);
        details.Text = database + Environment.NewLine + checkout;
        var result = await Task.Run(
            () => HashListDatabase.ExportRepository(database, checkout, token),
            token
        );
        ReportResult(
            string.Format(
                UiText.Paths_ExportSummary,
                result.Added,
                result.ChangedPacks,
                result.Skipped,
                checkout
            )
        );
    }

    async Task UpdateRepository()
    {
        if (OwnerWindow.SettingUpPaths)
        {
            details.Text = UiText.Paths_SetupBusy;
            return;
        }
        var settings = OwnerWindow.Preferences;
        if (!Path.IsPathFullyQualified(settings.Git.Paths) && !await OwnerWindow.EnsureGit())
            return;
        var token = BeginOperation(UiText.Paths_SyncRepository);
        using var operationProgress = OwnerWindow.TrackProgress(token);
        details.Text = UiText.Paths_SyncRepository;
        var result = await settings.Git.SyncPaths(settings, token, operationProgress.ReportStage);
        if (!settings.TrySave())
            throw new IOException(UiText.Definitions_SettingsFailed);
        Refresh();
        ReportResult(
            string.Format(UiText.Paths_ImportSummary, result.Added, result.ChangedPacks, result.Skipped)
        );
    }

    Control DatabaseSettings(Button exportCustom)
    {
        var preferences = OwnerWindow.Preferences;
        var location = CreateLabel("", 13, Muted);
        var title = CreateLabel("", 16, Accent);
        var merged = CreateLabel(UiText.Paths_ScanDestination, 13, Muted);
        ToolTip.SetTip(merged, HashListDatabase.BundledPath);
        var reset = new Button { Content = UiText.Paths_UseBundled };
        reset.Click += (_, _) => SelectDatabase("");
        var browse = CreateButton(
            UiText.Common_Browse,
            () =>
                RunOperation(async () =>
                {
                    if (await OwnerWindow.ChooseFile(UiText.Paths_SelectDatabase) is { } file)
                        SelectDatabase(file);
                })
        );
        void RefreshDatabase()
        {
            bool custom = !string.IsNullOrWhiteSpace(preferences.DatabaseOverride);
            title.Text = custom ? UiText.Paths_CustomDatabase : UiText.Paths_BundledDatabase;
            reset.IsVisible = merged.IsVisible = exportCustom.IsVisible = custom;
            location.Text = preferences.Database;
            ToolTip.SetTip(location, location.Text);
        }
        void SelectDatabase(string file)
        {
            var previous = preferences.DatabaseOverride;
            preferences.Database = file;
            if (!preferences.TrySave())
            {
                preferences.DatabaseOverride = previous;
                OwnerWindow.SetStatus(UiText.Definitions_SettingsFailed);
                return;
            }
            Config.Revision++;
            RefreshDatabase();
        }
        RefreshDatabase();
        return CreateCard(
            VerticalStack(GridWithColumns("*,Auto,Auto", title, reset, browse), location, merged)
        );
    }

    async Task ScanLanguages()
    {
        var feed = Config.ScanFeed();
        var client = OwnerWindow.Preferences.Root;
        var root = Config.ReviewRoot;
        var ct = BeginOperation(UiText.Paths_CheckingLanguageVariants);
        using var operationProgress = OwnerWindow.TrackProgress(ct);
        IProgress<string> progress = new Progress<string>(s =>
        {
            if (!ct.IsCancellationRequested)
                OwnerWindow.SetStatus(s);
        });
        var lines = new List<string>();
        var result = await Task.Run(
            () =>
                LanguageScan.Run(
                    client,
                    root,
                    feed,
                    s =>
                    {
                        lines.Add(s);
                        progress.Report(s);
                    },
                    ct
                ),
            ct
        );
        if (ct.IsCancellationRequested)
            return;
        await MergeApprovals(result.Approved > 0, ct);
        string summary = string.Format(UiText.Paths_LanguageScanSummary, result.Approved, result.Pending);
        details.Text = summary + "\n" + string.Join("\n", lines);
        OwnerWindow.SetStatus(string.Format(UiText.Paths_NothingUploaded, summary));
    }

    async Task ImportFile()
    {
        if (await OwnerWindow.ChooseFile(UiText.Paths_SelectAPathListTxtOrGz) is { } file)
            await ImportPaths(false, file);
    }

    async Task ImportPaths(bool download, string? file = null)
    {
        var feed = Config.ScanFeed();
        var observed = ClientSession?.Discoveries;
        if (!download && file == null && observed == null)
            return;
        var client = OwnerWindow.Preferences.Root;
        var root = Config.ReviewRoot;
        var ct = BeginOperation(
            download
                ? UiText.Paths_DownloadingResLogger2Paths
                : UiText.Paths_CheckingPathsAgainstClientIndexes
        );
        IProgress<string> progress = new Progress<string>(s =>
        {
            if (!ct.IsCancellationRequested)
                OwnerWindow.SetStatus(s);
        });
        var result = await Task.Run(
            async () =>
            {
                if (download)
                {
                    try
                    {
                        return await PathImport.Download(client, root, feed, progress.Report, ct);
                    }
                    catch (Exception e)
                        when (!ct.IsCancellationRequested
                            && e is HttpRequestException or OperationCanceledException
                        )
                    {
                        throw new IOException(string.Format(UiText.Paths_ResLoggerUnavailable, e.Message), e);
                    }
                }
                if (file != null)
                    return PathImport.Import(
                        client,
                        root,
                        feed,
                        PathImport.Lines(file, file.EndsWith(".gz", StringComparison.OrdinalIgnoreCase), ct),
                        progress.Report,
                        ct
                    );
                return observed!.Review(client, root, feed, progress.Report, ct);
            },
            ct
        );
        if (ct.IsCancellationRequested)
            return;
        await MergeApprovals(result.Approved > 0, ct);
        ReportResult(string.Format(UiText.Paths_PathApprovalSummary, result.Approved, result.Pending));
    }

    void ReportResult(string message)
    {
        if (workspace)
            details.Text = message;
        OwnerWindow.SetStatus(message);
    }

    void RunJob(Func<Task> task)
    {
        if (busy)
            return;
        RunOperation(async () =>
        {
            busy = true;
            View.IsEnabled = false;
            try
            {
                await task();
            }
            catch (Exception exception) when (workspace && exception is not OperationCanceledException)
            {
                details.Text = ErrorMessage(exception);
                throw;
            }
            finally
            {
                busy = false;
                View.IsEnabled = true;
            }
        });
    }

    void RefreshPaths(bool changed)
    {
        if (changed)
            Config.Revision++;
        Refresh();
    }

    void Refresh()
    {
        if (workspace)
        {
            refreshCheckout?.Invoke();
            return;
        }
        selectedFile = verified = null;
        chosen = null;
        reason.Text = "";
        try
        {
            if (Config.GitRoot != "")
                release.Text = string.Format(UiText.Paths_Git, Config.GitRoot);
            else
            {
                var v = Config.ScanFeed().Installed();
                release.Text =
                    v == null
                        ? UiText.Paths_NoInstalledRelease
                        : string.Format(
                            UiText.Paths_ReleasePacksPaths,
                            v.Sequence,
                            v.Shards.Count(),
                            v.Shards.Sum(x => x.Count)
                        );
            }
        }
        catch (Exception e)
        {
            release.Text = ErrorMessage(e);
        }
        string dir = Path.Combine(Config.ReviewRoot, "queue");
        var labels = new Dictionary<string, string>();
        descriptions.Clear();
        var index = Path.Combine(Config.ReviewRoot, "review.tsv");
        if (File.Exists(index))
            foreach (var line in File.ReadLines(index).Skip(1))
            {
                var parts = line.Split('\t');
                if (parts.Length >= 5)
                    labels[parts[0]] = $"{parts[1]}   {parts[2]}   ·   {parts[4]}   {parts[3]}";
            }
        var approved = Path.Combine(Config.ReviewRoot, "approved");
        IEnumerable<string> files = Directory.Exists(dir) ? Directory.EnumerateFiles(dir, "*.json") : [];
        if (showApproved.IsChecked == true && Directory.Exists(approved))
            files = files.Concat(Directory.EnumerateFiles(approved, "*.json"));
        batches = files
            .Select(f => new Named<string>(
                (Path.GetDirectoryName(f) == approved ? UiText.Paths_Approved : UiText.Paths_Pending)
                    + (labels.GetValueOrDefault(Path.GetFileNameWithoutExtension(f)) ?? Path.GetFileName(f)),
                f
            ))
            .OrderBy(n => Path.GetDirectoryName(n.Value) == approved)
            .ThenBy(n => n.ToString())
            .ToArray();
        Filter();
        details.Text = UiText.Paths_ChooseAScanBatchToVerifyExport;
    }

    void Filter()
    {
        var term = search.Text?.Trim() ?? "";
        var matches = batches
            .Where(b =>
                b.ToString().Contains(term, StringComparison.OrdinalIgnoreCase)
                || b.Value.Contains(term, StringComparison.OrdinalIgnoreCase)
                || descriptions
                    .GetValueOrDefault(Path.GetFileNameWithoutExtension(b.Value), "")
                    .Contains(term, StringComparison.OrdinalIgnoreCase)
            )
            .ToArray();
        selectedFile = verified = null;
        chosen = null;
        details.Text = "";
        reason.Text = "";
        list.ItemsSource = matches;
        count.Text = string.Format(UiText.Paths_LOCALREVIEWOfBatches, matches.Length, batches.Length);
    }

    async Task Select(string path)
    {
        chosen = null;
        verified = null;
        selectedFile = path;
        reason.Text = "";
        if (new FileInfo(path).Length > 1048576)
            throw new InvalidDataException(UiText.Paths_ProposalExceeds1MiB);
        var bytes = await File.ReadAllBytesAsync(path, Lifetime.Token);
        var p = Proposal.Parse(bytes);
        if (path != selectedFile || Lifetime.IsCancellationRequested)
            return;
        chosen = bytes;
        details.Text =
            string.Format(UiText.Paths_Paths, p.Paths.Length, Path.GetFileName(path))
            + string.Join("\n", p.Paths.Select(c => $"{c.Pack}  {c.Path}"));
        OwnerWindow.SetStatus(UiText.Paths_LoadedVerifyAgainstTheActiveGameBefore);
    }

    async Task Publish()
    {
        var feed = Config.Signed();
        var seed = Path.Combine(Config.ReviewRoot, "seed");
        var approved = Path.Combine(Config.ReviewRoot, "approved");
        if (
            !Path.IsPathFullyQualified(feed.Location)
            || !Directory.Exists(seed)
            || !Directory.Exists(approved)
        )
            throw new InvalidOperationException(UiText.Paths_LocalMaintainersOnlyALocalFeedSeed);
        var release = new PathFeed(feed.Location, feed.PublicKey, feed.Location);
        string manifest = Path.Combine(feed.Location, "manifest.json");
        long sequence = File.Exists(manifest)
            ? checked(release.Verify(File.ReadAllBytes(manifest)).Sequence + 1)
            : 1;
        if (
            await OwnerWindow.ChooseFile(string.Format(UiText.Paths_SelectSigningKey, sequence))
            is not { } key
        )
            return;
        using var signer = System.Security.Cryptography.ECDsa.Create();
        signer.ImportFromPem(await File.ReadAllTextAsync(key));
        if (
            signer.ExportSubjectPublicKeyInfoPem().ReplaceLineEndings().Trim()
            != feed.PublicKey.ReplaceLineEndings().Trim()
        )
            throw new InvalidOperationException(UiText.Paths_TheSigningKeyDoesNotMatchThe);
        OwnerWindow.SetStatus(string.Format(UiText.Paths_SigningLocalRelease, sequence));
        await Task.Run(() => Publisher.Publish(seed, approved, feed.Location, key, sequence, "local"));
        await Update();
    }

    async Task Update()
    {
        if (OwnerWindow.Preferences.Git.Paths != "")
        {
            await UpdateRepository();
            return;
        }
        var ct = BeginOperation(UiText.Paths_CheckingSignedFeed);
        var progress = new Progress<string>(s =>
        {
            if (!ct.IsCancellationRequested)
                OwnerWindow.SetStatus(s);
        });
        var feed = Config.Feed();
        var version = await Task.Run(() => feed.Update(ct, progress), ct);
        RefreshPaths(true);
        ReportResult(string.Format(UiText.Paths_ReleaseInstalled, version.Sequence));
    }

    async Task Rollback()
    {
        if (Config.GitRoot != "")
            throw new InvalidOperationException(UiText.Paths_SelectAPreviousCheckoutInGitData);
        var ct = BeginOperation(UiText.Paths_CheckingPreviousRelease);
        var version = await Task.Run(() => Config.Feed().Rollback(), ct);
        Config.AutoUpdate = false;
        OwnerWindow.Preferences.Save();
        RefreshPaths(true);
        OwnerWindow.SetStatus(
            string.Format(UiText.Paths_RestoredReleaseStartupUpdatesPaused, version.Sequence)
        );
    }

    async Task Scan()
    {
        var feed = Config.ScanFeed();
        var ct = BeginOperation(UiText.Paths_ScanningSheetsAndClientIndexes);
        using var scanProgress = OwnerWindow.TrackProgress(ct);
        string destination = Path.Combine(
            Config.ReviewRoot,
            "scans",
            DateTime.UtcNow.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N")[..6]
        );
        string client = OwnerWindow.Preferences.Root,
            defs = Directory.Exists(ClientSession.Game.DefinitionSource)
                ? ClientSession.Game.DefinitionSource
                : OwnerWindow.Preferences.Definitions;
        var progress = new Progress<string>(s =>
        {
            if (!ct.IsCancellationRequested)
                OwnerWindow.SetStatus(s);
        });
        var root = Config.ReviewRoot;
        var result = await Task.Run(
            () =>
                AutomaticReview.Scan(
                    client,
                    destination,
                    root,
                    feed,
                    defs,
                    ((IProgress<string>)progress).Report,
                    ct,
                    scanProgress.Report
                ),
            ct
        );
        await MergeApprovals(result.Approved > 0, ct);
        details.Text = string.Format(UiText.Paths_ScanResults, result.Approved, result.Pending, destination);
        OwnerWindow.SetStatus(
            string.Format(UiText.Paths_ScanApprovalSummary, result.Approved, result.Pending)
        );
    }

    async Task Verify()
    {
        if (chosen is not { } data)
        {
            OwnerWindow.SetStatus(UiText.Paths_ChooseAProposal);
            return;
        }
        var ct = BeginOperation(UiText.Paths_VerifyingHashesAndDataLocations);
        using var operationProgress = OwnerWindow.TrackProgress(ct);
        var client = OwnerWindow.Preferences.Root;
        string temp = Path.Combine(Path.GetTempPath(), "gb-check-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            string path = Path.Combine(temp, "batch.json");
            await File.WriteAllBytesAsync(path, data, ct);
            await Task.Run(
                () => ClientScanner.Run([client, temp, "", "--verify", path], _ => { }, ct, definitions: ""),
                ct
            );
            if (chosen == data)
                verified = PathFeed.Digest(data);
            OwnerWindow.SetStatus(UiText.Paths_AllPathsConfirmedOnThisClient);
        }
        finally
        {
            Directory.Delete(temp, true);
        }
    }

    async Task MergeApprovals(bool changed, CancellationToken token)
    {
        var root = Config.ReviewRoot;
        try
        {
            int added = await Task.Run(
                () => HashListDatabase.MergeApproved(root, HashListDatabase.BundledPath, token),
                token
            );
            changed |= added > 0;
        }
        finally
        {
            RefreshPaths(changed);
        }
    }

    async Task Export()
    {
        if (chosen is not { } data || verified != PathFeed.Digest(data))
            throw new IOException(UiText.Paths_VerifyThisProposalFirst);
        if (await OwnerWindow.ChooseFolder(UiText.Paths_SelectYourPathsForkCheckout) is not { } root)
            return;
        if (!Directory.Exists(Path.Combine(root, ".git")) && !File.Exists(Path.Combine(root, ".git")))
            throw new IOException(UiText.Paths_SelectAGitCheckout);
        var folder = Directory.CreateDirectory(Path.Combine(root, "proposals"));
        if (folder.Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new IOException(UiText.Paths_InvalidProposalsFolder);
        var file = Path.Combine(folder.FullName, Review.Id(data) + ".json");
        Proposal.Parse(data).Save(file);
        OwnerWindow.SetStatus(string.Format(UiText.Paths_ReviewExport, file));
    }

    async Task Submit()
    {
        if (chosen is not { } data)
        {
            OwnerWindow.SetStatus(UiText.Paths_ChooseAScanBatchFirst);
            return;
        }
        if (verified != PathFeed.Digest(data))
            await Verify();
        if (verified != PathFeed.Digest(data))
            return;
        var repo = Config.Repository;
        if (string.IsNullOrEmpty(repo))
            throw new InvalidOperationException(UiText.Paths_SaveAGitHubRepositoryBeforeSubmitting);
        var ct = BeginOperation(string.Format(UiText.Paths_SubmittingPRTo, repo));
        var link = await Review.Submit(repo, data, ct, OwnerWindow.Preferences.Access.Read(AccessKeys.Paths));
        details.Text = link + "\n" + details.Text;
        OwnerWindow.SetStatus(link);
    }

    async Task Decide(bool approve)
    {
        if (chosen is not { } data)
        {
            OwnerWindow.SetStatus(UiText.Paths_ChooseAProposal);
            return;
        }
        var digest = PathFeed.Digest(data);
        if (approve && verified != digest)
            await Verify();
        if (chosen != data || (approve && verified != digest))
            return;

        var root = Config.ReviewRoot;
        var note = reason.Text?.Trim();
        if (string.IsNullOrWhiteSpace(note))
            note = approve ? "Verified against the active client" : "Rejected locally";
        var state = Review.Stage(root, data);
        if (state.StartsWith("queue/", StringComparison.Ordinal))
            Review.Decide(root, Review.Id(data), approve, note, digest);
        else if (!state.StartsWith(approve ? "approved/" : "rejected/", StringComparison.Ordinal))
        {
            OwnerWindow.SetStatus(state);
            return;
        }
        if (approve)
            await MergeApprovals(true, Lifetime.Token);
        else
            Refresh();
        OwnerWindow.SetStatus(approve ? UiText.Paths_ApprovedBatchHint : UiText.Paths_RejectedLocally);
    }
}
