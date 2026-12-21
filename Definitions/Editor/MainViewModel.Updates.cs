using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SaintCoinach.Schema.Editing;
using SaintCoinach.Schema.Model;

namespace Godbert.Definitions.Editor;

public sealed partial class MainViewModel
{
    [ObservableProperty]
    private string _exdPath;

    [ObservableProperty]
    private string _updateStatus = "Enter a local EXDSchema repository to enable checks on load.";

    [ObservableProperty]
    private List<ExdUpdate> _updates = [];

    [ObservableProperty]
    private ExdUpdate? _selectedUpdate;

    [ObservableProperty]
    private string _preview = "";
    private int _checkId;

    partial void OnSelectedUpdateChanged(ExdUpdate? value)
    {
        Preview = "";
        if (value == null || _workspace == null)
            return;
        OnlyUnknown = false;
        OnlyNeedingAttention = false;
        Filter = value.Sheet;
        SelectedSheetItem = Sheets.FirstOrDefault(s => s.Name == value.Sheet);
        var ours = _workspace.Analyze(value.Sheet).Ours;
        var lines = new List<string> { $"{value.Sheet}   {value.Base[..8]} → {value.Revision[..8]}" };
        if (value.Warning != null)
            lines.Add(value.Warning);
        else
        {
            lines.AddRange(value.Changes);
            foreach (var (col, field) in value.Incoming!.Fields.OrderBy(p => p.Key))
            {
                if (field.Name == value.Previous?[col]?.Name)
                    continue;
                var local = ours?[col]?.Name;
                var state =
                    local == field.Name ? "same"
                    : local == value.Previous?[col]?.Name ? "incoming"
                    : "diverged";
                lines.Add($"#{col} local: {local ?? "—"} ({state})");
            }
            lines.Add(
                "Both actions acknowledge this sheet's metadata and preserve local fields, converters and groups."
            );
            lines.Add(
                "Review names leaves new differences open. Keep ours marks changed names reviewed. Save to persist."
            );
        }
        Preview = string.Join(Environment.NewLine, lines);
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task CheckUpdatesAsync()
    {
        var ws = _workspace;
        if (ws == null)
        {
            UpdateStatus = "Load definitions first.";
            return;
        }
        var id = ++_checkId;
        var path = ExdPath.Trim().Trim('"');
        Updates = [];
        SelectedUpdate = null;
        if (path.Length == 0)
        {
            UpdateStatus = "Checks disabled.";
            return;
        }
        UpdateStatus = "Checking latest…";
        try
        {
            var sheets = ws
                .SheetNames.Select(n => ws.Layouts.Sheets[n])
                .Select(l => (l, ws.Definitions.GetValueOrDefault(l.Name)?.FindVersion(l.Fingerprint)))
                .Where(p => p.Item2 != null)
                .Select(p => (p.l, p.Item2!.ExdRevision ?? ExdUpdates.Initial))
                .ToList();
            var result = await Task.Run(() => ExdUpdates.Check(path, sheets));
            if (id != _checkId || ws != _workspace)
                return;
            UpdateStatus = result.Status;
            Updates = result.Updates;
        }
        catch (Exception e)
        {
            if (id == _checkId && ws == _workspace)
                UpdateStatus = e.Message;
        }
    }

    [RelayCommand]
    private void ReviewNames() => ImportUpdate(false);

    [RelayCommand]
    private void KeepOurs() => ImportUpdate(true);

    private void ImportUpdate(bool keep)
    {
        var update = SelectedUpdate;
        if (update == null || Sheet?.Title != update.Sheet || IsBusy)
        {
            Status = "Select an update and wait for its sheet to load.";
            return;
        }
        if (!Edit("EXDSchema", v => update.Import(v, keep), keepAliases: true))
            return;
        SelectedUpdate = null;
        Updates = Updates.Where(u => u != update).ToList();
        UpdateStatus = $"{Updates.Count} remaining · Save to persist · Check again after undo";
    }
}
