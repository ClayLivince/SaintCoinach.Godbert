using Godbert.Workspace;

namespace Godbert.Reviews;

sealed partial class ReviewCenter
{
    Control GitHubSettings(Expander github)
    {
        var p = OwnerWindow.Preferences;
        var fields = new Dictionary<string, TextBox>();
        var clear = new Dictionary<string, CheckBox>();
        Control Secret(string name, string role)
        {
            var box = fields[role] = CreateTextBox(UiText.Workspace_OptionalToken);
            box.PasswordChar = '●';
            var forget = clear[role] = new CheckBox { Content = UiText.Common_Remove };
            return GridWithColumns("175,*,Auto", CreateLabel(name, 14), box, forget);
        }
        var access = CreateLabel("", 13, Accent);
        var definitions = CreateTextBox(UiText.Workspace_OwnerRepository, p.Catalog.Repository);
        var paths = CreateTextBox(UiText.Workspace_OwnerRepository, p.Paths?.Repository);
        var connections = new ScrollViewer
        {
            Content = CreateCard(
                VerticalStack(
                    CreateLabel(UiText.Workspace_GITHUB, 13, Accent),
                    GridWithColumns("175,*", CreateLabel(UiText.Common_Definitions), definitions),
                    Secret(UiText.Workspace_DefinitionsToken, AccessKeys.Definitions),
                    GridWithColumns("175,*", CreateLabel(UiText.Workspace_PublicData), paths),
                    Secret(UiText.Workspace_PathsToken, AccessKeys.Paths),
                    CreateLabel(UiText.Workspace_StoredWithYourWindowsAccount, 13, Muted),
                    HorizontalStack(
                        CreateButton(
                            UiText.Workspace_SaveConnections,
                            () =>
                                RunOperation(() =>
                                {
                                    SaveKeys();
                                    return Task.CompletedTask;
                                }),
                            true
                        ),
                        access
                    )
                )
            ),
        };
        UpdateHints();
        return connections;

        void UpdateHints()
        {
            foreach (var (role, box) in fields)
            {
                box.PlaceholderText = p.Access.HasKey(role)
                    ? UiText.Workspace_SavedEnterToReplace
                    : UiText.Workspace_OptionalToken;
            }
        }
        void SaveKeys()
        {
            var keys = new AccessKeys { Protected = new(p.Access.Protected) };
            foreach (var (role, box) in fields)
            {
                var value = box.Text?.Trim() ?? "";
                if (clear[role].IsChecked == true || value != "")
                    keys.Store(role, clear[role].IsChecked == true ? "" : value);
            }
            var oldKeys = p.Access;
            var oldDefinitions = p.Catalog.Repository;
            var oldPaths = p.Paths?.Repository ?? "";
            p.Access = keys;
            p.Catalog.Repository = definitions.Text?.Trim() ?? "";
            (p.Paths ??= new()).Repository = paths.Text?.Trim() ?? "";
            if (!p.TrySave())
            {
                p.Access = oldKeys;
                p.Catalog.Repository = oldDefinitions;
                p.Paths.Repository = oldPaths;
                access.Text = UiText.Definitions_SettingsFailed;
                return;
            }
            github.Header = string.Format(UiText.Review_GitHub, p.Catalog.Repository);
            OwnerWindow.ResetIdle();
            foreach (var box in fields.Values)
                box.Text = "";
            foreach (var box in clear.Values)
                box.IsChecked = false;
            UpdateHints();
            access.Text = UiText.Workspace_Saved;
        }
    }
}
