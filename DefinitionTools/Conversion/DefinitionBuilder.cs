using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using SaintCoinach.Schema.Calibration;
using SaintCoinach.Schema.Layout;
using SaintCoinach.Schema.Model;

namespace SaintCoinach.Schema.Conversion;

/// <summary>
/// Builds a v2 <see cref="SheetVersion"/> from per-column names of any source.
/// <list type="bullet">
/// <item>Columns whose names differ only in their "[n]" indices (and share a converter) become one
/// field with repeat dimensions, if they form a complete regular grid of columns.</item>
/// <item>Dotted names become fields inside objects: "QuestParams[3].ScriptInstruction" is the
/// field "ScriptInstruction" (repeating over i) in the array of objects "QuestParams[i]", and
/// "Reward.Item" the field "Item" in the object "Reward". The flat names stay the same.</item>
/// <item>Names from other sources are attached as aliases (a template when one fits).</item>
/// </list>
/// </summary>
public static partial class DefinitionBuilder
{
    private static readonly string[] VarNames = ["i", "j", "k", "l", "m", "n"];

    [GeneratedRegex(@"\[(\d+)\]")]
    private static partial Regex IndexRegex();

    [GeneratedRegex(@"\d+")]
    private static partial Regex DigitsRegex();

    [GeneratedRegex(@"\{\d+\}")]
    private static partial Regex PlaceholderRegex();

    public sealed record Result(SheetVersion Version, List<string> Warnings);

    /// <param name="primary">Source whose names become our names.</param>
    /// <param name="layout">Client layout; its fingerprint becomes the version's fingerprint.</param>
    /// <param name="aliasSources">Other sources, keyed by alias name ("legacy", "exdschema").</param>
    public static Result Build(
        FlatSheet primary,
        SheetLayout layout,
        IReadOnlyDictionary<string, FlatSheet> aliasSources
    )
    {
        var warnings = new List<string>();
        var version = new SheetVersion { Fingerprints = [layout.Fingerprint] };
        var groups = new GroupTree();

        // 1. Bucket columns by name template + converter.
        var buckets =
            new Dictionary<
                (string Template, string Converter),
                List<(int Column, int[] Index, FlatField Field)>
            >();
        var order = new List<(string Template, string Converter)>();
        foreach (var f in primary.Fields.Values.OrderBy(f => f.Column))
        {
            if (f.Column >= layout.Columns.Count || string.IsNullOrEmpty(f.Name))
                continue;
            var index = IndexRegex()
                .Matches(f.Name)
                .Select(m => int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture))
                .ToArray();
            var key = (IndexRegex().Replace(f.Name, "[]"), f.Converter.ToString());
            if (!buckets.TryGetValue(key, out var list))
            {
                buckets[key] = list = [];
                order.Add(key);
            }
            list.Add((f.Column, index, f));
        }

        // 2. Each bucket -> one field if it is a complete grid, otherwise one field per column.
        var usedNames = new NameScopes();
        // Top-level names first, so they keep their exact name and nested leaves get qualified on a clash.
        foreach (var key in order.OrderBy(k => k.Template.Contains('.') ? 1 : 0))
        {
            var items = buckets[key];
            var path = ParsePath(key.Template);
            var grid = items[0].Index.Length > 0 ? TryGrid(items) : null;
            if (grid != null)
            {
                var (baseColumn, counts, strides) = grid.Value;
                var field = NewField(
                    path,
                    baseColumn,
                    items[0].Field,
                    usedNames,
                    groups,
                    counts,
                    strides,
                    warnings
                );
                version.Fields.Add(field);
            }
            else
            {
                if (items[0].Index.Length > 0)
                    warnings.Add(
                        $"'{key.Template}' ({items.Count} columns) is not a regular grid; kept as single columns"
                    );
                foreach (var (column, _, f) in items)
                {
                    var name = UniqueName(Sanitize(f.Name!), usedNames[null]);
                    version.Fields.Add(
                        new FieldDefinition
                        {
                            Column = column,
                            Name = name,
                            Converter = f.Converter,
                            Comment = f.Comment,
                        }
                    );
                }
            }
        }
        version.Fields.Sort((a, b) => a.Column.CompareTo(b.Column));
        version.Groups = groups.ToDefinitions();
        // an object and a field of the same name in one place: rename the field
        foreach (var f in version.Fields)
            if (Editing.DefinitionEdits.ChildGroups(version, f.Group)?.Any(g => g.Name == f.Name) == true)
            {
                usedNames[f.Group].Remove(f.Name);
                f.Name = UniqueName(f.Name + "_", usedNames[f.Group]);
                warnings.Add($"'{f.Name}' renamed: an object has its name");
            }

        // 3. Default column: the field that has the primary source's default name.
        if (primary.DefaultColumn != null)
        {
            var defaultColumn = primary
                .Fields.Values.FirstOrDefault(f => f.Name == primary.DefaultColumn)
                ?.Column;
            if (defaultColumn != null)
            {
                var flat = DefinitionResolver.ToFlat(primary.Sheet, version, "v2");
                version.DefaultColumn = flat[defaultColumn.Value]?.Name;
            }
        }

        // 4. Aliases from every source, including the primary (so renames later keep the upstream name).
        foreach (var (source, flat) in aliasSources.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            AddAliases(version, source, flat);
            version.AliasSources.Add(source);
        }
        if (aliasSources.TryGetValue("legacy", out var legacy))
            RestoreLegacy(version, layout, legacy);
        return new Result(version, warnings);
    }

    public static void RestoreLegacy(SheetVersion version, SheetLayout layout, FlatSheet? old)
    {
        if (old?.IsGenericReferenceTarget == true)
            version.IsGenericReferenceTarget = true;
        var flat = DefinitionResolver.ToFlat(layout.Name, version, "v2");
        if (old != null)
            foreach (var rule in old.Fields.Values.Where(r => r.Converter.Kind != ConverterKind.None))
            {
                var text = rule.Converter.ToString();
                if (flat[rule.Column]?.Converter.ToString() == text)
                    continue;
                if (
                    !version.LegacyConverters.Any(r =>
                        r.Column == rule.Column && r.Name == rule.Name && r.Converter.ToString() == text
                    )
                )
                    version.LegacyConverters.Add(new(rule.Column, rule.Name, rule.Converter));
            }
        foreach (var f in version.Fields.Where(f => f.Converter.Kind == ConverterKind.None))
        {
            if (f.Column < 0 || f.Column >= layout.Columns.Count)
                continue;
            var type = layout.Columns[f.Column].Type;
            if (type == GameData.ColumnType.UInt64)
                f.Converter = new()
                {
                    Kind = f.Name.StartsWith("Model", StringComparison.Ordinal)
                        ? ConverterKind.ModelId
                        : ConverterKind.Quad,
                };
            else if (
                layout.Name is "ENpcBase" or "NpcEquip"
                && type == GameData.ColumnType.UInt32
                && f.Name.StartsWith("Model", StringComparison.Ordinal)
            )
                f.Converter = new() { Kind = ConverterKind.Byte4 };
            else if (
                f.ElementCount == 1
                && old?[f.Column] is { } rule
                && rule.Converter.Kind != ConverterKind.None
                && DefinitionResolver.CanHoldKey(type)
                && (
                    rule.Name?.Replace("{", "").Replace("}", "") == flat[f.Column]?.Name
                    || (
                        layout.Name == "WeeklyBingoRewardData"
                        && rule.Name == "Reward{Item}[0]"
                        && f.Name == "RewardItem1"
                    )
                )
            )
            {
                var conv = rule.Converter;
                if (conv.SwitchColumn is { } key)
                {
                    var source = old.Fields.Values.FirstOrDefault(x => x.Name == key);
                    if (source == null || flat[source.Column]?.Name is not { } mapped)
                        continue;
                    conv = conv with { SwitchColumn = mapped };
                }
                f.Converter = conv;
            }
        }
    }

    /// <summary>A name split at dots: group parts (each with its index count) and the leaf part.</summary>
    private sealed record PathPart(string Name, int Dims);

    private static List<PathPart> ParsePath(string template) =>
        template
            .Split('.')
            .Select(p =>
            {
                var dims = 0;
                var name = p;
                while (name.EndsWith("[]", StringComparison.Ordinal))
                {
                    dims++;
                    name = name[..^2];
                }
                return new PathPart(name, dims);
            })
            .ToList();

    /// <summary>Names used per object path (null = the row).</summary>
    private sealed class NameScopes
    {
        private readonly Dictionary<string, HashSet<string>> _scopes = new(StringComparer.Ordinal);

        public HashSet<string> this[string? path]
        {
            get
            {
                if (!_scopes.TryGetValue(path ?? "", out var set))
                    _scopes[path ?? ""] = set = new HashSet<string>(StringComparer.Ordinal);
                return set;
            }
        }
    }

    private static FieldDefinition NewField(
        List<PathPart> path,
        int baseColumn,
        FlatField first,
        NameScopes usedNames,
        GroupTree groups,
        int[] counts,
        int[] strides,
        List<string> warnings
    )
    {
        var leaf = path[^1];
        var parents = path.Take(path.Count - 1).ToList();
        // An object level has no index (single object) or one (array of objects); anything else
        // stays a plain name with the dots replaced.
        var nestable = parents.All(p => p.Dims <= 1 && p.Name.Length > 0) && !leaf.Name.Contains('[');
        var repeat = new List<RepeatDimension>();
        string baseName;
        string? group = null;
        if (nestable && parents.Count > 0)
        {
            var levels = new List<(string Name, int? Count, string? Var)>();
            var d = 0;
            var arrays = 0;
            foreach (var p in parents)
            {
                if (p.Dims == 0)
                {
                    levels.Add((p.Name, null, null));
                    continue;
                }
                var var = VarNames[Math.Min(arrays++, VarNames.Length - 1)];
                repeat.Add(new RepeatDimension(counts[d], strides[d], var));
                levels.Add((p.Name, counts[d], var));
                d++;
            }
            for (; d < counts.Length; d++)
                repeat.Add(new RepeatDimension(counts[d], strides[d]));
            group = string.Join('/', parents.Select(p => p.Name));
            baseName = UniqueName(leaf.Name.Length > 0 ? leaf.Name : parents[^1].Name, usedNames[group]);
            groups.Add(levels, warnings);
        }
        else
        {
            for (var d = 0; d < counts.Length; d++)
                repeat.Add(new RepeatDimension(counts[d], strides[d]));
            // Strip the trailing "[]"s of the template; inner brackets (if any) stay literal.
            var template = string.Join(
                '.',
                path.Select(p => p.Name + string.Concat(Enumerable.Repeat("[]", p.Dims)))
            );
            var trailing = 0;
            while (template.EndsWith("[]", StringComparison.Ordinal))
            {
                template = template[..^2];
                trailing++;
            }
            if (trailing != counts.Length)
                template = template.Replace("[]", "_");
            baseName = UniqueName(Sanitize(template), usedNames[null]);
        }
        return new FieldDefinition
        {
            Column = baseColumn,
            Name = baseName,
            Group = group,
            Repeat = repeat,
            Converter = first.Converter,
            Comment = first.Comment,
        };
    }

    private static string Sanitize(string name) => name.Replace('.', '_');

    private static string UniqueName(string name, HashSet<string> used)
    {
        var candidate = name;
        for (var n = 2; !used.Add(candidate); n++)
            candidate = $"{name}_{n}";
        return candidate;
    }

    /// <summary>Checks that the columns form a full grid: column = base + Σ index_d · stride_d, every index tuple exactly once.</summary>
    private static (int Base, int[] Counts, int[] Strides)? TryGrid(
        List<(int Column, int[] Index, FlatField Field)> items
    )
    {
        var rank = items[0].Index.Length;
        if (items.Any(x => x.Index.Length != rank))
            return null;
        var counts = new int[rank];
        for (var d = 0; d < rank; d++)
            counts[d] = items.Max(x => x.Index[d]) + 1;
        var total = counts.Aggregate(1, (a, b) => a * b);
        if (total != items.Count)
            return null;
        var byIndex = new Dictionary<string, int>();
        foreach (var x in items)
            if (!byIndex.TryAdd(string.Join(',', x.Index), x.Column))
                return null;
        if (!byIndex.TryGetValue(string.Join(',', new int[rank]), out var baseColumn))
            return null;
        var strides = new int[rank];
        for (var d = 0; d < rank; d++)
        {
            if (counts[d] == 1)
            {
                strides[d] = 1;
                continue;
            }
            var unit = new int[rank];
            unit[d] = 1;
            if (!byIndex.TryGetValue(string.Join(',', unit), out var c))
                return null;
            strides[d] = c - baseColumn;
        }
        foreach (var x in items)
        {
            var expected = baseColumn;
            for (var d = 0; d < rank; d++)
                expected += x.Index[d] * strides[d];
            if (expected != x.Column)
                return null;
        }
        return (baseColumn, counts, strides);
    }

    // ---------- aliases ----------

    public static void AddAliases(SheetVersion version, string source, FlatSheet flat)
    {
        // Columns no field covers keep their names at column level.
        var covered = version.Fields.SelectMany(f => f.Elements().Select(e => e.Column)).ToHashSet();
        var loose = flat.Fields.Values.Where(f => f.Name != null && !covered.Contains(f.Column)).ToList();
        if (loose.Count > 0)
        {
            var map = new SortedDictionary<int, string>();
            foreach (var f in loose)
                map[f.Column] = f.Name!;
            version.ColumnAliases[source] = map;
        }
        else
            version.ColumnAliases.Remove(source);

        foreach (var field in version.Fields)
        {
            var elements = field.Elements().ToList();
            var names = elements.Select(e => flat[e.Column]?.Name).ToArray();
            if (names.All(n => n == null))
            {
                // The source names none of these columns: say so, or it would read as "same as ours".
                field.Aliases[source] = AliasNames.Unnamed;
                continue;
            }
            var alias = InferTemplate(names, elements.Select(e => e.Index).ToList()) is { } template
                ? new AliasNames { Template = template }
                : new AliasNames { Names = names };
            // Same as our own names: nothing to remember.
            var own = elements.Select(e => version.FlatName(field, e.Index)).ToArray();
            if (names.SequenceEqual(own))
                continue;
            field.Aliases[source] = alias;
        }
    }

    /// <summary>
    /// Finds a template reproducing every name: names must share the same text around their digit
    /// runs; each run is either the same everywhere (kept literally) or always equal to one
    /// dimension's index (becomes "{d}"). Handles both "Action[3]" and "Action3".
    /// </summary>
    public static string? InferTemplate(IReadOnlyList<string?> names, IReadOnlyList<int[]> indices)
    {
        // A literal "{3}" in a name would be read back as a placeholder.
        if (names.Any(n => n == null || PlaceholderRegex().IsMatch(n)))
            return null;
        var skeletons = names.Select(n => DigitsRegex().Replace(n!, "#")).Distinct().ToList();
        if (skeletons.Count != 1)
            return null;
        var runs = names.Select(n => DigitsRegex().Matches(n!).Select(m => m.Value).ToArray()).ToList();
        var parts = skeletons[0].Split('#');
        var sb = new StringBuilder(parts[0]);
        for (var r = 0; r < parts.Length - 1; r++)
        {
            var values = runs.Select(x => x[r]).ToList();
            if (
                values.Distinct().Count() == 1
                && (names.Count == 1 || !AllMatchSomeDim(values, indices, out _))
            )
                sb.Append(values[0]);
            else if (AllMatchSomeDim(values, indices, out var dim))
                sb.Append('{').Append(dim.ToString(CultureInfo.InvariantCulture)).Append('}');
            else
                return null;
            sb.Append(parts[r + 1]);
        }
        return sb.ToString();
    }

    private static bool AllMatchSomeDim(List<string> values, IReadOnlyList<int[]> indices, out int dim)
    {
        var rank = indices.Count > 0 ? indices[0].Length : 0;
        for (dim = 0; dim < rank; dim++)
        {
            var d = dim;
            if (
                values.Select((v, e) => v == indices[e][d].ToString(CultureInfo.InvariantCulture)).All(x => x)
            )
                return true;
        }
        dim = -1;
        return false;
    }

    // ---------- groups ----------

    private sealed class GroupTree
    {
        private sealed class Node
        {
            public required string Name { get; init; }
            public required int? Count { get; set; }
            public required string? Var { get; init; }
            public List<Node> Children { get; } = [];
        }

        private readonly List<Node> _roots = [];

        public void Add(List<(string Name, int? Count, string? Var)> path, List<string> warnings)
        {
            var level = _roots;
            foreach (var (name, count, var) in path)
            {
                var node = level.FirstOrDefault(n => n.Name == name);
                if (node == null)
                {
                    node = new Node
                    {
                        Name = name,
                        Count = count,
                        Var = var,
                    };
                    level.Add(node);
                }
                else if (node.Count != count)
                {
                    warnings.Add(
                        $"object '{name}' has members with {node.Count?.ToString(CultureInfo.InvariantCulture) ?? "no"} and {count?.ToString(CultureInfo.InvariantCulture) ?? "no"} elements"
                    );
                    if (count != null && (node.Count == null || count > node.Count))
                        node.Count = count;
                }
                level = node.Children;
            }
        }

        public List<GroupDefinition> ToDefinitions() => _roots.Select(Convert).ToList();

        private static GroupDefinition Convert(Node n) =>
            new()
            {
                Name = n.Name,
                Count = n.Count,
                Var = n.Var,
                Groups = n.Children.Select(Convert).ToList(),
            };
    }
}
