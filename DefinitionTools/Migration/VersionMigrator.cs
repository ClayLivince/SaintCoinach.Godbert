using System.Globalization;
using SaintCoinach.Schema.Formats.V2;
using SaintCoinach.Schema.GameData;
using SaintCoinach.Schema.Layout;
using SaintCoinach.Schema.Model;

namespace SaintCoinach.Schema.Migration;

public sealed class MigrationResult
{
    public required SheetVersion Version { get; init; }
    public required ColumnMapping Mapping { get; init; }
    public required uint FromFingerprint { get; init; }
    public int FieldsKept { get; init; }
    public int FieldsSplit { get; init; }
    public int FieldsShrunk { get; init; }
    public int FieldsRemoved { get; init; }
    public int NewColumnsUnnamed { get; init; }
}

/// <summary>
/// Builds the version of a definition for a new layout from the version for an old one: every
/// field follows its columns to where the alignment put them. What a person should look at is
/// written into <see cref="SheetVersion.Review"/>.
/// </summary>
public static class VersionMigrator
{
    /// <summary>Confidence below which a field's match is listed for review.</summary>
    public const double ReviewBelow = 0.6;

    public static MigrationResult Migrate(
        string sheet,
        SheetVersion oldVersion,
        SheetLayout oldLayout,
        SheetLayout newLayout,
        ColumnMapping mapping
    )
    {
        var source = Clone(sheet, oldVersion);
        var notes = new List<string>();
        var map = mapping.NewOf;
        var version = new SheetVersion
        {
            Fingerprints = [newLayout.Fingerprint],
            DefaultColumn = source.DefaultColumn,
            AliasSources = source.AliasSources,
            Groups = source.Groups,
        };
        foreach (var (src, columns) in source.ColumnAliases)
        {
            var moved = new SortedDictionary<int, string>();
            foreach (var (column, name) in columns)
                if (column < map.Length && map[column] >= 0)
                    moved[map[column]] = name;
            if (moved.Count > 0)
                version.ColumnAliases[src] = moved;
        }

        int kept = 0,
            split = 0,
            shrunk = 0,
            removed = 0;
        var renamedDefault = (FieldDefinition?)null;
        foreach (var field in source.Fields)
        {
            var elements = field.Elements().ToList();
            var targets = elements.Select(e => e.Column < map.Length ? map[e.Column] : -1).ToArray();
            var confidence = elements.Select(e => mapping.Confidence(e.Column)).ToArray();
            var mappedCount = targets.Count(t => t >= 0);

            if (mappedCount == 0)
            {
                removed++;
                notes.Add(
                    $"Removed '{field.Name}': column {Columns(elements.Select(e => e.Column))} has no counterpart in the new layout."
                );
                continue;
            }

            if (mappedCount == elements.Count && FitRepeat(field, targets) is { } fitted)
            {
                version.Fields.Add(fitted);
                kept++;
            }
            else if (
                field.Repeat.Count == 1
                && targets.TakeWhile(t => t >= 0).Count() is var prefix and > 0
                && targets.Skip(prefix).All(t => t < 0)
                && FitRepeat(Shrunk(field, prefix), targets[..prefix]) is { } shorter
            )
            {
                version.Fields.Add(shorter);
                shrunk++;
                notes.Add(
                    $"'{field.Name}' shortened from {elements.Count} to {prefix} elements: the others have no counterpart."
                );
            }
            else
            {
                split++;
                for (var k = 0; k < elements.Count; k++)
                {
                    if (targets[k] < 0)
                        continue;
                    var name =
                        field.Repeat.Count == 0
                            ? field.Name
                            : field.Name
                                + string.Join(
                                    '_',
                                    elements[k].Index.Select(i => i.ToString(CultureInfo.InvariantCulture))
                                );
                    var single = new FieldDefinition
                    {
                        Column = targets[k],
                        Name = name,
                        Group = Editing.DefinitionEdits.OutsideArrays(source, field.Group),
                        Converter = field.Converter,
                        Comment = field.Comment,
                    };
                    foreach (var (src, alias) in field.Aliases)
                        single.Aliases[src] =
                            alias.IsUnnamed || alias.NameAt(k, elements[k].Index) is not { } a
                                ? AliasNames.Unnamed
                                : new AliasNames { Template = a };
                    version.Fields.Add(single);
                    if (source.DefaultColumn == source.FlatName(field, elements[k].Index))
                        renamedDefault = single;
                }
                notes.Add(
                    field.Repeat.Count == 0
                        ? $"'{field.Name}' kept."
                        : $"'{field.Name}' split into single fields: its columns no longer form a regular repeat ({mappedCount} of {elements.Count} elements kept)."
                );
            }

            // weak or out-of-order matches
            var weak = Enumerable
                .Range(0, elements.Count)
                .Where(k => targets[k] >= 0 && confidence[k] < ReviewBelow)
                .ToList();
            if (weak.Count > 0)
            {
                var k = weak[0];
                var a = mapping.Agreement[elements[k].Column];
                var alt = mapping.Alternative[elements[k].Column];
                var why =
                    a == null ? "matched by type only (no data)"
                    : alt >= 0
                        ? $"new column {alt} fits the data as well ({a:P0} of rows agree); it may be that one"
                    : mapping.Information[elements[k].Column] < 0.05
                        ? $"values are almost constant, {a:P0} of rows agree"
                    : $"{a:P0} of sampled rows agree";
                notes.Add(
                    $"Check '{field.Name}' (column {elements[k].Column} → {targets[k]}{(weak.Count > 1 ? $", {weak.Count} elements" : "")}): {why}."
                );
            }
            var movedK = Enumerable
                .Range(0, elements.Count)
                .FirstOrDefault(k => targets[k] >= 0 && mapping.Moved[elements[k].Column], -1);
            if (movedK >= 0)
                notes.Add(
                    $"Check '{field.Name}': column {elements[movedK].Column} matched column {targets[movedK]} out of order (by data)."
                );
        }
        // the default column follows its element (moving out of an array of objects renames it)
        var defaultAt =
            renamedDefault != null
                ? (renamedDefault, Array.Empty<int>())
                : version
                    .FlatElements()
                    .Where(e => e.Name == version.DefaultColumn)
                    .Select(e => (e.Field, e.Index))
                    .FirstOrDefault();
        FixGroups(version, notes);
        if (version.DefaultColumn != null)
        {
            if (defaultAt.Item1 != null)
                version.DefaultColumn = version.FlatName(defaultAt.Item1, defaultAt.Item2);
            else
            {
                notes.Add($"Default column '{version.DefaultColumn}' no longer exists; cleared.");
                version.DefaultColumn = null;
            }
        }
        version.Fields.Sort((x, y) => x.Column.CompareTo(y.Column));

        // new columns nobody maps to
        var oldOf = mapping.OldOf(newLayout.Columns.Count);
        var fresh = Enumerable.Range(0, newLayout.Columns.Count).Where(j => oldOf[j] < 0).ToList();
        if (fresh.Count > 0)
            notes.Add($"New columns without a name: {Columns(fresh)}.");
        foreach (var f in version.Fields.Where(f => f.Repeat.Count == 1 && f.ElementCount > 1))
        {
            var stride = f.Repeat[0].Stride;
            var next = f.Column + f.ElementCount * stride;
            if (
                next < newLayout.Columns.Count
                && oldOf[next] < 0
                && newLayout.Columns[next].Type == newLayout.Columns[f.Column].Type
            )
                notes.Add($"'{f.Name}' may have grown: new column {next} continues it with the same type.");
        }

        foreach (var issue in DefinitionResolver.ValidateDetailed(sheet, version, newLayout))
            notes.Add("Issue: " + issue.Message);
        version.Review = [.. notes.Distinct()];
        return new MigrationResult
        {
            Version = version,
            Mapping = mapping,
            FromFingerprint = oldLayout.Fingerprint,
            FieldsKept = kept,
            FieldsSplit = split,
            FieldsShrunk = shrunk,
            FieldsRemoved = removed,
            NewColumnsUnnamed = fresh.Count,
        };
    }

    /// <summary>The field at its new columns, if they still form a regular grid with the same counts.</summary>
    private static FieldDefinition? FitRepeat(FieldDefinition field, int[] targets)
    {
        var elements = field.Elements().ToList();
        var start = targets[0];
        var strides = new int[field.Repeat.Count];
        for (var d = 0; d < field.Repeat.Count; d++)
        {
            if (field.Repeat[d].Count < 2)
            {
                strides[d] = field.Repeat[d].Stride;
                continue;
            }
            var k = elements.FindIndex(e =>
                e.Index[d] == 1 && e.Index.Select((v, x) => x == d || v == 0).All(b => b)
            );
            strides[d] = targets[k] - start;
            if (strides[d] <= 0)
                return null;
        }
        for (var k = 0; k < elements.Count; k++)
            if (start + elements[k].Index.Select((v, d) => v * strides[d]).Sum() != targets[k])
                return null;
        return new FieldDefinition
        {
            Column = start,
            Name = field.Name,
            Group = field.Group,
            Repeat = field.Repeat.Select((r, d) => r with { Stride = strides[d] }).ToList(),
            Converter = field.Converter,
            Comment = field.Comment,
            Aliases = field.Aliases,
        };
    }

    private static FieldDefinition Shrunk(FieldDefinition field, int count) =>
        new()
        {
            Column = field.Column,
            Name = field.Name,
            Group = field.Group,
            Repeat = [field.Repeat[0] with { Count = count }],
            Converter = field.Converter,
            Comment = field.Comment,
            Aliases = field.Aliases.ToDictionary(
                p => p.Key,
                p =>
                    p.Value.Names is { } names
                        ? new AliasNames { Names = names.Take(count).ToList() }
                        : p.Value,
                StringComparer.Ordinal
            ),
        };

    /// <summary>
    /// Moves fields out of arrays of objects whose element count they no longer have (into the
    /// object around the array); removes objects left empty.
    /// </summary>
    private static void FixGroups(SheetVersion version, List<string> notes)
    {
        foreach (var f in version.Fields.Where(f => f.Group != null))
        {
            var chain = version.GroupChain(f.Group);
            var bad = chain.FindIndex(g =>
                g.IsArray && !f.Repeat.Any(r => r.Var == g.Var && r.Count == g.Count)
            );
            if (bad < 0)
                continue;
            var target = bad == 0 ? null : string.Join('/', f.Group!.Split('/').Take(bad));
            foreach (var g in chain.Skip(bad).Where(g => g.IsArray))
                for (var d = 0; d < f.Repeat.Count; d++)
                    if (f.Repeat[d].Var == g.Var)
                        f.Repeat[d] = f.Repeat[d] with { Var = null };
            notes.Add(
                $"'{f.Name}' moved out of '{f.Group}' to {(target == null ? "the row" : $"'{target}'")}: it no longer has {chain[bad].Count} elements."
            );
            f.Group = target;
        }
        var before = AllPaths(version.Groups, null).ToList();
        Editing.DefinitionEdits.RemoveEmptyGroups(version);
        var after = AllPaths(version.Groups, null).ToHashSet();
        foreach (var gone in before.Where(p => !after.Contains(p)))
            notes.Add($"Object '{gone}' removed: nothing left in it.");
    }

    private static IEnumerable<string> AllPaths(List<GroupDefinition> groups, string? parent) =>
        groups.SelectMany(g =>
        {
            var path = parent == null ? g.Name : $"{parent}/{g.Name}";
            return AllPaths(g.Groups, path).Prepend(path);
        });

    private static SheetVersion Clone(string sheet, SheetVersion version) =>
        DefinitionJson
            .Parse(DefinitionJson.ToJson(new SheetDefinition { Sheet = sheet, Versions = [version] }))
            .Versions[0];

    /// <summary>"3, 5-9, 12" for a set of columns.</summary>
    public static string Columns(IEnumerable<int> columns)
    {
        var list = columns.Distinct().Order().ToList();
        var parts = new List<string>();
        for (var i = 0; i < list.Count; )
        {
            var j = i;
            while (j + 1 < list.Count && list[j + 1] == list[j] + 1)
                j++;
            parts.Add(j == i ? $"{list[i]}" : $"{list[i]}-{list[j]}");
            i = j + 1;
        }
        return string.Join(", ", parts);
    }

    /// <summary>The versions of a definition whose layout snapshot exists, with that layout.</summary>
    public static List<(SheetVersion Version, SheetLayout Layout)> Sources(
        SheetDefinition definition,
        string layoutsDirectory
    )
    {
        var result = new List<(SheetVersion, SheetLayout)>();
        foreach (var v in definition.Versions)
        foreach (var fp in v.Fingerprints)
        {
            var path = Path.Combine(
                layoutsDirectory,
                $"{LayoutSnapshot.SheetFileStem(definition.Sheet)}.{fp.ToString(CultureInfo.InvariantCulture)}.json"
            );
            if (File.Exists(path))
            {
                var baseline = LayoutSnapshot.Read(path);
                if (baseline.Name != definition.Sheet || baseline.Fingerprint != fp)
                    continue;
                result.Add((v, baseline));
                break;
            }
        }
        return result;
    }

    /// <summary>
    /// Migrates the best source version to <paramref name="newLayout"/>: the one whose old data
    /// sample matches, otherwise the one that aligns best by type.
    /// </summary>
    public static MigrationResult? MigrateSheet(
        SheetDefinition definition,
        string layoutsDirectory,
        SheetLayout newLayout,
        IReadOnlyDictionary<uint, DataSample>? oldSamples,
        Func<DataSample, DataSample?>? sampleNew
    )
    {
        var sources = Sources(definition, layoutsDirectory);
        if (sources.Count == 0)
            return null;
        MigrationResult? bestResult = null;
        var bestScore = double.NegativeInfinity;
        foreach (var (version, layout) in sources)
        {
            ColumnMapping mapping;
            if (
                oldSamples != null
                && oldSamples.TryGetValue(layout.Fingerprint, out var oldSample)
                && sampleNew?.Invoke(oldSample) is { } newSample
            )
            {
                var (keys, newCodes) = newSample.Restrict(oldSample.Keys);
                var (_, oldCodes) = oldSample.Restrict(keys);
                mapping = ColumnAligner.Align(
                    layout,
                    newLayout,
                    oldCodes,
                    newCodes,
                    oldSample.Language == newSample.Language
                );
            }
            else
                mapping = ColumnAligner.Align(layout, newLayout);
            var covered = version.Fields.SelectMany(f => f.Elements()).Select(e => e.Column).ToList();
            // prefer data-backed sources, then the one keeping most named columns confidently
            var score =
                (mapping.RowsCompared > 0 ? 1e6 : 0)
                + covered.Sum(c => c < mapping.NewOf.Length ? mapping.Confidence(c) : 0);
            if (score > bestScore)
            {
                bestScore = score;
                bestResult = Migrate(definition.Sheet, version, layout, newLayout, mapping);
            }
        }
        return bestResult;
    }
}
