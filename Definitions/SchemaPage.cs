using Godbert.Controls;
using Godbert.Definitions.Editor;
using Godbert.Desktop;
using Godbert.Versions;
using Godbert.Workspace;

namespace Godbert.Definitions;

sealed class SchemaPage : PageBase
{
    readonly DefinitionEditor editor = new();

    readonly Button migrate;
    readonly StackPanel actions;
    internal MainViewModel? Model { get; private set; }
    DateTime initial;
    string source = "";
    bool migrating;
    public string? ChangedSource =>
        Model is { } vm
        && vm.KnownSheets.Count > 0
        && (source != vm.DefinitionsPath || initial != SchemaHost.LastEdit(vm.DefinitionsPath))
            ? vm.DefinitionsPath
            : null;

    public SchemaPage(Shell w, string? sheet)
        : base(w)
    {
        migrate = CreateButton(UiText.Definitions_MigrateToNewCopy, () => RunOperation(Migrate), true);
        migrate.IsEnabled = false;
        ToolTip.SetTip(migrate, UiText.Definitions_MigrationHint);
        actions = HorizontalStack(
            migrate,
            CreateButton(UiText.Definitions_Diagnostics, () => OwnerWindow.Navigate(PageId.Diagnostics))
        );
        w.PageTools.Content = actions;
        View = editor;
        RunOperation(() => Load(sheet));
    }

    async Task Load(string? sheet)
    {
        var ct = BeginOperation(UiText.Definitions_ReadingClientHeaders);
        var config = await SchemaHost.SettingsFor(ClientSession, OwnerWindow.Preferences);
        ct.ThrowIfCancellationRequested();
        source = config.DefinitionsPath!;
        if (
            string.IsNullOrWhiteSpace(config.OldDataPath)
            && OwnerWindow.PreviousClient is { } previous
            && previous != OwnerWindow.Preferences.Root
            && Directory.Exists(previous)
        )
            config.OldDataPath = previous;
        else if (string.IsNullOrWhiteSpace(config.OldDataPath))
            config.OldDataPath = OwnerWindow.Preferences.Clients.FirstOrDefault(p =>
                p != OwnerWindow.Preferences.Root && Directory.Exists(p)
            );
        initial = SchemaHost.LastEdit(source);
        var vm = Model = new MainViewModel(config);
        vm.PropertyChanged += StatusChanged;
        editor.DataContext = vm;
        await vm.LoadCommand.ExecuteAsync(null);
        if (Lifetime.IsCancellationRequested)
        {
            vm.Dispose();
            return;
        }
        vm.SelectedSheetItem =
            vm.Sheets.FirstOrDefault(item => item.Name == (sheet ?? "Item")) ?? vm.Sheets.FirstOrDefault();
        migrate.IsEnabled = vm.Sheets.Count > 0;
        var report = Path.Combine(source, "migration.tsv");
        if (File.Exists(report))
        {
            var rows = File.ReadLines(report)
                .Skip(1)
                .Select(s => s.Split('\t').ElementAtOrDefault(1))
                .ToArray();
            var summary = string.Format(
                UiText.Definitions_MigratedNewUnresolved,
                rows.Count(s => s == "Review"),
                rows.Count(s => s == "New"),
                rows.Count(s => s is not ("Review" or "New" or "Compatible"))
            );
            OwnerWindow.SetStatus(summary + "   " + report);
        }
        else
            OwnerWindow.SetStatus(vm.Status);
        ToolTip.SetTip(
            migrate,
            string.Format(
                UiText.Definitions_MigrationDestinationHint,
                source,
                Path.Combine(Settings.Folder, "Migrations")
            )
        );
    }

    void StatusChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
    {
        if (
            !migrating
            && args.PropertyName == nameof(MainViewModel.Status)
            && Model != null
            && !Lifetime.IsCancellationRequested
        )
            OwnerWindow.SetStatus(Model.Status);
    }

    internal async Task Migrate()
    {
        if (Model is not { } vm || migrating || vm.IsBusy || vm.MigrateCommand.IsRunning)
            return;
        if (!vm.FinishNames() || vm.HasUnsavedChanges)
        {
            OwnerWindow.SetStatus(UiText.Definitions_SaveOrUndoEditsBeforeCreatingA);
            return;
        }
        var ct = BeginOperation(UiText.Definitions_CopyingDefinitions);
        var path = vm.DefinitionsPath;
        var client = OwnerWindow.Preferences.Root;
        var old = vm.OldDataPath.Trim().Trim('"');
        var language = vm.SelectedLanguage;
        var progress = new Progress<string>(s =>
        {
            if (!ct.IsCancellationRequested)
                OwnerWindow.SetStatus(s);
        });
        migrating = true;
        actions.IsEnabled = View.IsEnabled = false;
        ClientMigration copy;
        try
        {
            copy = await Task.Run(
                () => ClientMigration.Create(client, path, old, language, ct, progress),
                ct
            );
        }
        finally
        {
            migrating = false;
            actions.IsEnabled = View.IsEnabled = true;
        }
        ct.ThrowIfCancellationRequested();
        await OwnerWindow.Connect(PageId.Definitions, definitions: copy.Folder);
        if (OwnerWindow.Preferences.Definitions == copy.Folder)
            OwnerWindow.SetStatus(
                string.Format(
                    UiText.Definitions_MigratedUnresolvedNew,
                    copy.Migrated,
                    copy.Pending,
                    copy.NewSheets,
                    copy.Folder
                )
            );
    }

    public Task<bool> CanLeave()
    {
        if (!migrating && Model is not { IsBusy: true } && Model?.MigrateCommand.IsRunning != true)
            return editor.ConfirmLeaveAsync();
        OwnerWindow.SetStatus(UiText.Definitions_MigrationInProgress);
        return Task.FromResult(false);
    }

    internal override Task<VersionKey?> VersionItem() =>
        Task.FromResult<VersionKey?>(
            Model?.SelectedSheetItem is { } item ? new(VersionKind.Sheets, "EXH", item.Name) : null
        );

    public override void Dispose()
    {
        base.Dispose();
        editor.DataContext = null;
        if (Model != null)
            Model.PropertyChanged -= StatusChanged;
        Model?.Dispose();
    }
}
