using Godbert.Controls;
using Godbert.Desktop;
using Godbert.Reviews;

namespace Godbert.Workspace;

sealed partial class SettingsPage : PageBase
{
    internal readonly GitPage Updates;
    readonly PathsPage pathTools;

    public override void Dispose()
    {
        pathTools.Dispose();
        Updates.Dispose();
        base.Dispose();
    }

    public override void Cancel()
    {
        pathTools.Cancel();
        Updates.Cancel();
        base.Cancel();
    }

    internal static Expander Section(string title, Control content) =>
        new()
        {
            Header = title,
            Content = content,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
        };

    public SettingsPage(Shell w, bool gitData = false)
        : base(w)
    {
        var p = OwnerWindow.Preferences;
        var path = CreateTextBox(UiText.Shell_GameFolderGameOrSqpack);
        // Display the managed directory without creating a manual override that would bypass client matching.
        var defs = CreateTextBox(
            Directory.Exists(p.Git.DefinitionRoot)
                ? p.Git.DefinitionRoot
                : UiText.Shell_EmptyUsesConfiguredGitReleaseOrBundled,
            p.Definitions
        );
        Control Field(string text, TextBox box, bool folder) =>
            VerticalStack(
                CreateLabel(text, 13, Muted),
                GridWithColumns(
                    "*,Auto",
                    box,
                    CreateButton(
                        UiText.Common_Browse,
                        () =>
                            RunOperation(async () =>
                            {
                                var v = folder
                                    ? await OwnerWindow.ChooseFolder(text)
                                    : await OwnerWindow.ChooseFile(text);
                                if (v != null)
                                    box.Text = v;
                            })
                    )
                )
            );
        var log = CreateOutputBox();
        void Refresh()
        {
            var f = Path.Combine(Settings.Folder, "godbert.log");
            log.Text = File.Exists(f)
                ? string.Join(Environment.NewLine, File.ReadLines(f).TakeLast(90))
                : UiText.Shell_NoErrorsRecorded;
        }
        log.Height = 200;
        var diagnostics = Section(
            UiText.Workspace_Log,
            VerticalStack(
                GridWithColumns(
                    "*,Auto",
                    CreateLabel(string.Format(UiText.Shell_ApplicationLog, Settings.Folder), 13, Muted),
                    CreateButton(UiText.Shell_RefreshLog, Refresh)
                ),
                log
            )
        );
        diagnostics.Expanded += (_, _) => Refresh();
        var entries = VerticalStack();
        foreach (var root in p.Clients)
        {
            bool active =
                ClientSession != null && string.Equals(root, p.Root, StringComparison.OrdinalIgnoreCase);
            var name = CreateLabel(root, 14, active ? Accent : Ink);
            ToolTip.SetTip(name, root);
            var use = CreateButton(
                active ? UiText.Shell_Connected : UiText.Shell_Switch,
                () => RunOperation(() => OwnerWindow.Connect(PageId.Workspace, root))
            );
            use.IsEnabled = !active;
            entries.Children.Add(
                GridWithColumns(
                    "*,Auto,Auto",
                    name,
                    use,
                    CreateButton(UiText.Common_Remove, () => OwnerWindow.RemoveClient(root))
                )
            );
        }
        void AddClient() => RunOperation(() => OwnerWindow.Connect(PageId.Data, path.Text ?? ""));
        OnEnterPressed(path, AddClient);
        var apply = CreateButton(
            UiText.Shell_ApplySettings,
            () =>
                RunOperation(() =>
                    OwnerWindow.Connect(PageId.Workspace, definitions: defs.Text?.Trim() ?? "")
                ),
            true
        );
        apply.IsEnabled = ClientSession != null;
        var definitionSource = Section(
            UiText.Workspace_ClientDefinitions,
            VerticalStack(
                Field(UiText.Shell_DEFINITIONSDIRECTORYFORTHISCLIENT, defs, true),
                HorizontalStack(CreateButton(UiText.Workspace_UseAutomatic, () => defs.Text = ""), apply)
            )
        );
        definitionSource.IsVisible = ClientSession != null;
        var currentDefinitions = CreateLabel(ClientSession?.Game.DefinitionSource ?? "", 12, Muted);
        currentDefinitions.IsVisible = !string.IsNullOrWhiteSpace(currentDefinitions.Text);
        ToolTip.SetTip(currentDefinitions, currentDefinitions.Text);
        entries.IsVisible = p.Clients.Count > 0;
        var clients = new ScrollViewer
        {
            Content = VerticalStack(
                CreateCard(
                    VerticalStack(
                        CreateLabel(UiText.Shell_GameClientsTab, 16, Accent),
                        entries,
                        GridWithColumns(
                            "*,Auto,Auto",
                            path,
                            CreateButton(
                                UiText.Common_Browse,
                                () =>
                                    RunOperation(async () =>
                                    {
                                        if (
                                            await OwnerWindow.ChooseFolder(
                                                UiText.Shell_ChooseGameDirectory
                                            ) is
                                            { } v
                                        )
                                            path.Text = v;
                                    })
                            ),
                            CreateButton(UiText.Shell_AddAndConnect, AddClient, true)
                        ),
                        CreateLabel(
                            ClientSession == null
                                ? UiText.Shell_NoClientConnected
                                : string.Format(
                                    UiText.Shell_ClientSummary,
                                    ClientSession.Language,
                                    (
                                        ClientSession.Partial ? UiText.Shell_PartialClient
                                        : ClientSession.TablesOnly ? UiText.Shell_EXDOnly
                                        : UiText.Shell_Connected
                                    ),
                                    ClientSession.Game.ReleaseWarnings.Count
                                ),
                            13,
                            Muted
                        ),
                        currentDefinitions
                    )
                ),
                CreateCard(
                    VerticalStack(CreateLabel(UiText.Workspace_Sidebar, 16, Accent), SidebarSettings())
                ),
                definitionSource,
                diagnostics
            ),
        };
        pathTools = new PathsPage(w, workspace: true);
        Updates = new GitPage(w, Sources());
        View = new TabControl
        {
            ItemsSource = new TabItem[]
            {
                new() { Header = UiText.Workspace_General, Content = clients },
                new() { Header = UiText.Workspace_Updates, Content = Updates.View },
                new() { Header = UiText.Review_Paths, Content = pathTools.View },
                new() { Header = UiText.Workspace_Editor, Content = DefinitionSettings(Field) },
            },
            SelectedIndex = gitData ? 1 : 0,
        };
    }

    Control SidebarSettings()
    {
        var preferences = OwnerWindow.Preferences;
        var review = new CheckBox
        {
            Content = UiText.Workspace_ShowReviewCenter,
            IsChecked = preferences.ShowReviewCenter,
        };
        var definitions = new CheckBox
        {
            Content = UiText.Workspace_ShowDefinitions,
            IsChecked = preferences.ShowDefinitions,
        };
        void SaveVisibility(object? sender, Avalonia.Interactivity.RoutedEventArgs args)
        {
            preferences.ShowReviewCenter = review.IsChecked == true;
            preferences.ShowDefinitions = definitions.IsChecked == true;
            OwnerWindow.RefreshSidebarVisibility();
            if (!preferences.TrySave())
                OwnerWindow.SetStatus(UiText.Definitions_SettingsFailed);
        }

        review.IsCheckedChanged += SaveVisibility;
        definitions.IsCheckedChanged += SaveVisibility;
        return HorizontalStack(review, definitions);
    }
}
