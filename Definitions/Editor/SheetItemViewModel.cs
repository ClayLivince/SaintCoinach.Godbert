using CommunityToolkit.Mvvm.ComponentModel;
using SaintCoinach.Schema.Editing;

namespace Godbert.Definitions.Editor;

/// <summary>One entry of the sheet list, with the counts shown as badges.</summary>
public sealed partial class SheetItemViewModel : ObservableObject
{
    public SheetItemViewModel(SheetAnalysis analysis)
    {
        Name = analysis.Layout.Name;
        ColumnCount = analysis.Layout.Columns.Count;
        Update(analysis, false);
    }

    public string Name { get; }
    public int ColumnCount { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Badges), nameof(HasProblems), nameof(NeedsAttention))]
    private bool _hasVersion;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Badges), nameof(HasProblems), nameof(NeedsAttention))]
    private int _issueCount;

    /// <summary>Columns per alias source whose name needs a human decision.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Badges), nameof(NeedsAttention))]
    private IReadOnlyList<(string Source, int Count)> _attentionCounts = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DisplayName))]
    private bool _isDirty;

    /// <summary>Name with a "*" while there are unsaved changes.</summary>
    public string DisplayName => IsDirty ? Name + " *" : Name;

    public bool NeedsAttention =>
        !HasVersion || IssueCount > 0 || ReviewCount > 0 || AttentionCounts.Count > 0;

    /// <summary>Notes left by migration that nobody has marked reviewed yet.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Badges), nameof(NeedsAttention))]
    private int _reviewCount;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Badges))]
    private int _unknownCount;

    public int PlaceholderFields { get; private set; }
    public int PlaceholderObjects { get; private set; }

    internal static bool Placeholder(string? name, string stem) =>
        name != null
        && System.Text.RegularExpressions.Regex.IsMatch(
            name,
            "^" + stem + @"(?:_?\d+)*$",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase
                | System.Text.RegularExpressions.RegexOptions.CultureInvariant
        );

    private static int CountObjects(IEnumerable<SaintCoinach.Schema.Model.GroupDefinition> groups) =>
        groups.Sum(g => (Placeholder(g.Name, "Object") ? 1 : 0) + CountObjects(g.Groups));

    public bool NewSheet { get; private set; }
    public bool HeaderChanged { get; private set; }
    public bool HasProblems => !HasVersion || IssueCount > 0;

    /// <summary>Short status line under the name: "no version", "2 issues", "legacy 12" ...</summary>
    public string Badges
    {
        get
        {
            var parts = new List<string> { $"{ColumnCount} cols" };
            if (HeaderChanged)
                parts.Add(NewSheet ? "NEW" : "EXH changed");
            if (!HasVersion)
                parts.Add("no version");
            if (HasVersion && IssueCount > 0)
                parts.Add($"{IssueCount} issues");
            if (ReviewCount > 0)
                parts.Add($"review {ReviewCount}");
            if (UnknownCount > 0)
                parts.Add($"marked {UnknownCount}");
            if (PlaceholderFields > 0)
                parts.Add($"Unknown {PlaceholderFields}");
            if (PlaceholderObjects > 0)
                parts.Add($"Object {PlaceholderObjects}");
            parts.AddRange(AttentionCounts.Select(a => $"{a.Source} {a.Count}"));
            return string.Join(" · ", parts);
        }
    }

    public void Update(SheetAnalysis analysis, bool dirty)
    {
        NewSheet = analysis.Definition == null;
        HeaderChanged = analysis.Comparison != null;
        HasVersion = analysis.Version != null;
        IssueCount = analysis.Issues.Count;
        ReviewCount = analysis.Version?.Review.Count ?? 0;
        PlaceholderFields = analysis.Version?.Fields.Count(f => Placeholder(f.Name, "Unknown")) ?? 0;
        PlaceholderObjects = CountObjects(analysis.Version?.Groups ?? []);
        OnPropertyChanged(nameof(Badges));
        UnknownCount = analysis.Layout.Columns.Count(c =>
            analysis.Aliases.Keys.Any(s => analysis.IsUnknown(s, c.Index))
        );
        AttentionCounts = analysis
            .Differences.Keys.Select(s => (Source: s, Count: analysis.AttentionCount(s)))
            .Where(x => x.Count > 0)
            .ToArray();
        IsDirty = dirty;
    }
}
