using SaintCoinach.Schema.Layout;
using SaintCoinach.Schema.Model;

namespace SaintCoinach.Schema.Editing;

public static partial class DefinitionEdits
{
    /// <summary>Run through EditSession so invalid layouts roll back and references follow fields.</summary>
    public static string? SetProperties(
        SheetVersion version,
        SheetLayout layout,
        string? path,
        int column,
        string name,
        string? comment,
        int? count,
        int? stride,
        int dimension = -1
    )
    {
        var limit = layout.Columns.Count;
        if (count is { } n && (n < 1 || n > limit))
            return $"Count must be between 1 and {limit}.";
        if (stride is { } s && (s == 0 || Math.Abs((long)s) > limit))
            return "Invalid stride.";
        comment = string.IsNullOrWhiteSpace(comment) ? null : comment;
        if (path != null)
        {
            if (version.FindGroup(path) is not { } group)
                return "Object not found.";
            if (group.IsArray)
            {
                if (count == null)
                    return "Enter an array count.";
                foreach (var member in version.Fields.Where(f => Under(f.Group, path)))
                {
                    var d = member.Repeat.FindIndex(r => r.Var == group.Var);
                    if (d < 0)
                        return $"Missing dimension on {member.Name}.";
                    var old = member.Repeat[d];
                    member.Repeat[d] = old with { Count = count.Value, Stride = stride ?? old.Stride };
                }
                group.Count = count;
            }
            group.Comment = comment;
            if (RenameGroup(version, path, name) is { } error)
                return error;
        }
        else
        {
            if (FieldAt(version, column) is not { } field)
                return "Field not found.";
            if (RenameField(version, field, name) is { } error)
                return error;
            field.Comment = comment;
            if (dimension >= 0)
            {
                if (
                    dimension >= field.Repeat.Count
                    || field.Repeat[dimension].Var != null
                    || count == null
                    || stride == null
                )
                    return "Edit bound dimensions on their object.";
                field.Repeat[dimension] = new RepeatDimension(count.Value, stride.Value);
            }
        }
        foreach (var field in version.Fields)
        {
            long size = 1;
            foreach (var dim in field.Repeat)
                if ((size *= dim.Count) > limit)
                    return $"Array '{field.Name}' exceeds the sheet.";
        }
        return DefinitionResolver
            .ValidateDetailed(layout.Name, version, layout)
            .FirstOrDefault(i => i.Blocking)
            ?.Message;
    }
}
