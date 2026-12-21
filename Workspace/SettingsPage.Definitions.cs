using Godbert.Controls;
using Godbert.Definitions;
using Godbert.Definitions.Editor;
using Godbert.Desktop;

namespace Godbert.Workspace;

sealed partial class SettingsPage
{
    Control DefinitionSettings(Func<string, TextBox, bool, Control> field)
    {
        var preferences = OwnerWindow.Preferences;
        var previous = CreateTextBox(
            UiText.Definitions_SettingsAutoOld,
            preferences.Editor.OldDataPath ?? ""
        );
        var references = CreateTextBox("references.json", preferences.Editor.ReferencePath ?? "");
        var repository = CreateTextBox("EXDSchema", preferences.Editor.ExdPath ?? "");
        bool SaveOptions()
        {
            var original = preferences.Editor;
            preferences.Editor = new DefinitionOptions
            {
                OldDataPath = previous.Text?.Trim().Trim('"'),
                ReferencePath = references.Text?.Trim().Trim('"'),
                ExdPath = repository.Text?.Trim().Trim('"'),
            };
            if (!preferences.TrySave())
            {
                preferences.Editor = original;
                OwnerWindow.SetStatus(UiText.Definitions_SettingsFailed);
                return false;
            }
            OwnerWindow.SetStatus(UiText.Definitions_SettingsSaved);
            return true;
        }

        var check = CreateButton(
            UiText.Definitions_SettingsCheck,
            () =>
                RunOperation(async () =>
                {
                    if (SaveOptions())
                        await ReviewDefinitionUpdates();
                })
        );
        void UpdateAvailability() =>
            check.IsEnabled = OwnerWindow.Data != null && !string.IsNullOrWhiteSpace(repository.Text);
        repository.TextChanged += (_, _) => UpdateAvailability();
        UpdateAvailability();
        var sample = CreateButton(
            UiText.Definitions_SettingsSample,
            () =>
                RunOperation(async () =>
                {
                    if (await OwnerWindow.ChooseFile(UiText.Definitions_SettingsOldData) is string path)
                        previous.Text = path;
                })
        );
        sample.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Bottom;
        return new ScrollViewer
        {
            Content = VerticalStack(
                GridWithColumns("*,Auto", field(UiText.Definitions_SettingsOldData, previous, true), sample),
                field(UiText.Definitions_SettingsReferences, references, false),
                field(UiText.Definitions_SettingsExd, repository, true),
                HorizontalStack(
                    CreateButton(UiText.Definitions_SettingsApply, () => SaveOptions(), true),
                    check
                )
            ),
        };
    }

    async Task ReviewDefinitionUpdates()
    {
        var cancellation = BeginOperation(UiText.Definitions_ReadingClientHeaders);
        var config = await SchemaHost.SettingsFor(ClientSession, OwnerWindow.Preferences);
        cancellation.ThrowIfCancellationRequested();
        using var model = new MainViewModel(config);
        await model.LoadCommand.ExecuteAsync(null);
        cancellation.ThrowIfCancellationRequested();
        if (model.KnownSheets.Count == 0)
        {
            OwnerWindow.SetStatus(model.Status);
            return;
        }
        await model.CheckUpdatesCommand.ExecuteAsync(null);
        cancellation.ThrowIfCancellationRequested();
        OwnerWindow.SetStatus(model.UpdateStatus);
        if (model.Updates.Count == 0)
            return;

        var sheets = new ComboBox { MinWidth = 300 };
        var preview = CreateOutputBox();
        preview.Height = 260;
        var status = CreateLabel(model.UpdateStatus);
        var review = CreateButton(
            UiText.Definitions_SettingsReview,
            () => model.ReviewNamesCommand.Execute(null)
        );
        var keep = CreateButton(UiText.Definitions_SettingsKeep, () => model.KeepOursCommand.Execute(null));
        var save = CreateButton(
            UiText.Definitions_SettingsSaveAll,
            () => model.SaveAllCommand.Execute(null),
            true
        );
        var close = new Button();
        var dialog = Dialogs.Frame(
            "EXDSchema",
            VerticalStack(status, sheets, preview, HorizontalStack(review, keep, save, close)),
            720
        );
        bool explicitClose = false;
        close.Click += (_, _) =>
        {
            explicitClose = true;
            dialog.Close();
        };
        dialog.Closing += (_, args) => args.Cancel = model.HasUnsavedChanges && !explicitClose;
        void Refresh()
        {
            preview.Text = model.Preview;
            review.IsEnabled = keep.IsEnabled =
                model.SelectedUpdate is { Warning: null } update && model.Sheet?.Title == update.Sheet;
            save.IsEnabled = model.HasUnsavedChanges;
            close.Content = model.HasUnsavedChanges
                ? UiText.Definitions_SettingsDiscard
                : UiText.Definitions_SettingsClose;
        }
        void ShowSheets()
        {
            sheets.ItemsSource = model.Updates.Select(update => update.Sheet).ToArray();
            sheets.SelectedIndex = model.Updates.Count > 0 ? 0 : -1;
        }
        sheets.SelectionChanged += (_, _) =>
            model.SelectedUpdate = model.Updates.FirstOrDefault(update =>
                update.Sheet == sheets.SelectedItem as string
            );
        model.PropertyChanged += (_, args) =>
        {
            switch (args.PropertyName)
            {
                case nameof(model.Updates):
                    ShowSheets();
                    break;
                case nameof(model.UpdateStatus):
                    status.Text = model.UpdateStatus;
                    break;
                case nameof(model.Status):
                    status.Text = model.Status;
                    break;
                case nameof(model.EditError):
                    if (model.HasEditError)
                        status.Text = model.EditError;
                    break;
            }
            Refresh();
        };
        ShowSheets();
        Refresh();
        var initial = SchemaHost.LastEdit(config.DefinitionsPath);
        await dialog.ShowDialog(OwnerWindow);
        if (!cancellation.IsCancellationRequested && initial != SchemaHost.LastEdit(config.DefinitionsPath))
            await OwnerWindow.Connect(PageId.Workspace, definitions: config.DefinitionsPath);
    }
}
