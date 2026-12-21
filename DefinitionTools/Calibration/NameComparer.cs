using System.Text.RegularExpressions;

namespace SaintCoinach.Schema.Calibration;

/// <summary>How two names for the same column differ.</summary>
public enum NameDifference
{
    /// <summary>Neither side names the column.</summary>
    BothUnnamed,

    /// <summary>Only the other side names it.</summary>
    MissingHere,

    /// <summary>Only this side names it.</summary>
    MissingThere,

    /// <summary>The other side calls it Unknown*.</summary>
    UnknownThere,

    /// <summary>This side calls it Unknown*.</summary>
    UnknownHere,
    Same,

    /// <summary>Equal once SC's "{...}" braces are dropped: Item{Receive} / ItemReceive.</summary>
    Brace,

    /// <summary>Array index written as a suffix on one side: Action[0] / Action0.</summary>
    IndexForm,

    /// <summary>Equal ignoring separators and case, with the same indices.</summary>
    IndexOrCase,

    /// <summary>Same indices in another order (Reward[3][1] / Reward[1][3]): array dimensions written outer-first vs inner-first.</summary>
    IndexOrder,

    /// <summary>Same name but different indices: PreviousQuest[1] / PreviousQuest[2]. Usually a shifted definition.</summary>
    IndexShifted,

    /// <summary>Same indices and leaf, different nesting: Script{Arg}[3] / QuestParams[3].ScriptArg.</summary>
    Restructured,

    /// <summary>Same indices, different nesting and different leaf.</summary>
    RestructuredRenamed,
    Renamed,
}

public static partial class NameComparer
{
    [GeneratedRegex(@"[Uu]nknown_?\d*(\[\d+\])*$")]
    private static partial Regex UnknownRegex();

    [GeneratedRegex(@"\[(\d+)\]")]
    private static partial Regex IndexRegex();

    [GeneratedRegex(@"[{}.<>%_]")]
    private static partial Regex SeparatorRegex();

    public static bool IsUnknown(string name) => UnknownRegex().IsMatch(name);

    public static NameDifference Classify(string? here, string? there)
    {
        if (string.IsNullOrEmpty(here) && string.IsNullOrEmpty(there))
            return NameDifference.BothUnnamed;
        if (string.IsNullOrEmpty(here))
            return NameDifference.MissingHere;
        if (string.IsNullOrEmpty(there))
            return NameDifference.MissingThere;
        if (here == there)
            return NameDifference.Same;
        // Unknown on one side only: the other side knows more. Both unknown: compare structure below.
        var unknownHere = IsUnknown(here[(here.LastIndexOf('.') + 1)..]);
        var unknownThere = IsUnknown(there[(there.LastIndexOf('.') + 1)..]);
        if (unknownThere && !unknownHere)
            return NameDifference.UnknownThere;
        if (unknownHere && !unknownThere)
            return NameDifference.UnknownHere;
        if (here.Replace("{", "").Replace("}", "") == there.Replace("{", "").Replace("}", ""))
            return NameDifference.Brace;
        if (IndexForm(here) == IndexForm(there))
            return NameDifference.IndexForm;
        if (Normalize(here) == Normalize(there))
            return CompareIndices(Indices(here), Indices(there));
        var hereIdx = Indices(here);
        if (hereIdx.Length > 0 && hereIdx.SequenceEqual(Indices(there)))
        {
            var leaf = IndexRegex().Replace(there[(there.LastIndexOf('.') + 1)..], "").ToLowerInvariant();
            var h = Normalize(here);
            var hereLeaf = IndexRegex().Replace(here[(here.LastIndexOf('.') + 1)..], "").ToLowerInvariant();
            var t = Normalize(there);
            if (
                h == leaf
                || h.EndsWith(leaf, StringComparison.Ordinal)
                || leaf.EndsWith(h, StringComparison.Ordinal)
                || t == hereLeaf
                || t.EndsWith(hereLeaf, StringComparison.Ordinal)
                || hereLeaf.EndsWith(t, StringComparison.Ordinal)
            )
                return NameDifference.Restructured;
            return NameDifference.RestructuredRenamed;
        }
        return NameDifference.Renamed;
    }

    /// <summary>Lower case, separators dropped, "[n]" written as "n": Action[0] and Action0 both give "action0".</summary>
    public static string IndexForm(string name) =>
        SeparatorRegex().Replace(IndexRegex().Replace(name, "$1"), "").ToLowerInvariant();

    public static string Normalize(string name) =>
        SeparatorRegex().Replace(IndexRegex().Replace(name, ""), "").ToLowerInvariant();

    private static NameDifference CompareIndices(string[] a, string[] b)
    {
        // A one-element array and a plain name are the same column: Name[0] / Name.
        bool AllZero(string[] x) => x.All(i => i == "0");
        if (a.SequenceEqual(b) || (a.Length == 0 && AllZero(b)) || (b.Length == 0 && AllZero(a)))
            return NameDifference.IndexOrCase;
        if (a.Length == b.Length && a.Order().SequenceEqual(b.Order()))
            return NameDifference.IndexOrder;
        return NameDifference.IndexShifted;
    }

    public static string[] Indices(string name) =>
        IndexRegex().Matches(name).Select(m => m.Groups[1].Value).ToArray();

    /// <summary>Name with every "[n]" replaced by "[*]", for grouping columns into patterns.</summary>
    public static string Pattern(string? name) => name == null ? "" : IndexRegex().Replace(name, "[*]");

    /// <summary>True when the difference is only in how the name is written, not what it says.</summary>
    public static bool IsCosmetic(NameDifference d) =>
        d
            is NameDifference.Same
                or NameDifference.Brace
                or NameDifference.IndexForm
                or NameDifference.IndexOrCase
                or NameDifference.IndexOrder;
}
