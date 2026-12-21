using SaintCoinach.Schema.Model;

namespace SaintCoinach.Schema.Editing;

/// <summary>
/// Edits on one <see cref="SheetVersion"/>. Every method checks first and returns an error message
/// without touching the version, or applies the whole edit and returns null.
/// </summary>
public static partial class DefinitionEdits
{
    // ---------- names, converters, comments ----------

    public static string? RenameField(SheetVersion version, FieldDefinition field, string newName)
    {
        newName = newName.Trim();
        if (newName.Length == 0)
            return "A name cannot be empty (delete the field instead).";
        if (CheckName(newName) is { } bad)
            return bad;
        if (newName == field.Name)
            return null;
        if (NameTaken(version, field.Group, newName, [field]) is { } taken)
            return taken;
        field.Name = newName;
        return null;
    }

    /// <summary>Gives an unnamed column a single-column field.</summary>
    public static string? NameColumn(SheetVersion version, int column, string name, int columnCount)
    {
        if (column < 0 || column >= columnCount)
            return $"Column {column} is outside the sheet.";
        if (FieldAt(version, column) is { } existing)
            return $"Column {column} already belongs to '{existing.Name}'.";
        name = name.Trim();
        if (CheckName(name) is { } bad)
            return bad;
        if (NameTaken(version, null, name) is { } taken)
            return taken;
        version.Fields.Add(new FieldDefinition { Column = column, Name = name });
        SortFields(version);
        return null;
    }

    public static string? SetConverter(
        SheetVersion version,
        FieldDefinition field,
        string text,
        IReadOnlySet<string> knownSheets
    )
    {
        if (!ConverterText.TryParse(text, out var converter, out var error))
            return error;
        if (
            converter.AllTargets is { } targets
            && targets.FirstOrDefault(t => !knownSheets.Contains(t)) is { } unknown
        )
            return $"There is no sheet called '{unknown}' in this client.";
        field.Converter = converter;
        return null;
    }

    public static string? SetComment(FieldDefinition field, string? comment)
    {
        field.Comment = string.IsNullOrWhiteSpace(comment) ? null : comment.Trim();
        return null;
    }

    /// <summary>Sets the default column to the flat name of a column (or clears it with null).</summary>
    public static string? SetDefaultColumn(SheetVersion version, string? flatName)
    {
        version.DefaultColumn = flatName;
        return null;
    }

    public static string? DeleteField(SheetVersion version, FieldDefinition field)
    {
        if (!version.Fields.Remove(field))
            return "The field is not part of this definition.";
        RemoveEmptyGroups(version);
        return null;
    }

    // ---------- moving definitions over columns ----------

    /// <summary>
    /// Moves whole fields by <paramref name="delta"/> columns, e.g. to fix a definition that is
    /// off by one. The fields must stay inside the sheet and must not land on columns of fields
    /// that are not moving.
    /// </summary>
    public static string? ShiftFields(
        SheetVersion version,
        IReadOnlyCollection<FieldDefinition> fields,
        int delta,
        int columnCount
    )
    {
        if (fields.Count == 0 || delta == 0)
            return null;
        var moving = fields.ToHashSet();
        var occupied = new Dictionary<int, string>();
        foreach (var f in version.Fields.Where(f => !moving.Contains(f)))
        foreach (var (_, c) in f.Elements())
            occupied[c] = f.Name;
        foreach (var f in moving)
        foreach (var (_, c) in f.Elements())
        {
            var target = c + delta;
            if (target < 0 || target >= columnCount)
                return $"'{f.Name}' would move outside the sheet (column {target}).";
            if (occupied.TryGetValue(target, out var other))
                return $"'{f.Name}' would land on column {target}, which belongs to '{other}'. Move or delete that first.";
        }
        foreach (var f in moving)
            f.Column += delta;
        SortFields(version);
        return null;
    }

    /// <summary>
    /// Opens an empty column at <paramref name="column"/>: every field from there on moves one
    /// column to the right. Fails if a repeat spans the gap or the last field would fall off the end.
    /// </summary>
    public static string? InsertSlot(SheetVersion version, int column, int columnCount)
    {
        var after = new List<FieldDefinition>();
        foreach (var f in version.Fields)
        {
            var cols = f.Elements().Select(e => e.Column).ToList();
            if (cols.All(c => c < column))
                continue;
            if (cols.Any(c => c < column))
                return $"'{f.Name}' spans column {column}; split the repeat first.";
            after.Add(f);
        }
        if (after.SelectMany(f => f.Elements()).Any(e => e.Column + 1 >= columnCount))
            return "The last named column would fall off the end of the sheet; delete a slot near the end first.";
        foreach (var f in after)
            f.Column += 1;
        return null;
    }

    /// <summary>
    /// Removes the definition at <paramref name="column"/> (a single-column field, or nothing if
    /// the column is unnamed) and moves every later field one column to the left.
    /// </summary>
    public static string? DeleteSlot(SheetVersion version, int column, int columnCount)
    {
        var here = FieldAt(version, column);
        if (here != null && here.ElementCount > 1)
            return $"Column {column} is part of the repeat '{here.Name}'; split it first.";
        var after = new List<FieldDefinition>();
        foreach (var f in version.Fields.Where(f => f != here))
        {
            var cols = f.Elements().Select(e => e.Column).ToList();
            if (cols.All(c => c < column))
                continue;
            if (cols.Any(c => c < column))
                return $"'{f.Name}' spans column {column}; split the repeat first.";
            after.Add(f);
        }
        if (here != null)
            DeleteField(version, here);
        foreach (var f in after)
            f.Column -= 1;
        return null;
    }

    // ---------- helpers ----------

    public static FieldDefinition? FieldAt(SheetVersion version, int column) =>
        version.Fields.FirstOrDefault(f => f.Elements().Any(e => e.Column == column));

    /// <summary>
    /// Runs an edit and keeps the default column and the switch columns of conditional links
    /// pointing at the same element: renamed, moved into an object or restacked, they get the
    /// element's new flat name; if the element is gone, whatever now covers its column.
    /// </summary>
    public static string? KeepReferences(SheetVersion version, Func<SheetVersion, string?> edit)
    {
        var before = version.FlatElements().ToList();
        var refs = new List<(Action<string?> Set, FieldDefinition Field, int[] Index, int Column)>();
        void Track(string? name, Action<string?> set)
        {
            var e = before.FirstOrDefault(x => x.Name == name);
            if (name != null && e.Field != null)
                refs.Add((set, e.Field, e.Index, e.Column));
        }
        Track(version.DefaultColumn, n => version.DefaultColumn = n);
        foreach (var owner in version.Fields)
            Track(
                owner.Converter.SwitchColumn,
                n =>
                {
                    if (n != null)
                        owner.Converter = owner.Converter with { SwitchColumn = n };
                }
            );

        var error = edit(version);
        if (error != null)
            return error;
        foreach (var (set, field, index, column) in refs)
        {
            string? name;
            if (
                version.Fields.Contains(field)
                && index.Length == field.Repeat.Count
                && index.Select((x, d) => x < field.Repeat[d].Count).All(b => b)
            )
                name = version.FlatName(field, index);
            else
            {
                var e = version.FlatElements().FirstOrDefault(x => x.Column == column);
                name = e.Field == null ? null : e.Name;
            }
            set(name);
        }
        return null;
    }

    /// <summary>Whether <paramref name="name"/> is free in the object <paramref name="container"/> (null = the row).</summary>
    public static string? NameTaken(
        SheetVersion version,
        string? container,
        string name,
        IReadOnlyCollection<FieldDefinition>? exceptFields = null,
        IReadOnlyCollection<GroupDefinition>? exceptGroups = null
    )
    {
        if (
            version.Fields.FirstOrDefault(f =>
                f.Group == container && f.Name == name && exceptFields?.Contains(f) != true
            ) is
            { } existing
        )
            return $"{Where(container)} already has a field called '{name}' at column #{existing.Column}.";
        if (
            ChildGroups(version, container)?.Any(g => g.Name == name && exceptGroups?.Contains(g) != true)
            == true
        )
            return $"{Where(container)} already has an object called '{name}'.";
        return null;
    }

    private static string Where(string? container) => container == null ? "The row" : $"'{container}'";

    /// <summary>Objects directly inside <paramref name="container"/> (null = the row); null if there is no such object.</summary>
    public static List<GroupDefinition>? ChildGroups(SheetVersion version, string? container) =>
        container == null ? version.Groups : version.FindGroup(container)?.Groups;

    /// <summary>True if a field in object <paramref name="group"/> is inside <paramref name="path"/> (directly or deeper).</summary>
    public static bool Under(string? group, string path) =>
        group != null && (group == path || group.StartsWith(path + "/", StringComparison.Ordinal));

    public static string? ParentOf(string path) => path.Contains('/') ? path[..path.LastIndexOf('/')] : null;

    public static string JoinPath(string? parent, string name) => parent == null ? name : $"{parent}/{name}";

    /// <summary>Removes objects with no field inside them.</summary>
    public static void RemoveEmptyGroups(SheetVersion version) => Prune(version, version.Groups, null);

    private static void Prune(SheetVersion version, List<GroupDefinition> groups, string? parent)
    {
        foreach (var g in groups.ToList())
        {
            var path = JoinPath(parent, g.Name);
            Prune(version, g.Groups, path);
            if (!version.Fields.Any(f => Under(f.Group, path)))
                groups.Remove(g);
        }
    }

    private static void SortFields(SheetVersion version) =>
        version.Fields.Sort((a, b) => a.Column.CompareTo(b.Column));
}
