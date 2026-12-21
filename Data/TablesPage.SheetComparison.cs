using Godbert.Versions;
using Godbert.Workspace;
using SaintCoinach.Schema.Layout;
using SaintCoinach.Schema.Migration;

namespace Godbert.Data;

sealed partial class TablesPage
{
    static readonly IBrush Added = ColorOf("#2446CA85"),
        NewField = ColorOf("#47FFDB62"),
        BrokenField = ColorOf("#59FF7979");

    enum Change
    {
        Added,
        Incompatible,
    }

    Dictionary<int, Change> changes = new();
    readonly Dictionary<string, Dictionary<string, SheetLayout>> legacy = new();

    SheetLayout? PreviousLayout(Snapshot baseline, string name, string[] clients, CancellationToken token)
    {
        if (VersionStore.ReadLayout(baseline, name) is { } layout)
            return layout;
        if (baseline.Shared || !Enum.TryParse<Language>(baseline.Info.Language, out var language))
            return null;
        lock (legacy)
        {
            if (legacy.TryGetValue(baseline.Info.Stamp, out var found))
                return found.GetValueOrDefault(name);
            var result = new Dictionary<string, SheetLayout>();
            foreach (
                var path in clients.Where(p =>
                    string.Equals(
                        Path.GetFileName(Path.TrimEndingDirectorySeparator(p)),
                        baseline.Info.Client,
                        StringComparison.OrdinalIgnoreCase
                    )
                )
            )
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    using var client = new Session(path, "", language);
                    if (!VersionStore.Matches(client, baseline.Info))
                        continue;
                    foreach (var key in client.Excel.InstalledSheets)
                    {
                        token.ThrowIfCancellationRequested();
                        try
                        {
                            result[key] = VersionStore.Layout(client, key);
                        }
                        catch (Exception ex)
                            when (ex is not (OperationCanceledException or OutOfMemoryException))
                        {
                            Settings.Log(ex.Message);
                        }
                    }
                    break;
                }
                catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException))
                {
                    Settings.Log(ex.Message);
                }
            }
            legacy[baseline.Info.Stamp] = result;
            return result.GetValueOrDefault(name);
        }
    }

    Dictionary<int, Change> CompareColumns(
        Snapshot baseline,
        Sheet model,
        string[] clients,
        CancellationToken token
    )
    {
        var result = new Dictionary<int, Change>();
        try
        {
            var old = PreviousLayout(baseline, model.Name, clients, token);
            if (old == null)
                return result;
            var now = VersionStore.Layout(ClientSession, model.Name);
            if (old.Fingerprint == now.Fingerprint || old.IsSubrow != now.IsSubrow)
                return result;
            var map = ColumnAligner.Align(old, now).OldOf(now.Columns.Count);
            for (int i = 0; i < map.Length; )
            {
                if (map[i] >= 0)
                {
                    if (old.Columns[map[i]].Type != now.Columns[i].Type)
                        result[i] = Change.Incompatible;
                    i++;
                    continue;
                }
                // Equal gaps between two aligned fields are replacements, not insertions.
                int first = i;
                while (i < map.Length && map[i] < 0)
                    i++;
                int from = first == 0 ? 0 : map[first - 1] + 1;
                int end = i == map.Length ? old.Columns.Count : map[i];
                for (int j = first; j < i; j++)
                {
                    if (end - from != i - first)
                        result[j] = Change.Added;
                    else if (old.Columns[from + j - first].Type != now.Columns[j].Type)
                        result[j] = Change.Incompatible;
                }
            }
        }
        catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException))
        {
            Settings.Log(ex.Message);
        }
        return result;
    }

    internal int[] AddedColumns => changes.Where(p => p.Value == Change.Added).Select(p => p.Key).ToArray();

    bool NewRow(GridRow row) => oldRows != null && !oldRows.Contains(row.Key.ToString());

    IBrush Tint(Field? field) =>
        field != null && changes.TryGetValue(field.Column, out var change)
            ? change == Change.Added
                ? NewField
                : BrokenField
            : Brushes.Transparent;

    HashSet<int>? chosen;
    readonly Button choose = new();

    async Task ApplyColumns(Sheet model, HashSet<int> picked)
    {
        var position = CaptureView();
        chosen = picked.Count == model.Fields.Length ? null : picked;
        SaveLayout();
        if (string.IsNullOrWhiteSpace(position.Query))
        {
            filtered = VisibleFields(model);
            rows = Restrict(model.Name, model.Keys);
            await Show(-1, position with { Area = null, Value = "", Current = 0 });
        }
        else
            await Search();
    }
}
