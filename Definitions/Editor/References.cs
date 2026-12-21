using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using SaintCoinach.Schema.Editing;
using SaintCoinach.Schema.Model;

namespace Godbert.Definitions.Editor;

public sealed record CodeReference(
    string Project,
    string Sheet,
    int? Column,
    string Key,
    string Converter,
    string Source,
    string Member,
    string Mode,
    string Call,
    string Signature,
    string Flags
);

public sealed partial class MainViewModel
{
    private Dictionary<string, CodeReference[]> _references = [];

    [ObservableProperty]
    private string _referenceStatus = "Open reference index…";

    private void LoadReferences(string path)
    {
        try
        {
            var entries = JsonSerializer.Deserialize<CodeReference[]>(File.ReadAllText(path));
            if (
                entries == null
                || entries.Length == 0
                || entries.Any(e =>
                    e == null
                    || e.Sheet == null
                    || e.Source == null
                    || e.Project == null
                    || e.Key == null
                    || e.Mode == null
                )
            )
                throw new InvalidDataException("Expected a references.json index.");
            _references = entries.Distinct().GroupBy(e => e.Sheet).ToDictionary(g => g.Key, g => g.ToArray());
            if (Sheet != null)
                Sheet.SetReferences(_references.GetValueOrDefault(Sheet.Title) ?? []);
            ReferenceStatus =
                $"References · {entries.Length} entries · {File.GetLastWriteTime(path):MM-dd HH:mm}";
        }
        catch (Exception e)
            when (e is IOException or JsonException or UnauthorizedAccessException or ArgumentException)
        {
            ReferenceStatus = "Index failed · choose again";
            Status = e.Message;
        }
    }
}

public sealed partial class SheetViewModel
{
    private CodeReference[] _references = [];
    public bool HasReferences => _references.Length > 0;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasReferences))]
    private string _referenceSummary = "";

    public void SetReferences(CodeReference[] entries)
    {
        _references = entries;
        RefreshReferences();
        UpdateDetails();
    }

    private void RefreshReferences()
    {
        var byColumn = new Dictionary<int, List<DetailLine>>();
        var unresolved = new List<DetailLine>();
        var names = Analysis
            .Ours?.Fields.Values.Where(f => f.Name != null)
            .ToLookup(f => f.Name!, f => f.Column);
        foreach (var entry in _references)
        {
            var targets = entry.Mode == "dynamic" ? Array.Empty<int>() : names?[entry.Key].ToArray() ?? [];
            var valid = entry.Column is int c && c >= 0 && c < Rows.Count;
            var match = valid ? Analysis.Ours?[entry.Column!.Value] : null;
            var status =
                !valid ? "Unverified"
                : targets.Length == 0 ? "Missing key"
                : targets.Length != 1 || targets[0] != entry.Column ? "Check layout"
                : match?.Converter.ToString() != entry.Converter ? "Converter changed"
                : ExportNames.Legacy(match) != entry.Key ? "Legacy export differs"
                : "Same key";
            var label = $"{entry.Project} · {status} · {entry.Key}";
            var detail = new DetailLine(
                label,
                $"{entry.Source} · {entry.Member}\n{entry.Signature}\n{entry.Call}\n{entry.Mode} · {entry.Flags}\n"
                    + $"Old #{entry.Column?.ToString() ?? "?"} → now {string.Join(", ", targets.Select(n => "#" + n))}\n"
                    + $"Converter: {entry.Converter} → {match?.Converter}"
            );
            if (!valid)
                unresolved.Add(detail);
            foreach (var col in targets.Concat(valid ? new[] { entry.Column!.Value } : []).Distinct())
            {
                if (!byColumn.TryGetValue(col, out var list))
                    byColumn[col] = list = [];
                list.Add(detail);
            }
        }
        foreach (var row in Rows)
        {
            row.References = byColumn.GetValueOrDefault(row.Index) ?? [];
            var groups = row
                .References.GroupBy(x => x.Label.Split(' ')[0])
                .Select(g => $"{g.Key} {g.Count()}");
            row.ReferenceBadge =
                (row.References.Any(x => !x.Label.Contains("· Same key ·")) ? "⚠ " : "")
                + string.Join(" · ", groups);
        }
        Unresolved = unresolved;
        ReferenceSummary =
            _references.Length == 0
                ? "No indexed calls for this sheet."
                : $"{_references.Length} indexed · {Rows.Count(r => r.ReferenceBadge.StartsWith("⚠"))} columns to check · {unresolved.Count} unverified";
    }

    public IReadOnlyList<DetailLine> Unresolved { get; private set; } = [];
}
