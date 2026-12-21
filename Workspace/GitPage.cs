using Godbert.Controls;
using Godbert.Desktop;
using Godbert.Versions;

namespace Godbert.Workspace;

sealed class GitPage : PageBase
{
    internal Action RefreshScans { get; }
    readonly TextBlock state = CreateLabel("", 13, Accent);

    public void Report(string text)
    {
        state.Text = text;
        ToolTip.SetTip(state, text);
    }

    public GitPage(Shell w, Control advancedSources)
        : base(w)
    {
        var p = w.Preferences;
        var sync = CreateLabel("", 13, Accent);
        sync.IsVisible = false;
        sync.TextWrapping = Avalonia.Media.TextWrapping.Wrap;
        var git = p.Git;
        var defs = CreateTextBox(UiText.Workspace_HTTPSCloneURLOrCheckoutRoot, git.Definitions);
        var catalog = CreateTextBox(UiText.Workspace_HTTPSCloneURLOrCheckoutRoot, git.Paths);
        var scan = new CheckBox { Content = UiText.Workspace_ScanNewBuildsLocally, IsChecked = p.IdleScan };
        var auto = new CheckBox { Content = UiText.Workspace_PullOnStartup, IsChecked = git.AutoUpdate };
        var list = new ComboBox
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            PlaceholderText = UiText.Workspace_ChooseAGitVersion,
        };
        var local = new ComboBox
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            PlaceholderText = UiText.Workspace_ChooseALocalScan,
        };
        RefreshScans = () =>
        {
            var selected = (local.SelectedItem as Snapshot)?.File;
            var scans = VersionStore.Read(p.VersionDirectory, w.Data).Where(s => !s.Shared).ToArray();
            local.ItemsSource = scans;
            local.SelectedItem = scans.FirstOrDefault(s => s.File == selected);
        };
        var region = CreateComboBox(GitVersion.Regions, -1);
        region.PlaceholderText = UiText.Workspace_Region;
        var label = CreateTextBox(UiText.Workspace_PublicPatchLabelEG759);
        Control Source(string name, TextBox box) =>
            GridWithColumns(
                "118,*,Auto",
                CreateLabel(name, 14),
                box,
                CreateButton(
                    UiText.Common_Browse,
                    () =>
                        RunOperation(async () =>
                        {
                            if (
                                await w.ChooseFolder(string.Format(UiText.Workspace_CheckoutRoot, name)) is
                                { } root
                            )
                                box.Text = root;
                        })
                )
            );
        void Reload()
        {
            RefreshScans();
            list.ItemsSource =
                git.VersionRoot == "" ? Array.Empty<GitVersion>() : GitVersion.List(git.VersionRoot);
        }
        static string SourceText(TextBox box)
        {
            string value = box.Text?.Trim() ?? "";
            if (
                value != ""
                && !Path.IsPathFullyQualified(value)
                && (
                    !Uri.TryCreate(value, UriKind.Absolute, out var uri)
                    || uri.Scheme != "https"
                    || uri.UserInfo != ""
                    || uri.Query != ""
                )
            )
                throw new IOException(UiText.Workspace_UseALocalCheckoutOrAnHTTPS);
            return value;
        }
        string lastPathSource = git.Paths;
        async Task SaveSources()
        {
            if (w.SettingUpPaths)
            {
                sync.IsVisible = true;
                sync.Text = UiText.Paths_SetupBusy;
                return;
            }
            RefreshPathSource();
            var d = SourceText(defs);
            var c = SourceText(catalog);
            if (git.Definitions != d)
                git.DefinitionRoot = "";
            if (git.Paths != c && p.Paths != null)
                p.Paths.GitRoot = "";
            if (git.Paths != c)
            {
                git.VersionRoot = "";
                p.LoadPublicRemarks();
            }
            git.Definitions = d;
            lastPathSource = git.Paths = c;
            if (c == GitSources.ProjectPaths)
                (p.Paths ??= new()).Repository = "ClayLivince/SaintCoinach.Paths";
            git.AutoUpdate = auto.IsChecked == true && (d != "" || c != "");
            p.IdleScan = scan.IsChecked == true;
            if (!p.TrySave())
            {
                sync.IsVisible = true;
                sync.Text = UiText.Definitions_SettingsFailed;
                return;
            }
            w.ResetIdle();
            sync.IsVisible = true;
            if (git.NeedsGit && !await w.EnsureGit())
            {
                sync.Text = UiText.Workspace_WorkingOffline;
                return;
            }
            sync.Text = UiText.Workspace_ReadingGitSources;
            var token = BeginOperation(UiText.Common_UpdatingGitData);
            using var progress = w.TrackProgress(token);
            sync.Text = await git.Sync(p, token, progress.ReportStage);
            if (d != "" && p.Definitions != "")
                sync.Text += UiText.Workspace_LocalDefinitionOverrideActive;
            Reload();
        }
        async Task Import()
        {
            if (list.SelectedItem is not GitVersion entry)
                throw new IOException(UiText.Workspace_GitVersionRequired);
            var token = BeginOperation(UiText.Workspace_BuildingLocalSQLiteIndex);
            await Task.Run(() => VersionStore.Import(p.VersionDirectory, entry, token), token);
            sync.IsVisible = true;
            sync.Text = string.Format(UiText.Workspace_InventoryIndexed, entry);
        }
        async Task Export()
        {
            if (local.SelectedItem is not Snapshot selected || region.SelectedItem is not string area)
                throw new IOException(UiText.Workspace_ChooseALocalScanAndItsRegion);
            var name = label.Text?.Trim() ?? "";
            if (!GitVersion.Valid(name))
                throw new IOException(UiText.Workspace_EnterAPublicPatchLabel);
            if (await w.ChooseFolder(UiText.Workspace_SelectYourPublicDataForkCheckout) is not { } root)
                return;
            var token = BeginOperation(UiText.Workspace_WritingGitTextFiles);
            var entry = await Task.Run(() => VersionStore.Export(selected, root, area, name, token), token);
            sync.IsVisible = true;
            sync.Text = string.Format(UiText.Workspace_ReviewExport, entry.Folder);
            Reload();
        }
        try
        {
            Reload();
        }
        catch (Exception ex)
        {
            sync.IsVisible = true;
            sync.Text = ex.Message;
        }
        Report(w.IdleStatus);
        var sourceHint = CreateLabel(UiText.Workspace_SourceDescription, 13, Muted);
        sourceHint.TextWrapping = Avalonia.Media.TextWrapping.Wrap;
        var defaults = GitSources.Project();
        void UseProjectDefaults()
        {
            defs.Text = defaults.Definitions;
            catalog.Text = defaults.Paths;
            auto.IsChecked = defaults.AutoUpdate;
        }
        var defaultsButton = CreateButton(UiText.Workspace_ProjectSources, UseProjectDefaults);
        var repositories = SettingsPage.Section(
            UiText.Workspace_Repositories,
            VerticalStack(
                Source(UiText.Common_Definitions, defs),
                Source(UiText.Workspace_PublicData, catalog),
                sourceHint
            )
        );
        var sourceSummary = CreateLabel("", 13, Muted);
        void RefreshSummary()
        {
            var definitions = defs.Text?.Trim() ?? "";
            var publicData = catalog.Text?.Trim() ?? "";
            var sources = new List<string>();
            if (definitions.Length > 0)
                sources.Add(string.Format(UiText.Workspace_GitDefinitionSource, definitions));
            if (publicData.Length > 0)
                sources.Add(string.Format(UiText.Workspace_GitPublicSource, publicData));
            sourceSummary.Text =
                sources.Count == 0
                    ? UiText.Workspace_NoGitSourcesConfigured
                    : string.Join(Environment.NewLine, sources);
            auto.IsEnabled = sources.Count > 0;
            defaultsButton.IsVisible = definitions != defaults.Definitions || catalog.Text != defaults.Paths;
            ToolTip.SetTip(sourceSummary, sourceSummary.Text);
        }
        defs.TextChanged += (_, _) => RefreshSummary();
        catalog.TextChanged += (_, _) => RefreshSummary();
        RefreshSummary();
        // The Paths tab can clone the default repository without reopening Workspace.
        void RefreshPathSource()
        {
            if (lastPathSource == git.Paths)
                return;
            if (catalog.Text == lastPathSource)
                catalog.Text = git.Paths;
            lastPathSource = git.Paths;
            Reload();
        }
        var history = SettingsPage.Section(
            UiText.Workspace_History,
            VerticalStack(
                GridWithColumns(
                    "*,Auto,Auto",
                    list,
                    CreateButton(UiText.Workspace_IndexLocally, () => RunOperation(Import)),
                    CreateButton(UiText.Common_Versions, () => w.Navigate(PageId.Versions))
                ),
                CreateLabel(UiText.Workspace_IndexHint, 13, Muted),
                CreateLabel(UiText.Workspace_CONTRIBUTEASCAN, 13, Accent),
                local,
                GridWithColumns(
                    "Auto,*,Auto",
                    region,
                    label,
                    CreateButton(UiText.Workspace_ExportToCheckout, () => RunOperation(Export))
                ),
                CreateLabel(UiText.Workspace_ContributionHint, 13, Muted)
            )
        );
        View = new ScrollViewer
        {
            Content = VerticalStack(
                CreateCard(
                    VerticalStack(
                        GridWithColumns(
                            "*,Auto,Auto",
                            CreateLabel(UiText.Workspace_Updates, 16, Accent),
                            defaultsButton,
                            CreateButton(UiText.Workspace_SaveSync, () => RunOperation(SaveSources), true)
                        ),
                        sourceSummary,
                        HorizontalStack(auto, scan),
                        sync,
                        state
                    )
                ),
                repositories,
                history,
                SettingsPage.Section(UiText.Workspace_AdvancedSources, advancedSources)
            ),
        };
        View.AttachedToVisualTree += (_, _) => RefreshPathSource();
    }
}
