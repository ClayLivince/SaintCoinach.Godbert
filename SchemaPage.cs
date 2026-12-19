using SaintCoinach.Schema.Editor.Views;
using SaintCoinach.Schema.Editor.ViewModels;

namespace Godbert;

sealed class SchemaPage : Page
{
    readonly SchemaView editor = new();
    readonly ContentControl body = new();
    readonly Button migrate;
    readonly TextBlock result = Label("", 12, Muted);
    internal MainViewModel? Model { get; private set; }
    DateTime initial;
    string source = "";
    bool migrating;
    public string? ChangedSource => Model is { } vm && vm.KnownSheets.Count > 0 &&
        (source != vm.DefinitionsPath || initial != SchemaHost.LastEdit(vm.DefinitionsPath)) ? vm.DefinitionsPath : null;

    public SchemaPage(Shell w, string? sheet) : base(w)
    {
        migrate = Btn("Migrate to new copy", () => Run(Migrate), true);
        migrate.IsEnabled = false;
        ToolTip.SetTip(migrate, "Copy the current definitions and migrate changed sheets. Only this client will use the new folder.");
        var bar = Row(migrate, Btn("EXH changes", () =>
        {
            if (Model is not {} vm) return;
            vm.Filter = ""; vm.OnlyExh = !vm.OnlyExh;
        }), Btn("Diagnostics", () => W.Navigate(11)), Btn("Open data", () => W.Jump(Model?.SelectedSheetItem?.Name ?? "Item")));
        View = V("Auto,*", H("Auto,*", bar, result), body);
        Run(() => Load(sheet));
    }

    async Task Load(string? sheet)
    {
        var ct = Begin("Reading client headers and definitions…");
        var config = await SchemaHost.SettingsFor(S, W.Pref);
        ct.ThrowIfCancellationRequested();
        source = config.DefinitionsPath!;
        if (W.PreviousClient is {} previous && previous != W.Pref.Root && Directory.Exists(previous))
            config.OldDataPath = previous;
        else if (!File.Exists(config.OldDataPath) && !Directory.Exists(config.OldDataPath))
            config.OldDataPath = W.Pref.Clients.FirstOrDefault(p => p != W.Pref.Root && Directory.Exists(p));
        initial = SchemaHost.LastEdit(source);
        var vm = Model = new MainViewModel(config);
        editor.UseWorkspaceClient();
        editor.DataContext = vm;
        body.Content = editor;
        await editor.StartAsync(config);
        if (Lifetime.IsCancellationRequested) { vm.Dispose(); return; }
        if (sheet != null) vm.SelectedSheetItem = vm.Sheets.FirstOrDefault(s => s.Name == sheet);
        migrate.IsEnabled = vm.Sheets.Count > 0;
        var report = Path.Combine(source, "migration.tsv");
        if (File.Exists(report))
        {
            var rows = File.ReadLines(report).Skip(1).Select(s => s.Split('\t').ElementAtOrDefault(1)).ToArray();
            result.Text = $"{rows.Count(s => s == "Review")} migrated · {rows.Count(s => s == "New")} new · {rows.Count(s => s is not ("Review" or "New" or "Compatible"))} unresolved";
            ToolTip.SetTip(result, report);
        }
        W.Status(File.Exists(report) ? $"Review migrated fields before use. Report: {report}" :
            "Names marked ~ in Data are suggestions. Migrate to new copy preserves the source. Save writes to the folder shown above.");
        ToolTip.SetTip(migrate, $"Source: {source}\nCreate an independent folder under {Path.Combine(Settings.Folder, "Migrations")}. Only this client will switch.");
    }

    internal async Task Migrate()
    {
        if (Model is not {} vm || migrating || vm.IsBusy || vm.MigrateCommand.IsRunning) return;
        if (!vm.FinishNames() || vm.HasUnsavedChanges) { W.Status("Save or undo edits before creating a migration copy."); return; }
        var ct = Begin("Copying definitions…");
        var path = vm.DefinitionsPath;
        var client = W.Pref.Root;
        var old = vm.OldDataPath.Trim().Trim('"');
        var language = vm.SelectedLanguage;
        var progress = new Progress<string>(s => { if (!ct.IsCancellationRequested) W.Status(s); });
        migrating = true;
        View.IsEnabled = false;
        ClientMigration copy;
        try { copy = await Task.Run(() => ClientMigration.Create(client, path, old, language, ct, progress), ct); }
        finally { migrating = false; View.IsEnabled = true; }
        ct.ThrowIfCancellationRequested();
        await W.Connect(5, definitions: copy.Folder);
        if (W.Pref.Definitions == copy.Folder) W.Status($"Migrated {copy.Migrated}, {copy.Pending} unresolved, {copy.NewSheets} new. {copy.Folder}");
    }

    public Task<bool> CanLeave()
    {
        if (!migrating && Model is not { IsBusy: true } && Model?.MigrateCommand.IsRunning != true)
            return editor.ConfirmLeaveAsync();
        W.Status("Wait for the current operation or cancel migration first.");
        return Task.FromResult(false);
    }
    internal override Task<VersionKey?> VersionItem()=>Task.FromResult<VersionKey?>(
        Model?.SelectedSheetItem is {} item ? new("Sheets","EXH",item.Name) : null);
    public override void Dispose()
    {
        base.Dispose();
        editor.DataContext = null;
        Model?.Dispose();
    }
}
