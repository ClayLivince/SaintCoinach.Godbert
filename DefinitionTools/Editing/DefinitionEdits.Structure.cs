using System.Globalization;
using System.Text.RegularExpressions;
using SaintCoinach.Schema.Model;

namespace SaintCoinach.Schema.Editing;

/// <summary>
/// Structure edits: arrays (repeats), objects and arrays of objects, and taking names from alias
/// sources. A row is an object; a field is one of its properties, or a property of an object
/// inside it (<see cref="FieldDefinition.Group"/>).
/// </summary>
public static partial class DefinitionEdits
{
    private static readonly string[] VarNames = ["i", "j", "k", "l", "m", "n"];

    /// <summary>Checks a field or object name; returns the problem or null.</summary>
    public static string? CheckName(string name)
    {
        if (name.Length == 0)
            return "A name cannot be empty.";
        if (name.Any(char.IsWhiteSpace))
            return "A name cannot contain spaces.";
        if (name.Contains('[') || name.Contains(']') || name.Contains('.') || name.Contains('/'))
            return "'[', ']', '.' and '/' are not allowed: indices come from arrays, nesting from objects.";
        return null;
    }

    private static string? MergeMarkup(IEnumerable<FieldDefinition> fields)
    {
        var notes = fields.Select(f => f.Markup).OfType<string>().Distinct().ToList();
        return notes.Count == 0 ? null : string.Join("\n", notes);
    }

    public static string SuggestArrayName(SheetVersion version, int start)
    {
        var field = FieldAt(version, start);
        var clean = Regex.Replace(field?.Name ?? "", @"\[\d+\]", "");
        clean = Regex.Replace(clean, @"[^\p{L}\p{Nd}_]+", "_").Trim('_');
        var stem =
            field?.Name.EndsWith(']') == true
                ? clean
                : clean.TrimEnd('0', '1', '2', '3', '4', '5', '6', '7', '8', '9', '_');
        if (stem.Length == 0)
            stem = $"Unknown{start}";
        if (char.IsDigit(stem[0]))
            stem = "_" + stem;
        var name = stem;
        for (int n = 2; NameTaken(version, field?.Group, name, field == null ? null : [field]) != null; n++)
            name = stem + n;
        return name;
    }

    // ---------- arrays (repeats) ----------

    /// <summary>
    /// Turns the fields covering <paramref name="columns"/> into one array field named <paramref name="name"/>:
    /// single-column fields (or unnamed columns) evenly spaced become a 1-D array; arrays of the
    /// same shape evenly spaced become one array with an extra, outer dimension. The fields must
    /// be in the same object; the new field stays there.
    /// </summary>
    public static string? MakeRepeat(
        SheetVersion version,
        IReadOnlyCollection<int> columns,
        string name,
        int columnCount
    )
    {
        name = name.Trim();
        if (CheckName(name) is { } bad)
            return bad;
        var cols = columns.Distinct().OrderBy(c => c).ToList();
        var fields = cols.Select(c => FieldAt(version, c)).ToList();
        var distinct = fields.OfType<FieldDefinition>().Distinct().ToList();
        var containers = distinct.Select(f => f.Group).Distinct().ToList();
        if (containers.Count > 1)
            return "The columns are in different objects ("
                + string.Join(", ", containers.Select(c => c ?? "the row"))
                + "); move them into the same one first.";
        var container = containers.FirstOrDefault();

        int start,
            stride,
            count;
        List<RepeatDimension> inner;
        if (distinct.Any(f => f.ElementCount > 1))
        {
            // stack whole arrays: every selected column must belong to one of them, same shape, even spacing
            if (fields.Any(f => f == null))
                return "Select only columns of the arrays to stack (some selected columns are unnamed).";
            var shape = distinct[0].Repeat;
            if (
                distinct.Any(f =>
                    !f
                        .Repeat.Select(r => (r.Count, r.Stride))
                        .SequenceEqual(shape.Select(r => (r.Count, r.Stride)))
                )
            )
                return "The arrays to stack must all have the same counts and strides.";
            var starts = distinct.Select(f => f.Column).OrderBy(c => c).ToList();
            if (starts.Count < 2)
                return "Select at least two arrays to stack.";
            stride = starts[1] - starts[0];
            if (starts.Zip(starts.Skip(1)).Any(p => p.Second - p.First != stride))
                return "The arrays are not evenly spaced.";
            start = starts[0];
            count = starts.Count;
            inner = shape.Select(r => new RepeatDimension(r.Count, r.Stride, r.Var)).ToList();
            distinct = distinct.OrderBy(f => f.Column).ToList();
        }
        else
        {
            if (cols.Count < 2)
                return "Select at least two columns.";
            stride = cols[1] - cols[0];
            if (cols.Zip(cols.Skip(1)).Any(p => p.Second - p.First != stride))
                return "The selected columns are not evenly spaced.";
            if (container != null && version.GroupChain(container).Any(g => g.IsArray))
                return "Single fields cannot be inside an array of objects; this should not happen.";
            start = cols[0];
            count = cols.Count;
            inner = [];
        }

        var converters = distinct
            .Select(f => f.Converter.ToString())
            .Where(c => c.Length > 0)
            .Distinct()
            .ToList();
        if (converters.Count > 1)
            return $"The fields have different converters ({string.Join(", ", converters)}); make them equal first.";
        if (NameTaken(version, container, name, distinct) is { } taken)
            return taken;

        var field = new FieldDefinition
        {
            Column = start,
            Name = name,
            Group = container,
            Repeat = [.. inner, new RepeatDimension(count, stride)],
            Converter =
                distinct.FirstOrDefault(f => f.Converter.Kind != ConverterKind.None)?.Converter
                ?? ConverterInfo.None,
            Markup = MergeMarkup(distinct),
            ExdComment = distinct.Select(f => f.ExdComment).FirstOrDefault(c => c != null),
            Comment = distinct.Select(f => f.Comment).FirstOrDefault(c => c != null),
        };
        if (field.Elements().Any(e => e.Column >= columnCount))
            return "The array would run past the end of the sheet.";
        var occupied = version
            .Fields.Where(f => !distinct.Contains(f))
            .SelectMany(f => f.Elements().Select(e => (e.Column, f.Name)))
            .ToDictionary(x => x.Column, x => x.Name);
        if (field.Elements().FirstOrDefault(e => occupied.ContainsKey(e.Column)) is { Index: not null } hit)
            return $"Column {hit.Column} is in the array's range but belongs to '{occupied[hit.Column]}'.";

        foreach (var f in distinct)
            version.Fields.Remove(f);
        version.Fields.Add(field);
        SortFields(version);
        RemoveEmptyGroups(version);
        return null;
    }

    /// <summary>
    /// The part of an object path outside any array of objects: where a field goes when it stops
    /// repeating (an array of objects can only hold fields that repeat once per element).
    /// </summary>
    public static string? OutsideArrays(SheetVersion version, string? path)
    {
        if (path == null)
            return null;
        var chain = version.GroupChain(path);
        var n = chain.TakeWhile(g => !g.IsArray).Count();
        return n == 0 ? null : string.Join('/', path.Split('/').Take(n));
    }

    /// <summary>Breaks an array into one field per column, named Name0, Name1 (Name0_1 for 2-D).</summary>
    public static string? SplitRepeat(SheetVersion version, FieldDefinition field)
    {
        if (field.Repeat.Count == 0)
            return $"'{field.Name}' is not an array.";
        var target = OutsideArrays(version, field.Group);
        var parts = field
            .Elements()
            .Select(e => new FieldDefinition
            {
                Column = e.Column,
                Name =
                    field.Name
                    + string.Join('_', e.Index.Select(i => i.ToString(CultureInfo.InvariantCulture))),
                Group = target,
                Converter = field.Converter,
                Markup = field.Markup,
                Comment = field.Comment,
                ExdComment = field.ExdComment,
            })
            .ToList();
        if (
            parts.Select(p => NameTaken(version, target, p.Name, [field])).FirstOrDefault(e => e != null) is
            { } taken
        )
            return taken;
        version.Fields.Remove(field);
        version.Fields.AddRange(parts);
        SortFields(version);
        RemoveEmptyGroups(version);
        return null;
    }

    /// <summary>
    /// Cuts a 1-D array in two before the element at <paramref name="column"/>: the first part keeps
    /// the name, the second is called <paramref name="secondName"/>. Both leave an array of objects,
    /// whose element count they no longer match.
    /// </summary>
    public static string? SplitRepeatAt(
        SheetVersion version,
        FieldDefinition field,
        int column,
        string secondName
    )
    {
        if (field.Repeat.Count != 1)
            return "Only one-dimensional arrays can be cut; split a 2-D array completely instead.";
        var dim = field.Repeat[0];
        var k = (column - field.Column) / dim.Stride;
        if ((column - field.Column) % dim.Stride != 0 || k <= 0 || k >= dim.Count)
            return "Select an element of the array other than the first.";
        secondName = secondName.Trim();
        if (CheckName(secondName) is { } bad)
            return bad;
        var target = dim.Var != null ? OutsideArrays(version, field.Group) : field.Group;
        if (NameTaken(version, target, secondName, [field]) is { } taken)
            return taken;
        if (target != field.Group && NameTaken(version, target, field.Name, [field]) is { } taken2)
            return taken2;
        var second = new FieldDefinition
        {
            Column = column,
            Name = secondName,
            Group = target,
            Repeat = [new RepeatDimension(dim.Count - k, dim.Stride)],
            Converter = field.Converter,
            Markup = field.Markup,
            Comment = field.Comment,
            ExdComment = field.ExdComment,
        };
        field.Repeat[0] = new RepeatDimension(k, dim.Stride);
        field.Group = target;
        version.Fields.Add(second);
        SortFields(version);
        RemoveEmptyGroups(version);
        return null;
    }

    // ---------- objects ----------

    /// <summary>
    /// Puts the selected fields into a new object called <paramref name="name"/>. The object is
    /// created in the innermost object that holds all of them; selected fields that sit in a
    /// deeper object bring that whole object along. Any field can be in an object.
    /// </summary>
    public static string? CreateObject(
        SheetVersion version,
        IReadOnlyCollection<FieldDefinition> fields,
        string name
    )
    {
        name = name.Trim();
        if (CheckName(name) is { } bad)
            return bad;
        if (fields.Count == 0)
            return "Select the fields to put into the object.";
        var container = ObjectContainer(fields);
        var depth = container?.Split('/').Length ?? 0;
        var paths = fields.Select(f => f.Group?.Split('/') ?? []);
        var siblings = ChildGroups(version, container)!;
        var movedFields = fields.Where(f => f.Group == container).ToList();
        var movedNames = paths.Where(p => p.Length > depth).Select(p => p[depth]).Distinct().ToList();
        var movedGroups = siblings.Where(g => movedNames.Contains(g.Name)).ToList();
        if (NameTaken(version, container, name) is { } taken)
            return taken;

        var group = new GroupDefinition { Name = name };
        var at = movedGroups.Count > 0 ? siblings.IndexOf(movedGroups[0]) : siblings.Count;
        siblings.Insert(at, group);
        foreach (var g in movedGroups)
        {
            siblings.Remove(g);
            group.Groups.Add(g);
        }
        var path = JoinPath(container, name);
        var cut = container == null ? 0 : container.Length + 1;
        foreach (var f in version.Fields)
        {
            if (movedFields.Contains(f))
                f.Group = path;
            else if (movedGroups.Any(g => Under(f.Group, JoinPath(container, g.Name))))
                f.Group = $"{path}/{f.Group![cut..]}";
        }
        return null;
    }

    /// <summary>
    /// Makes the selected arrays an array of objects called <paramref name="name"/>: element i is
    /// made of element i of each of them. They must be in the same object and have the same count
    /// (in the first dimension not already used by an outer array of objects).
    /// </summary>
    public static string? CreateObjectArray(
        SheetVersion version,
        IReadOnlyCollection<FieldDefinition> fields,
        string name
    )
    {
        name = name.Trim();
        if (CheckName(name) is { } bad)
            return bad;
        if (fields.Count == 0)
            return "Select the arrays to make into an array of objects.";
        if (fields.FirstOrDefault(f => f.Repeat.Count == 0) is { } single)
            return $"'{single.Name}' is not an array; each member of an array of objects must repeat once per element.";
        var containers = fields.Select(f => f.Group).Distinct().ToList();
        if (containers.Count > 1)
            return "The fields are in different objects; move them into the same one first.";
        var container = containers[0];
        if (NameTaken(version, container, name) is { } taken)
            return taken;

        // vars already bound by the arrays around it cannot be bound again
        var bound = version
            .GroupChain(container)
            .Where(g => g.IsArray)
            .Select(g => g.Var!)
            .ToHashSet(StringComparer.Ordinal);
        var dims = new Dictionary<FieldDefinition, int>();
        foreach (var f in fields)
        {
            var d = f.Repeat.FindIndex(r => r.Var == null || !bound.Contains(r.Var));
            if (d < 0)
                return $"'{f.Name}' has no dimension left to repeat over.";
            dims[f] = d;
        }
        var counts = dims.Select(p => p.Key.Repeat[p.Value].Count).Distinct().ToList();
        if (counts.Count > 1)
            return "The arrays have different counts ("
                + string.Join(", ", dims.Select(p => $"{p.Key.Name}: {p.Key.Repeat[p.Value].Count}"))
                + ").";

        var var = VarNames.FirstOrDefault(v => !bound.Contains(v)) ?? $"v{bound.Count}";
        var path = JoinPath(container, name);
        foreach (var (f, d) in dims)
        {
            f.Repeat[d] = f.Repeat[d] with { Var = var };
            f.Group = path;
        }
        ChildGroups(version, container)!
            .Add(
                new GroupDefinition
                {
                    Name = name,
                    Count = counts[0],
                    Var = var,
                }
            );
        return null;
    }

    // Older inferred groups recorded original member names only in the review note.
    public static void RememberInferredNames(SheetVersion version)
    {
        foreach (var bucket in version.Fields.Where(f => f.Group != null).GroupBy(f => f.Group!))
        {
            var note = InferenceNote(version, bucket.Key);
            if (note == null)
                continue;
            var originals = note.Split("' from ", 2)[1].Split(" (", 2)[0].Split(", ");
            var members = bucket.OrderBy(f => f.Column).ToArray();
            if (originals.Length != members.Length)
                continue;
            for (var i = 0; i < members.Length; i++)
                members[i].BeforeGrouping ??= originals[i];
        }
    }

    private static string? InferenceNote(SheetVersion version, string path) =>
        version.Review.FirstOrDefault(line =>
            line.StartsWith($"Made the array of objects '{path.Replace('/', '.')}[", StringComparison.Ordinal)
            && line.Contains("]' from ", StringComparison.Ordinal)
        );

    /// <summary>Dissolves an object: what was in it moves up into the object around it.</summary>
    public static string? Ungroup(SheetVersion version, string groupPath)
    {
        var group = version.FindGroup(groupPath);
        if (group == null)
            return $"No object '{groupPath}'.";
        var parent = ParentOf(groupPath);
        var siblings = ChildGroups(version, parent)!;
        var members = version.Fields.Where(f => f.Group == groupPath).OrderBy(f => f.Column).ToList();
        var note = InferenceNote(version, groupPath);
        if (note != null)
            RememberInferredNames(version);
        var used = group.Groups.Select(g => g.Name).ToHashSet(StringComparer.Ordinal);
        for (var i = 0; i < members.Count; i++)
        {
            var field = members[i];
            var name = field.BeforeGrouping ?? field.Name;
            if (CheckName(name) != null)
                name = field.Name;
            var candidate = name;
            for (
                var n = 1;
                used.Contains(candidate)
                    || NameTaken(version, parent, candidate, exceptGroups: [group]) != null;
                n++
            )
                candidate = group.Name + name + (n == 1 ? "" : n.ToString(CultureInfo.InvariantCulture));
            used.Add(candidate);
            field.Name = candidate;
            field.BeforeGrouping = null;
        }
        if (note != null)
            version.Review.Remove(note);
        foreach (var g in group.Groups)
            if (NameTaken(version, parent, g.Name, exceptGroups: [group]) is { } taken)
                return taken;

        var cut = groupPath.Length + 1;
        foreach (var f in version.Fields.Where(f => Under(f.Group, groupPath)))
        {
            if (group.IsArray)
                ClearVar(f, group.Var!);
            f.Group = f.Group == groupPath ? parent : JoinPath(parent, f.Group![cut..]);
        }
        var at = siblings.IndexOf(group);
        siblings.RemoveAt(at);
        siblings.InsertRange(at, group.Groups);
        return null;
    }

    public static string? RenameGroup(SheetVersion version, string groupPath, string newName)
    {
        newName = newName.Trim();
        if (CheckName(newName) is { } bad)
            return bad;
        var group = version.FindGroup(groupPath);
        if (group == null)
            return $"No object '{groupPath}'.";
        if (newName == group.Name)
            return null;
        var parent = ParentOf(groupPath);
        if (NameTaken(version, parent, newName, exceptGroups: [group]) is { } taken)
            return taken;
        var path = JoinPath(parent, newName);
        if (InferenceNote(version, groupPath) is { } note)
        {
            RememberInferredNames(version);
            version.Review[version.Review.IndexOf(note)] = note.Replace(
                $"'{groupPath.Replace('/', '.')}[",
                $"'{path.Replace('/', '.')}[",
                StringComparison.Ordinal
            );
        }
        var cut = groupPath.Length;
        foreach (var f in version.Fields.Where(f => Under(f.Group, groupPath)))
            f.Group = path + f.Group![cut..];
        group.Name = newName;
        return null;
    }

    /// <summary>Moves a field out of its object, into the object around it (or the row).</summary>
    public static string? RemoveFromGroup(SheetVersion version, FieldDefinition field, string? newName = null)
    {
        if (field.Group == null)
            return $"'{field.Name}' is not in an object.";
        var group = version.FindGroup(field.Group);
        var parent = ParentOf(field.Group);
        if (newName != null && CheckName(newName.Trim()) is { } bad)
            return bad;
        var name = newName?.Trim() ?? field.Name;
        if (NameTaken(version, parent, name, [field]) is { } taken)
            return taken;
        field.Name = name;
        if (group?.IsArray == true)
            ClearVar(field, group.Var!);
        field.Group = parent;
        field.BeforeGrouping = null;
        RemoveEmptyGroups(version);
        return null;
    }

    // Each choice binds existing dimensions, without changing their order, stride or offset.
    public static IEnumerable<(string Path, int[] Dimensions)> ArrayTargets(
        SheetVersion version,
        FieldDefinition field
    )
    {
        IEnumerable<(string, int[])> Visit(GroupDefinition group, string path, int[] dims)
        {
            if (path != field.Group && dims.Length > 0)
                yield return (path, dims);
            foreach (var child in group.Groups)
            foreach (var option in Bind(child, JoinPath(path, child.Name), dims))
                yield return option;
        }

        IEnumerable<(string, int[])> Bind(GroupDefinition group, string path, int[] dims)
        {
            if (!group.IsArray)
                return Visit(group, path, dims);
            return Enumerable
                .Range(0, field.Repeat.Count)
                .Where(d =>
                    !dims.Contains(d)
                    && field.Repeat[d].Count == group.Count
                    && (!Under(field.Group, path) || field.Repeat[d].Var == group.Var)
                )
                .SelectMany(d => Visit(group, path, [.. dims, d]));
        }

        return version.Groups.SelectMany(g => Bind(g, g.Name, []));
    }

    public static string? MapArray(
        SheetVersion version,
        FieldDefinition field,
        string path,
        int[] dimensions,
        string name
    )
    {
        name = name.Trim();
        if (CheckName(name) is { } bad)
            return bad;
        if (NameTaken(version, path, name) is { } taken)
            return taken;
        if (!ArrayTargets(version, field).Any(t => t.Path == path && t.Dimensions.SequenceEqual(dimensions)))
            return "The array dimensions do not match this object.";
        var groups = version.GroupChain(path).Where(g => g.IsArray).ToList();
        if (
            groups.Any(g => string.IsNullOrEmpty(g.Var))
            || groups.Select(g => g.Var).Distinct().Count() != groups.Count
        )
            return "The target has missing or duplicate index variables.";
        var repeat = field.Repeat.Select(r => r with { Var = null }).ToList();
        for (var i = 0; i < groups.Count; i++)
        {
            var d = dimensions[i];
            repeat[d] = repeat[d] with { Var = groups[i].Var };
        }
        field.Repeat = repeat;
        field.Group = path;
        field.Name = name;
        field.BeforeGrouping = null;
        RemoveEmptyGroups(version);
        return null;
    }

    public static string? ObjectContainer(IReadOnlyCollection<FieldDefinition> fields)
    {
        if (fields.Count == 0)
            return null;
        var paths = fields.Select(f => f.Group?.Split('/') ?? []).ToList();
        var common = paths[0].ToList();
        foreach (var p in paths.Skip(1))
        {
            var n = 0;
            while (n < common.Count && n < p.Length && common[n] == p[n])
                n++;
            common.RemoveRange(n, common.Count - n);
        }
        return common.Count == 0 ? null : string.Join('/', common);
    }

    private static void ClearVar(FieldDefinition field, string var)
    {
        for (var d = 0; d < field.Repeat.Count; d++)
            if (field.Repeat[d].Var == var)
                field.Repeat[d] = field.Repeat[d] with { Var = null };
    }

    // ---------- names from alias sources ----------

    [GeneratedRegex(@"\[(\{\d+\}|\d+)\]")]
    private static partial Regex IndexPartRegex();

    /// <summary>
    /// The name another source gives this field, reduced to a field name: indices dropped and only
    /// the last part of a dotted name kept ("QuestParams[{0}].ScriptArg" → "ScriptArg").
    /// </summary>
    public static string? AliasFieldName(
        SheetVersion version,
        FieldDefinition field,
        string source,
        out string? error
    )
    {
        error = null;
        if (!version.AliasSources.Contains(source))
        {
            error = $"This sheet has no names from '{source}'.";
            return null;
        }
        if (!field.Aliases.TryGetValue(source, out var alias))
            return field.Name; // no alias = same as ours
        if (alias.IsUnnamed)
        {
            error = $"'{source}' has no name for these columns.";
            return null;
        }
        IEnumerable<string?> names = alias.Template != null ? [alias.Template] : alias.Names!;
        var reduced = names.Select(n => n == null ? null : Reduce(n)).Distinct().ToList();
        if (reduced.Count != 1 || reduced[0] == null)
        {
            error =
                $"'{source}' names the elements differently ({string.Join(", ", alias.Names!.Take(3))}...).";
            return null;
        }
        return reduced[0];
    }

    private static string Reduce(string name)
    {
        var stripped = IndexPartRegex().Replace(name, "");
        var parts = stripped.Split('.', StringSplitOptions.RemoveEmptyEntries);
        var leaf = parts.Length == 0 ? stripped : parts[^1];
        // field names cannot contain these; legacy names sometimes do ("Cast<100ms>")
        return new string(
            leaf.Where(c => !char.IsWhiteSpace(c) && c is not ('[' or ']' or '.' or '/')).ToArray()
        );
    }

    /// <summary>
    /// Renames each field to its name in <paramref name="source"/>. Fields whose source name cannot
    /// be used (none, differs per element, would clash) are skipped and listed in <paramref name="skipped"/>.
    /// Swaps (A↔B) work because the renames are applied together.
    /// </summary>
    public static string? UseAliasNames(
        SheetVersion version,
        IReadOnlyCollection<FieldDefinition> fields,
        string source,
        List<string> skipped
    )
    {
        var targets = new Dictionary<FieldDefinition, string>();
        foreach (var f in fields)
        {
            var name = AliasFieldName(version, f, source, out var error);
            if (name == null)
                skipped.Add($"{f.Name}: {error}");
            else if (CheckName(name) is { } bad)
                skipped.Add($"{f.Name}: '{name}' {bad}");
            else if (name != f.Name)
                targets[f] = name;
        }
        // drop renames that would clash (in the same object), until stable
        while (true)
        {
            var final = version.Fields.ToDictionary(
                f => f,
                f => targets.TryGetValue(f, out var t) ? t : f.Name
            );
            var clashing = final
                .GroupBy(p => (p.Key.Group, p.Value))
                .Where(g => g.Count() > 1)
                .SelectMany(g => g.Select(p => p.Key))
                .Concat(
                    targets
                        .Where(p => ChildGroups(version, p.Key.Group)?.Any(g => g.Name == p.Value) == true)
                        .Select(p => p.Key)
                )
                .Where(targets.ContainsKey)
                .Distinct()
                .ToList();
            if (clashing.Count == 0)
                break;
            foreach (var f in clashing)
            {
                var reason =
                    NameTaken(version, f.Group, targets[f], [f])
                    ?? $"'{targets[f]}' conflicts with another selected name.";
                skipped.Add($"#{f.Column} {f.Name}: {reason}");
                targets.Remove(f);
            }
        }
        if (targets.Count == 0)
            return skipped.Count > 0
                ? "Nothing renamed: " + skipped[0]
                : "All selected fields already use these names.";
        // two passes through temporary names, so swaps do not collide
        var n = 0;
        foreach (var f in targets.Keys)
            RenameField(version, f, $"__tmp{n++}");
        foreach (var (f, name) in targets)
            RenameField(version, f, name);
        return null;
    }
}
