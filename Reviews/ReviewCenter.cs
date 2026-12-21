using System.Text.Json;
using Godbert.Controls;
using Godbert.Data;
using Godbert.Definitions;
using Godbert.Desktop;
using Godbert.Workspace;
using SaintCoinach.Distribution;

namespace Godbert.Reviews;

sealed partial class ReviewCenter : PageBase
{
    readonly DefinitionReview hub;
    readonly DefinitionCatalog catalog;
    readonly TextBox branch,
        message = CreateTextBox(UiText.Review_SubmissionTitleOrReviewReason),
        number = CreateTextBox(UiText.Review_PR);
    readonly ListBox inbox = new();
    readonly ComboBox file = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    readonly TextBox left = CreateOutputBox(),
        right = CreateOutputBox();
    readonly TextBlock status = CreateLabel("", 13, Muted);
    readonly PathsPage paths;
    readonly Grid panel;
    string? selected;
    Submission? proposal;
    (int Number, string Sha, string Id, string Repo)? remote;
    bool busy;
    string Client => OwnerWindow.Preferences.Root;

    public ReviewCenter(Shell w)
        : base(w)
    {
        catalog = w.Preferences.Catalog;
        hub = catalog.CreateReview(Client);
        paths = new PathsPage(w);
        branch = CreateTextBox(UiText.Review_Branch, catalog.Branch);
        inbox.SelectionChanged += (_, _) =>
        {
            if (inbox.SelectedItem is Named<string> row)
            {
                try
                {
                    Show(hub.Load(row.Value), row.Value);
                }
                catch (Exception e)
                {
                    OwnerWindow.ShowError(e);
                }
            }
        };
        file.SelectionChanged += (_, _) =>
        {
            try
            {
                Diff();
            }
            catch (Exception e)
            {
                OwnerWindow.ShowError(e);
            }
        };
        var queue = GridWithRows(
            "Auto,*,Auto",
            CreateLabel(UiText.Review_PENDINGREVIEWS, 12, Muted),
            inbox,
            HorizontalStack(
                CreateButton(UiText.Review_Import, () => RunJob(Import)),
                CreateButton(UiText.Common_Export, () => RunJob(Export))
            )
        );
        var diff = GridWithRows(
            "Auto,Auto,*,Auto,Auto",
            file,
            GridWithColumns(
                "*,*",
                CreateLabel(UiText.Review_Approved, 13, Muted),
                CreateLabel(UiText.Review_Proposed, 13, Accent)
            ),
            GridWithColumns("*,*", left, right),
            message,
            HorizontalStack(
                CreateButton(UiText.Common_Verify, () => RunJob(Verify)),
                CreateButton(UiText.Review_Samples, () => RunJob(Samples)),
                CreateButton(UiText.Common_ApproveLocally, () => RunJob(() => Decide(true)), true),
                CreateButton(UiText.Common_RejectLocally, () => RunJob(() => Decide(false))),
                CreateButton(UiText.Common_OpenSheet, OpenSheet)
            )
        );
        var previous = new ComboBox
        {
            PlaceholderText = UiText.Review_Branches,
            ItemsSource = hub.Branches().ToArray(),
            MinWidth = 120,
        };
        previous.SelectionChanged += (_, _) =>
        {
            if (previous.SelectedItem is string name)
                branch.Text = name;
        };
        var github = new Expander
        {
            Header = string.Format(UiText.Review_GitHub, catalog.Repository),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Content = GridWithColumns(
                "Auto,*,Auto,Auto",
                CreateButton(UiText.Common_ForkCreatePR, () => RunJob(Push)),
                number,
                CreateButton(UiText.Review_LoadPR, () => RunJob(LoadPr)),
                CreateButton(UiText.Review_SendPRReview, () => RunJob(ReviewPr))
            ),
        };
        panel = GridWithRows(
            "Auto,Auto,*,Auto",
            GridWithColumns(
                "*,Auto,Auto,Auto,Auto,Auto,Auto",
                branch,
                previous,
                CreateButton(UiText.Review_OpenCreate, () => RunJob(Checkout)),
                CreateButton(UiText.Review_Sync, () => RunJob(Sync)),
                CreateButton(UiText.Review_Edit, () => RunJob(Edit)),
                CreateButton(UiText.Common_Preview, () => RunJob(Preview)),
                CreateButton(UiText.Review_SubmitLocally, () => RunJob(Submit), true)
            ),
            GridWithColumns(
                "*,Auto",
                status,
                CreateActionMenu(
                    UiText.Review_Releases,
                    (UiText.Review_PublishLocally, () => RunJob(Publish)),
                    (UiText.Review_InstallLatest, () => RunJob(() => Install(false))),
                    (UiText.Common_Rollback, () => RunJob(() => Install(true))),
                    (UiText.Review_UseBundled, () => RunJob(Bundled)),
                    (UiText.Review_History, History)
                )
            ),
            GridWithColumns("2*,5*", CreateCard(queue), CreateCard(diff)),
            github
        );
        View = new TabControl
        {
            ItemsSource = new TabItem[]
            {
                new() { Header = UiText.Common_Definitions, Content = panel },
                new() { Header = UiText.Review_Paths, Content = paths.View },
                new() { Header = UiText.Shell_GitHubPRs, Content = GitHubSettings(github) },
            },
        };
        Refresh();
        status.Text = UiText.Review_PreparingTheDefinitionReviewWorkspace;
        RunJob(async () =>
        {
            await Task.Run(() => hub.Initialize(catalog.Baseline(Client)));
            Refresh();
        });
    }

    public override void Cancel()
    {
        paths.Cancel();
        base.Cancel();
    }

    public override void Dispose()
    {
        paths.Dispose();
        base.Dispose();
    }

    string Branch => branch.Text?.Trim() ?? "";
    string Note =>
        string.IsNullOrWhiteSpace(message.Text)
            ? throw new ArgumentException(UiText.Review_EnterATitleOrReason)
            : message.Text.Trim();

    void RunJob(Func<Task> work)
    {
        if (busy)
            return;
        busy = true;
        panel.IsEnabled = false;
        RunOperation(async () =>
        {
            try
            {
                await work();
            }
            finally
            {
                busy = false;
                panel.IsEnabled = true;
            }
        });
    }

    void Refresh()
    {
        selected = null;
        proposal = null;
        file.ItemsSource = null;
        left.Text = right.Text = "";
        var items = hub.Pending()
            .Select(id => new Named<string>(id[..10] + "   " + Truncate(hub.Load(id).Message, 34), id))
            .ToArray();
        inbox.ItemsSource = items;
        string version = UiText.Review_BundledLocal;
        try
        {
            if (catalog.PublicKey != "" && catalog.Feed(Client).Installed() is { } r)
                version = string.Format(UiText.Review_CachedV, r.Sequence);
        }
        catch (Exception e)
        {
            version = e.Message;
        }
        status.Text = string.Format(
            UiText.Review_PendingActive,
            items.Length,
            version,
            ClientSession.Game.DefinitionSource
        );
        ToolTip.SetTip(status, DefinitionCatalog.Home);
    }

    void Show(Submission p, string? id)
    {
        proposal = p;
        selected = id;
        file.ItemsSource = p.Changes.Select(c => c.File).ToArray();
        file.SelectedIndex = 0;
        Diff();
        status.Text = string.Format(UiText.Review_Files, p.Branch, p.Message, p.Changes.Length);
    }

    void Diff()
    {
        if (proposal == null || file.SelectedIndex < 0)
            return;
        var c = proposal.Changes[file.SelectedIndex];
        var path = Path.Combine(hub.Current, c.File);
        var old = File.Exists(path) ? File.ReadAllBytes(path) : null;
        var lines = new List<string>();
        var values = new List<string>();
        void Compare(string key, JsonElement a, JsonElement b)
        {
            if (lines.Count >= 400)
                return;
            if (a.ValueKind == b.ValueKind && a.ValueKind == JsonValueKind.Object)
            {
                foreach (
                    var name in a.EnumerateObject().Concat(b.EnumerateObject()).Select(x => x.Name).Distinct()
                )
                {
                    a.TryGetProperty(name, out var x);
                    b.TryGetProperty(name, out var y);
                    Compare(key + "." + name, x, y);
                }
            }
            else if (a.ValueKind == b.ValueKind && a.ValueKind == JsonValueKind.Array)
            {
                for (
                    int i = 0;
                    i < Math.Max(a.GetArrayLength(), b.GetArrayLength()) && lines.Count < 400;
                    i++
                )
                    Compare(
                        key + "[" + i + "]",
                        i < a.GetArrayLength() ? a[i] : default,
                        i < b.GetArrayLength() ? b[i] : default
                    );
            }
            else if (a.ValueKind != b.ValueKind || a.ToString() != b.ToString())
            {
                lines.Add(
                    key
                        + "\n"
                        + Truncate(
                            a.ValueKind == JsonValueKind.Undefined ? UiText.Review_Missing : a.GetRawText(),
                            1200
                        )
                );
                values.Add(
                    key
                        + "\n"
                        + Truncate(
                            b.ValueKind == JsonValueKind.Undefined ? UiText.Review_Missing : b.GetRawText(),
                            1200
                        )
                );
            }
        }
        using var previous = old == null ? null : JsonDocument.Parse(old);
        using var next = JsonDocument.Parse(c.Content);
        Compare("$", previous?.RootElement ?? default, next.RootElement);
        left.Text = string.Join("\n\n", lines);
        right.Text = string.Join("\n\n", values);
        if (lines.Count == 0)
            left.Text = right.Text = UiText.Review_FormattingOnly;
        if (lines.Count >= 400)
            OwnerWindow.SetStatus(UiText.Review_DifferenceLimitHint);
    }

    void OpenSheet()
    {
        if (file.SelectedItem is string name && !name.Contains('/'))
            OwnerWindow.OpenEditor(Path.GetFileNameWithoutExtension(name));
    }

    async Task Edit()
    {
        if (OwnerWindow.Preferences.Definitions != hub.Work(Branch))
            await Checkout();
        if (OwnerWindow.Preferences.Definitions == hub.Work(Branch))
            OwnerWindow.OpenEditor();
    }

    async Task Checkout()
    {
        var name = Branch;
        OwnerWindow.Preferences.Definitions = await Task.Run(() => hub.Checkout(name));
        catalog.Branch = name;
        OwnerWindow.Preferences.Save();
        await OwnerWindow.Connect(PageId.Review);
    }

    async Task Sync()
    {
        string name = Branch;
        string path = await Task.Run(() => hub.Sync(name));
        if (OwnerWindow.Preferences.Definitions == path)
            await OwnerWindow.Connect(PageId.Review);
        OwnerWindow.SetStatus(UiText.Review_SyncComplete);
    }

    async Task Preview()
    {
        var name = Branch;
        var text = message.Text ?? "";
        var p = await Task.Run(() => hub.Compare(name, text));
        inbox.SelectedIndex = -1;
        Show(p, null);
    }

    async Task Submit()
    {
        var name = Branch;
        var note = Note;
        var id = await Task.Run(() =>
            hub.Submit(JsonSerializer.SerializeToUtf8Bytes(hub.Compare(name, note)))
        );
        Select(id);
    }

    void Select(string id)
    {
        Refresh();
        inbox.SelectedItem = inbox.Items.OfType<Named<string>>().Single(i => i.Value == id);
    }

    async Task Import()
    {
        if (await OwnerWindow.ChooseFile(UiText.Review_ImportDefinitionSubmission) is not { } path)
            return;
        if (new FileInfo(path).Length > 8388608)
            throw new IOException(UiText.Review_TooLarge);
        Select(hub.Submit(await File.ReadAllBytesAsync(path)));
    }

    string Selected =>
        selected ?? throw new InvalidOperationException(UiText.Review_SelectAPendingSubmission);

    async Task Export()
    {
        var p = hub.Load(Selected);
        if (await OwnerWindow.ChooseSavePath(Selected + ".json") is { } path)
            await File.WriteAllBytesAsync(path, JsonSerializer.SerializeToUtf8Bytes(p));
    }

    async Task Verify()
    {
        var p = hub.Load(Selected);
        await Task.Run(() => hub.Verify(p));
        OwnerWindow.SetStatus(UiText.Review_AllActiveClientLayoutsVerified);
    }

    async Task Samples()
    {
        if (file.SelectedItem is not string name || name.Contains('/'))
            throw new IOException(UiText.Review_SelectASheetDefinition);
        var p = hub.Load(Selected);
        string sheet = Path.GetFileNameWithoutExtension(name),
            client = Client;
        var lang = ClientSession.Language;
        var token = BeginOperation(UiText.Review_ValidatingAndReadingSamples);
        var result = await Task.Run(
            () =>
            {
                var version = hub.Verify(p);
                using var source = new Session(client, hub.Current, lang);
                using var candidate = new Session(client, hub.Version(version), lang);
                var before = new Sheet(source, sheet, token);
                var after = new Sheet(candidate, sheet, token);
                string Describe(Sheet table)
                {
                    var rows = table.Keys.Take(4).ToArray();
                    return string.Join(
                        "\n\n",
                        table
                            .Fields.Take(512)
                            .Select(f =>
                                $"#{f.Column}   {f.Name}   {f.Type}   +{f.Offset}\n"
                                + string.Join(
                                    "\n",
                                    rows.Select(row =>
                                    {
                                        var cell = table.Read(row, f, false);
                                        return $"{row}   {Truncate(cell.Text, 120)}   {cell.Target} {cell.Id}";
                                    })
                                )
                            )
                    );
                }
                return (Old: Describe(before), New: Describe(after));
            },
            token
        );
        left.Text = result.Old;
        right.Text = result.New;
        OwnerWindow.SetStatus(UiText.Review_FirstFourRowsUpTo512Columns);
    }

    async Task Decide(bool approve)
    {
        string id = Selected,
            note = Note;
        await Task.Run(() => hub.Decide(id, approve, note));
        Refresh();
        OwnerWindow.SetStatus(approve ? UiText.Review_ApprovedLocally : UiText.Review_RejectedLocally);
    }

    async Task Publish()
    {
        string? path;
        if (catalog.PublicKey == "" && string.IsNullOrWhiteSpace(catalog.LocalFeed))
        {
            path = catalog.CreateLocalKey();
        }
        else if (
            catalog.LocalFeed == Path.Combine(DefinitionCatalog.Home, "feed")
            && File.Exists(Path.Combine(DefinitionCatalog.Home, "local.pem"))
        )
            path = Path.Combine(DefinitionCatalog.Home, "local.pem");
        else if ((path = await OwnerWindow.ChooseFile(UiText.Review_ChooseMatchingPrivateSigningPEM)) == null)
            return;
        OwnerWindow.Preferences.Save();
        var feed = catalog.Feed(Client);
        var r = await Task.Run(() => hub.Publish(feed, File.ReadAllText(path)));
        OwnerWindow.SetStatus(
            string.Format(UiText.Review_PublishedVAtUseInstallLatestTo, r.Sequence, feed.Location)
        );
    }

    async Task Install(bool rollback)
    {
        OwnerWindow.Preferences.Save();
        var feed = catalog.Feed(Client);
        if (rollback)
        {
            await Task.Run(() => feed.Rollback());
            catalog.AutoUpdate = false;
        }
        else
            await Task.Run(() => feed.Update(Lifetime.Token));
        catalog.UseRelease = true;
        OwnerWindow.Preferences.Definitions = "";
        OwnerWindow.Preferences.Save();
        await OwnerWindow.Connect(PageId.Review);
    }

    async Task Bundled()
    {
        catalog.UseRelease = false;
        OwnerWindow.Preferences.Definitions = "";
        OwnerWindow.Preferences.Save();
        await OwnerWindow.Connect(PageId.Review);
    }

    void History()
    {
        var folder = Path.Combine(catalog.ReviewRoot(), "decisions");
        status.Text = string.Format(UiText.Review_ReviewHistory, folder);
        left.Text = Directory.Exists(folder)
            ? string.Join(
                "\n\n",
                Directory
                    .GetFiles(folder, "*.json")
                    .OrderByDescending(File.GetLastWriteTimeUtc)
                    .Take(100)
                    .Select(File.ReadAllText)
            )
            : UiText.Review_NoReviewsYet;
        right.Text =
            catalog.PublicKey == ""
                ? ""
                : string.Join(
                    "\n",
                    new[] { catalog.Feed(Client).Current, catalog.Feed(Client).Previous }
                        .Where(File.Exists)
                        .Select(f => catalog.Feed(Client).Verify(File.ReadAllBytes(f)))
                        .Select(r => $"v{r.Sequence}   {r.Revision}")
                );
    }

    async Task Push()
    {
        var p = hub.Load(Selected);
        await Task.Run(() => hub.Verify(p));
        using var api = new GitHubDefinitions(
            catalog.Repository,
            Lifetime.Token,
            tokenValue: OwnerWindow.Preferences.Access.Read(AccessKeys.Definitions)
        );
        OwnerWindow.SetStatus(await api.Submit(p, hub.Current));
    }

    async Task LoadPr()
    {
        var n = int.Parse(number.Text!);
        var repository = catalog.Repository;
        using var api = new GitHubDefinitions(
            repository,
            Lifetime.Token,
            tokenValue: OwnerWindow.Preferences.Access.Read(AccessKeys.Definitions)
        );
        var (p, sha) = await api.Read(n);
        var id = hub.Submit(JsonSerializer.SerializeToUtf8Bytes(p));
        remote = (n, sha, id, repository);
        Select(id);
    }

    async Task ReviewPr()
    {
        if (remote is not { } pr || pr.Id != Selected)
            throw new IOException(UiText.Review_LoadTheGitHubPRFirst);
        string reason = Note;
        var dialog = new Window
        {
            Title = UiText.Review_GitHubReview,
            Width = 490,
            Height = 160,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
        };
        dialog.Content = CreateCard(
            VerticalStack(
                CreateLabel(pr.Repo + " #" + pr.Number + " @ " + pr.Sha[..10]),
                HorizontalStack(
                    CreateButton(UiText.Review_ApprovePR, () => dialog.Close(1)),
                    CreateButton(UiText.Review_RequestChanges, () => dialog.Close(2)),
                    CreateButton(UiText.Common_Cancel, () => dialog.Close(0))
                )
            )
        );
        int decision = await dialog.ShowDialog<int>(OwnerWindow);
        if (decision == 0)
            return;
        if (decision == 1)
            await Verify();
        using var api = new GitHubDefinitions(
            pr.Repo,
            Lifetime.Token,
            tokenValue: OwnerWindow.Preferences.Access.Read(AccessKeys.Definitions)
        );
        OwnerWindow.SetStatus(await api.Review(pr.Number, pr.Sha, decision == 1, reason));
    }
}
