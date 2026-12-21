using System.Text.RegularExpressions;
using SaintCoinach.Schema.Layout;

namespace SaintCoinach.Schema.Model;

/// <summary>Shared flat compatibility names. EXDSchema collisions depend on physical offset order.</summary>
public static class ExportNames
{
    public static string? Legacy(FlatField? field) => LegacyKey(field?.Name);

    // Indices belong to the preceding segment, including nested member arrays.
    public static string? LegacyKey(string? name) =>
        name == null ? null : Regex.Replace(name, @"\.([^.\[]+)", "{$1}");

    public static IReadOnlyDictionary<int, string> ExdSchema(FlatSheet flat, SheetLayout layout)
    {
        var used = new HashSet<string>(StringComparer.Ordinal);
        var columns = new Dictionary<int, string>();
        foreach (var col in layout.OffsetOrder)
        {
            var original = flat[col]?.Name;
            var stem = original ?? $"Unknown_{col}";
            var name = stem;
            while (!used.Add(name))
                name += "_" + col;
            columns[col] = name;
        }
        return columns;
    }
}
