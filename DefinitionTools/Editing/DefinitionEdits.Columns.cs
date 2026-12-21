using SaintCoinach.Schema.Conversion;
using SaintCoinach.Schema.GameData;
using SaintCoinach.Schema.Layout;
using SaintCoinach.Schema.Model;

namespace SaintCoinach.Schema.Editing;

/// <summary>
/// Edits that work on column positions: reordering definitions over the columns (drag and drop),
/// shifting another source's names, and building arrays and arrays of objects from a pattern of
/// columns (with the checks the dialogs show as ✓ / ✗).
/// </summary>
public static partial class DefinitionEdits
{
    /// <summary>Types that may be elements of one array: equal, with all bools (byte or bit) as one.</summary>
    public static string TypeKey(ColumnType type) => DefinitionResolver.TypeKey(type);

    // ---------- reordering ----------

    /// <summary>
    /// Moves the definitions of <paramref name="columns"/> so that the block lands on
    /// <paramref name="target"/> (like dragging rows in a spreadsheet); the definitions in between
    /// close up. The data does not move: names move over the columns. Fails if an array would no
    /// longer cover evenly spaced columns.
    /// </summary>
    public static string? MoveColumns(
        SheetVersion version,
        IReadOnlyCollection<int> columns,
        int target,
        int columnCount
    )
    {
        var block = columns.Where(c => c >= 0 && c < columnCount).Distinct().OrderBy(c => c).ToList();
        if (block.Count == 0 || target < 0 || target >= columnCount)
            return null;
        var rest = Enumerable.Range(0, columnCount).Where(c => !block.Contains(c)).ToList();
        int at =
            target < block[0] ? target
            : target > block[^1] ? target + 1 - block.Count
            : rest.Count(c => c < target);
        if (at == rest.Count(c => c < block[0]) && block[^1] - block[0] == block.Count - 1)
            return null; // lands where it is
        var order = rest.ToList();
        order.InsertRange(at, block);
        var newOf = new int[columnCount];
        for (var i = 0; i < order.Count; i++)
            newOf[order[i]] = i;
        return Remap(version, newOf);
    }

    /// <summary>Puts every field element on newOf[its column]; checks that every array stays a regular grid.</summary>
    private static string? Remap(SheetVersion version, int[] newOf)
    {
        var updates = new List<(FieldDefinition Field, int Column, List<RepeatDimension> Repeat)>();
        foreach (var f in version.Fields)
        {
            var elements = f.Elements().ToList();
            var targets = elements.Select(e => newOf[e.Column]).ToList();
            var start = targets[0];
            var repeat = new List<RepeatDimension>();
            for (var d = 0; d < f.Repeat.Count; d++)
            {
                var stride = f.Repeat[d].Stride;
                if (f.Repeat[d].Count > 1)
                {
                    var k = elements.FindIndex(e =>
                        e.Index[d] == 1 && e.Index.Select((v, x) => x == d || v == 0).All(b => b)
                    );
                    stride = targets[k] - start;
                }
                repeat.Add(f.Repeat[d] with { Stride = stride });
            }
            for (var k = 0; k < elements.Count; k++)
                if (
                    start + elements[k].Index.Select((v, d) => v * repeat[d].Stride).Sum() != targets[k]
                    || repeat.Any(r => r.Count > 1 && r.Stride == 0)
                )
                    return $"'{f.Name}' would no longer cover evenly spaced columns; split the array first.";
            updates.Add((f, start, repeat));
        }
        foreach (var (f, column, repeat) in updates)
        {
            f.Column = column;
            f.Repeat = repeat;
        }
        SortFields(version);
        return null;
    }

    // ---------- names of another source ----------

    /// <summary>Correct legacy names at physical columns without shifting adjacent aliases.</summary>
    public static string? SetLegacyNames(
        SheetVersion version,
        IReadOnlyList<int> columns,
        string? name,
        int columnCount
    ) => ReplaceLegacyNames(version, columns, _ => name?.Trim(), columnCount);

    public static string? ReplaceLegacyNames(
        SheetVersion version,
        IReadOnlyList<int> columns,
        Func<int, string?> nameAt,
        int columnCount
    )
    {
        const string source = "legacy";
        if (
            !version.AliasSources.Contains(source)
            || columns.Count == 0
            || columns.Any(c => c < 0 || c >= columnCount)
        )
            return "Select a valid legacy column.";
        var fields = DefinitionResolver.AliasFlat("", version, source).Fields.ToDictionary();
        foreach (var column in columns)
        {
            var name = nameAt(column);
            if (fields.GetValueOrDefault(column)?.Name == name)
                continue;
            if (string.IsNullOrEmpty(name))
                fields.Remove(column);
            else
                fields[column] = new FlatField(column, name, ConverterInfo.None);
            version.Reviewed.GetValueOrDefault(source)?.Remove(column);
            version.Unknown.GetValueOrDefault(source)?.Remove(column);
        }
        foreach (var field in version.Fields)
            field.Aliases.Remove(source);
        DefinitionBuilder.AddAliases(
            version,
            source,
            new FlatSheet
            {
                Sheet = "",
                Source = source,
                DefinedColumnCount = columnCount,
                Fields = fields,
            }
        );
        return null;
    }

    /// <summary>
    /// Moves what <paramref name="source"/> calls the columns from <paramref name="column"/> on by
    /// <paramref name="delta"/>: +1 opens an empty slot (the names move down one), -1 removes the
    /// name at the column (the names below move up). For an upstream definition that is a column
    /// off. Run with keepAliases, since it is the aliases that change.
    /// </summary>
    public static string? ShiftAliasNames(
        SheetVersion version,
        string source,
        int column,
        int delta,
        int columnCount
    )
    {
        if (!version.AliasSources.Contains(source))
            return $"This sheet has no names from '{source}'.";
        var flat = DefinitionResolver.AliasFlat("", version, source);
        if (column < 0 || column >= columnCount || delta == 0 || delta < -1 || delta > columnCount - column)
            return "The shift must fit within the sheet.";
        var moved = new Dictionary<int, FlatField>();
        foreach (var (c, f) in flat.Fields)
        {
            if (delta < 0 && c == column)
                continue;
            var to = c >= column ? c + delta : c;
            if (to >= 0 && to < columnCount)
                moved[to] = f with { Column = to };
        }
        foreach (var f in version.Fields)
            f.Aliases.Remove(source);
        version.ColumnAliases.Remove(source);
        foreach (var map in new[] { version.Reviewed, version.Unknown })
            if (map.TryGetValue(source, out var marks))
                foreach (
                    var c in marks
                        .Keys.Where(c => c >= column && flat[c]?.Name != moved.GetValueOrDefault(c)?.Name)
                        .ToList()
                )
                    marks.Remove(c);
        DefinitionBuilder.AddAliases(
            version,
            source,
            new FlatSheet
            {
                Sheet = flat.Sheet,
                Source = flat.Source,
                DefinedColumnCount = columnCount,
                Fields = moved,
            }
        );
        return null;
    }

    // ---------- arrays and arrays of objects from a pattern ----------

    /// <summary>
    /// Checks that <paramref name="columns"/> can become new fields of <paramref name="container"/>:
    /// inside the sheet, unique, all of one type per member, and taken only from single-column
    /// fields of the same object (which are absorbed) or unnamed columns.
    /// </summary>
    private static string? CheckCells(
        Dictionary<int, FieldDefinition> byColumn,
        SheetLayout layout,
        IReadOnlyList<IReadOnlyList<int>> members,
        string? container
    )
    {
        var seen = new HashSet<int>();
        foreach (var cols in members)
        {
            var type = layout.Columns[cols[0]].Type;
            foreach (var c in cols)
            {
                if (c < 0 || c >= layout.Columns.Count)
                    return $"column {c} is past the end of the sheet";
                if (!seen.Add(c))
                    return $"column {c} would be used twice";
                if (TypeKey(layout.Columns[c].Type) != TypeKey(type))
                    return $"column {c} is {layout.Columns[c].Type.ToName()}, column {cols[0]} is {type.ToName()}";
                if (byColumn.TryGetValue(c, out var f) && (f.ElementCount > 1 || f.Group != container))
                    return $"column {c} belongs to '{f.Name}'"
                        + (f.ElementCount > 1 ? ", an array" : ", in another object");
            }
        }
        return null;
    }

    private static Dictionary<int, FieldDefinition> ByColumn(SheetVersion version)
    {
        var map = new Dictionary<int, FieldDefinition>();
        foreach (var f in version.Fields)
        foreach (var (_, c) in f.Elements())
            map.TryAdd(c, f);
        return map;
    }

    private static string? ContainerOf(SheetVersion version, IEnumerable<int> columns, out string? container)
    {
        var groups = columns
            .Select(c => FieldAt(version, c))
            .OfType<FieldDefinition>()
            .Select(f => f.Group)
            .Distinct()
            .ToList();
        container = groups.FirstOrDefault();
        if (groups.Count > 1)
            return "the columns are in different objects";
        if (container != null && version.GroupChain(container).Any(g => g.IsArray))
            return "the columns are inside an array of objects; build it there from arrays instead";
        return null;
    }

    /// <summary>Columns of an array: start, start + stride, ... (count of them).</summary>
    public static List<int> ArrayColumns(int start, int count, int stride) =>
        Enumerable.Range(0, Math.Max(0, count)).Select(i => start + i * stride).ToList();

    /// <summary>Why the array cannot be made, or null if it can.</summary>
    public static string? CheckArray(
        SheetVersion version,
        SheetLayout layout,
        int start,
        int count,
        int stride
    ) => CheckArray(version, ByColumn(version), layout, start, count, stride);

    private static string? CheckArray(
        SheetVersion version,
        Dictionary<int, FieldDefinition> byColumn,
        SheetLayout layout,
        int start,
        int count,
        int stride
    )
    {
        if (count < 2)
            return "an array needs at least 2 elements";
        if (stride < 1)
            return "the stride must be at least 1";
        if (ContainerOf(version, [start], out var container) is { } bad)
            return bad;
        return CheckCells(byColumn, layout, [ArrayColumns(start, count, stride)], container);
    }

    /// <summary>The longest array from <paramref name="start"/> with this stride that passes <see cref="CheckArray"/>.</summary>
    public static int DetectArrayCount(SheetVersion version, SheetLayout layout, int start, int stride)
    {
        var map = ByColumn(version);
        var n = 1;
        while (n < layout.Columns.Count && CheckArray(version, map, layout, start, n + 1, stride) == null)
            n++;
        return n;
    }

    /// <summary>Makes one array field over start, start + stride, ...; single fields on those columns are absorbed.</summary>
    public static string? MakeArray(
        SheetVersion version,
        SheetLayout layout,
        int start,
        int count,
        int stride,
        string name
    )
    {
        name = name.Trim();
        if (CheckName(name) is { } bad)
            return bad;
        if (CheckArray(version, layout, start, count, stride) is { } error)
            return error;
        ContainerOf(version, [start], out var container);
        var cols = ArrayColumns(start, count, stride);
        var absorbed = cols.Select(c => FieldAt(version, c)).OfType<FieldDefinition>().ToList();
        if (NameTaken(version, container, name, absorbed) is { } taken)
            return taken;
        var first = FieldAt(version, start);
        foreach (var f in absorbed)
            version.Fields.Remove(f);
        version.Fields.Add(
            new FieldDefinition
            {
                Column = start,
                Name = name,
                Group = container,
                Repeat = [new RepeatDimension(count, stride)],
                Converter = first?.Converter ?? ConverterInfo.None,
                Markup = MergeMarkup(absorbed),
                Comment = first?.Comment,
                ExdComment = first?.ExdComment,
            }
        );
        SortFields(version);
        RemoveEmptyGroups(version);
        return null;
    }

    /// <summary>
    /// Columns of an array of objects whose first element is at <paramref name="firstColumns"/>.
    /// Interleaved: element i of every member is <paramref name="stride"/>·i further on (one object
    /// after the other). Contiguous: each member's elements are side by side (one member array
    /// after the other).
    /// </summary>
    public static List<IReadOnlyList<int>> ObjectArrayColumns(
        IReadOnlyList<int> firstColumns,
        int count,
        int stride,
        bool contiguous
    ) =>
        firstColumns
            .Select(c => (IReadOnlyList<int>)ArrayColumns(c, count, contiguous ? 1 : stride))
            .ToList();

    public static string? CheckObjectArray(
        SheetVersion version,
        SheetLayout layout,
        IReadOnlyList<int> firstColumns,
        int count,
        int stride,
        bool contiguous
    ) => CheckObjectArray(version, ByColumn(version), layout, firstColumns, count, stride, contiguous);

    private static string? CheckObjectArray(
        SheetVersion version,
        Dictionary<int, FieldDefinition> byColumn,
        SheetLayout layout,
        IReadOnlyList<int> firstColumns,
        int count,
        int stride,
        bool contiguous
    )
    {
        if (firstColumns.Count == 0)
            return "select the columns of the first object";
        if (count < 2)
            return "an array needs at least 2 elements";
        if (!contiguous && stride < 1)
            return "the stride must be at least 1";
        if (ContainerOf(version, firstColumns, out var container) is { } bad)
            return bad;
        return CheckCells(
            byColumn,
            layout,
            ObjectArrayColumns(firstColumns, count, stride, contiguous),
            container
        );
    }

    /// <summary>The largest element count that passes <see cref="CheckObjectArray"/> (1 if none).</summary>
    public static int DetectObjectArrayCount(
        SheetVersion version,
        SheetLayout layout,
        IReadOnlyList<int> firstColumns,
        int stride,
        bool contiguous
    )
    {
        var map = ByColumn(version);
        var n = 1;
        while (
            n < layout.Columns.Count
            && CheckObjectArray(version, map, layout, firstColumns, n + 1, stride, contiguous) == null
        )
            n++;
        return n;
    }

    /// <summary>
    /// Makes an array of objects called <paramref name="name"/>: one member per selected column,
    /// named after the field there (without trailing digits) or Unknown{n}.
    /// </summary>
    public static string? MakeObjectArray(
        SheetVersion version,
        SheetLayout layout,
        IReadOnlyList<int> firstColumns,
        string name,
        int count,
        int stride,
        bool contiguous
    )
    {
        name = name.Trim();
        if (CheckName(name) is { } bad)
            return bad;
        var firsts = firstColumns.Distinct().OrderBy(c => c).ToList();
        if (CheckObjectArray(version, layout, firsts, count, stride, contiguous) is { } error)
            return error;
        ContainerOf(version, firsts, out var container);
        var members = ObjectArrayColumns(firsts, count, stride, contiguous);
        var absorbed = members
            .SelectMany(m => m)
            .Select(c => FieldAt(version, c))
            .OfType<FieldDefinition>()
            .Distinct()
            .ToList();
        if (NameTaken(version, container, name) is { } taken)
            return taken;

        var bound = new HashSet<string>(StringComparer.Ordinal);
        var var = VarNames[0];
        var path = JoinPath(container, name);
        var used = new HashSet<string>(StringComparer.Ordinal);
        var fields = new List<FieldDefinition>();
        for (var m = 0; m < firsts.Count; m++)
        {
            var first = FieldAt(version, firsts[m]);
            var baseName =
                first != null
                    ? first.Name.TrimEnd('0', '1', '2', '3', '4', '5', '6', '7', '8', '9', '_')
                    : "";
            if (baseName.Length == 0)
                baseName = $"Unknown{m}";
            var memberName = baseName;
            for (var n = 2; !used.Add(memberName); n++)
                memberName = baseName + n;
            fields.Add(
                new FieldDefinition
                {
                    Column = firsts[m],
                    Name = memberName,
                    Group = path,
                    Repeat = [new RepeatDimension(count, contiguous ? 1 : stride, var)],
                    Converter = first?.Converter ?? ConverterInfo.None,
                    Markup = MergeMarkup(
                        members[m].Select(c => FieldAt(version, c)).OfType<FieldDefinition>()
                    ),
                    Comment = first?.Comment,
                    ExdComment = first?.ExdComment,
                }
            );
        }
        foreach (var f in absorbed)
            version.Fields.Remove(f);
        version.Fields.AddRange(fields);
        ChildGroups(version, container)!
            .Add(
                new GroupDefinition
                {
                    Name = name,
                    Count = count,
                    Var = var,
                }
            );
        SortFields(version);
        RemoveEmptyGroups(version);
        return null;
    }
}

public static partial class DefinitionEdits
{
    // ---------- dropping into objects and arrays ----------

    /// <summary>
    /// Moves whole fields into the object <paramref name="path"/> (null = the row). Their columns
    /// stay. Leaving an array of objects, a field keeps its elements as a plain array.
    /// </summary>
    public static string? MoveIntoObject(
        SheetVersion version,
        IReadOnlyCollection<FieldDefinition> fields,
        string? path
    )
    {
        if (fields.Count == 0)
            return "Nothing to move.";
        if (path != null && version.FindGroup(path) == null)
            return $"No object '{path}'.";
        var chain = version.GroupChain(path);
        if (chain.Any(g => g.IsArray))
            return "Inside an array of objects every member repeats once per element; drop onto the array's header row to add an element instead.";
        var moving = fields.Where(f => f.Group != path).ToList();
        foreach (var f in moving)
            if (NameTaken(version, path, f.Name, fields) is { } taken)
                return taken;
        if (moving.GroupBy(f => f.Name).FirstOrDefault(g => g.Count() > 1) is { } dup)
            return $"Two of the fields are called '{dup.Key}'.";
        foreach (var f in moving)
        {
            foreach (var g in version.GroupChain(f.Group).Where(g => g.IsArray))
                ClearVar(f, g.Var!);
            f.Group = path;
        }
        RemoveEmptyGroups(version);
        return null;
    }

    /// <summary>Columns of the fields covering <paramref name="columns"/> must be exactly those columns.</summary>
    private static string? WholeSingles(
        Dictionary<int, FieldDefinition> byColumn,
        SheetLayout layout,
        IReadOnlyCollection<int> columns,
        string type,
        string? container
    )
    {
        foreach (var c in columns)
        {
            if (c < 0 || c >= layout.Columns.Count)
                return $"column {c} is past the end of the sheet";
            if (TypeKey(layout.Columns[c].Type) != type)
                return $"column {c} is {layout.Columns[c].Type.ToName()}, the array is {type}";
            if (byColumn.TryGetValue(c, out var f) && (f.ElementCount > 1 || f.Group != container))
                return $"column {c} belongs to '{f.Name}'"
                    + (f.ElementCount > 1 ? ", an array" : ", in another object");
        }
        return null;
    }

    /// <summary>
    /// Makes a 1-D array longer by the elements at <paramref name="columns"/>, which must continue it
    /// (right after its last element, or right before its first, at the same stride). Single fields
    /// on those columns are absorbed.
    /// </summary>
    public static string? ExtendArray(
        SheetVersion version,
        SheetLayout layout,
        FieldDefinition field,
        IReadOnlyCollection<int> columns
    )
    {
        if (field.Repeat.Count != 1)
            return $"'{field.Name}' has {field.Repeat.Count} dimensions; only a one-dimensional array can grow by dropping.";
        if (field.Repeat[0].Var != null)
            return $"'{field.Name}' is a member of an array of objects; drop onto that array's header to add an element.";
        var dim = field.Repeat[0];
        var cols = columns.Distinct().OrderBy(c => c).ToList();
        var after = Enumerable
            .Range(1, cols.Count)
            .Select(i => field.Column + (dim.Count - 1 + i) * dim.Stride)
            .ToList();
        var before = Enumerable
            .Range(1, cols.Count)
            .Select(i => field.Column - i * dim.Stride)
            .OrderBy(c => c)
            .ToList();
        var atEnd = cols.SequenceEqual(after);
        if (!atEnd && !cols.SequenceEqual(before))
            return $"'{field.Name}' covers columns {field.Column}–{field.Column + (dim.Count - 1) * dim.Stride} (stride {dim.Stride}); "
                + $"to grow it the dropped columns must be {Range(after)} or {Range(before)}.";
        var map = ByColumn(version);
        if (
            WholeSingles(map, layout, cols, TypeKey(layout.Columns[field.Column].Type), field.Group) is
            { } bad
        )
            return bad;
        foreach (
            var f in cols.Select(c => map.GetValueOrDefault(c)).OfType<FieldDefinition>().Distinct().ToList()
        )
            version.Fields.Remove(f);
        if (!atEnd)
            field.Column = cols[0];
        field.Repeat[0] = dim with { Count = dim.Count + cols.Count };
        SortFields(version);
        RemoveEmptyGroups(version);
        return null;
    }

    private static string Range(List<int> cols) => cols.Count == 1 ? $"{cols[0]}" : string.Join(", ", cols);

    /// <summary>
    /// Adds elements to an array of objects: <paramref name="columns"/> must be exactly the columns
    /// of the next element(s), where every member continues at its stride.
    /// </summary>
    public static string? ExtendObjectArray(
        SheetVersion version,
        SheetLayout layout,
        string path,
        IReadOnlyCollection<int> columns
    )
    {
        var group = version.FindGroup(path);
        if (group is not { IsArray: true })
            return $"'{path}' is not an array of objects.";
        var members = version.Fields.Where(f => Under(f.Group, path)).ToList();
        if (members.Any(f => f.Group != path || f.Repeat.Count != 1))
            return $"'{path}' has nested objects or multi-dimensional members; it cannot grow by dropping.";
        var cols = columns.Distinct().OrderBy(c => c).ToList();
        if (cols.Count % members.Count != 0)
            return $"An element of '{path}' has {members.Count} columns; {cols.Count} were dropped.";
        var k = cols.Count / members.Count;
        var expected = members
            .SelectMany(f =>
                Enumerable.Range(0, k).Select(i => f.Column + (group.Count!.Value + i) * f.Repeat[0].Stride)
            )
            .OrderBy(c => c)
            .ToList();
        if (!cols.SequenceEqual(expected))
            return $"The next element{(k > 1 ? "s" : "")} of '{path}' {(k > 1 ? "are" : "is")} columns {Range(expected)}.";
        var map = ByColumn(version);
        foreach (var f in members)
        {
            var mine = Enumerable
                .Range(0, k)
                .Select(i => f.Column + (group.Count!.Value + i) * f.Repeat[0].Stride)
                .ToList();
            if (
                WholeSingles(map, layout, mine, TypeKey(layout.Columns[f.Column].Type), ParentOf(path)) is
                { } bad
            )
                return bad;
        }
        foreach (
            var f in cols.Select(c => map.GetValueOrDefault(c)).OfType<FieldDefinition>().Distinct().ToList()
        )
            version.Fields.Remove(f);
        foreach (var f in members)
            f.Repeat[0] = f.Repeat[0] with { Count = f.Repeat[0].Count + k };
        group.Count += k;
        SortFields(version);
        RemoveEmptyGroups(version);
        return null;
    }
}

/// <summary>Marking differences from alias sources as reviewed.</summary>
public static partial class DefinitionEdits
{
    /// <summary>
    /// Marks the differences at <paramref name="columns"/> from <paramref name="source"/> as reviewed,
    /// remembering the name that source has there now (<paramref name="aliasNameAt"/>, "" for none).
    /// </summary>
    public static string? MarkReviewed(
        SheetVersion version,
        string source,
        IEnumerable<int> columns,
        Func<int, string?> aliasNameAt,
        bool unknown = false
    )
    {
        var target = unknown ? version.Unknown : version.Reviewed;
        var other = unknown ? version.Reviewed : version.Unknown;
        if (!target.TryGetValue(source, out var marks))
            target[source] = marks = [];
        var n = 0;
        foreach (var c in columns)
        {
            other.GetValueOrDefault(source)?.Remove(c);
            marks[c] = aliasNameAt(c) ?? "";
            n++;
        }
        if (marks.Count == 0)
            target.Remove(source);
        return n == 0 ? "nothing to mark" : null;
    }

    /// <summary>Removes the reviewed marks at <paramref name="columns"/> (every source if <paramref name="source"/> is null).</summary>
    public static string? ClearReviewed(SheetVersion version, string? source, IEnumerable<int> columns)
    {
        var removed = 0;
        var set = columns.ToHashSet();
        foreach (var map in new[] { version.Reviewed, version.Unknown })
        foreach (var (s, marks) in map.ToList())
        {
            if (source != null && s != source)
                continue;
            foreach (var c in set)
                if (marks.Remove(c))
                    removed++;
            if (marks.Count == 0)
                map.Remove(s);
        }
        return removed == 0 ? "no reviewed marks there" : null;
    }
}
