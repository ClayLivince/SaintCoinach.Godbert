using System.Text.RegularExpressions;
using SaintCoinach.Schema.Model;

namespace SaintCoinach.Schema.Editing;

/// <summary>
/// Finds arrays that are really the members of one array of objects and groups them, in this
/// order: first by a repeating cycle of columns (arrays with the same count and stride whose
/// first elements fall within one stride: Item, Quantity, Level, Item, Quantity, Level ...), then
/// by arrays that follow each other (stride 1, same count, each starting where the previous ends:
/// Item × n, then Quantity × n). Anything else stays separate arrays. Names come from the
/// members' common prefix and are left for a person to check (a review note per object).
/// </summary>
public static partial class ObjectInference
{
    [GeneratedRegex(@"[A-Z]+(?![a-z])|[A-Z]?[a-z]+|\d+")]
    private static partial Regex WordRegex();

    /// <summary>
    /// Groups what it can in <paramref name="version"/>, among <paramref name="only"/> if given
    /// (the fields of the selected rows); returns one line per object made.
    /// </summary>
    public static List<string> Apply(SheetVersion version, IReadOnlyCollection<FieldDefinition>? only = null)
    {
        var made = new List<string>();
        // plain 1-D arrays outside any array of objects
        var candidates = version
            .Fields.Where(f => only == null || only.Contains(f))
            .Where(f =>
                f.Repeat.Count == 1
                && f.Repeat[0].Var == null
                && f.Repeat[0].Count >= 2
                && !version.GroupChain(f.Group).Any(g => g.IsArray)
            )
            .ToList();
        foreach (var bucket in candidates.GroupBy(f => (f.Group, f.Repeat[0].Count)).ToList())
        {
            var left = bucket.OrderBy(f => f.Column).ToList();

            // 1. a cycle of columns: same stride (> 1), first elements within one stride
            foreach (
                var byStride in left.Where(f => f.Repeat[0].Stride > 1)
                    .GroupBy(f => f.Repeat[0].Stride)
                    .ToList()
            )
            {
                var pool = byStride.OrderBy(f => f.Column).ToList();
                while (pool.Count > 0)
                {
                    var first = pool[0];
                    var set = pool.Where(f => f.Column < first.Column + byStride.Key).ToList();
                    pool.RemoveAll(set.Contains);
                    if (set.Count < 2)
                        continue;
                    if (Group(version, set, $"one object every {byStride.Key} columns") is { } line)
                        made.Add(line);
                    left.RemoveAll(set.Contains);
                }
            }

            // 2. arrays one after another: stride 1, each starting where the previous one ends
            var run = new List<FieldDefinition>();
            void Flush()
            {
                if (
                    run.Count >= 2
                    && Group(version, run.ToList(), "one member array after another") is { } line
                )
                    made.Add(line);
                run.Clear();
            }
            foreach (var f in left.Where(f => f.Repeat[0].Stride == 1).OrderBy(f => f.Column))
            {
                if (run.Count > 0 && run[^1].Column + run[^1].Repeat[0].Count != f.Column)
                    Flush();
                run.Add(f);
            }
            Flush();
        }
        return made;
    }

    private static string? Group(SheetVersion version, List<FieldDefinition> members, string how)
    {
        var container = members[0].Group;
        var words = members.Select(m => WordRegex().Matches(m.Name).Select(x => x.Value).ToList()).ToList();
        var prefix = 0;
        while (words.All(w => w.Count > prefix && w[prefix] == words[0][prefix]))
            prefix++;
        var common = string.Concat(words[0].Take(prefix));
        var name =
            prefix == 0 || common.StartsWith("Unknown", StringComparison.Ordinal) || common.All(char.IsDigit)
                ? $"Object{members[0].Column}"
            : common.EndsWith('s') ? common
            : common + "s";
        var baseName = name;
        for (var n = 2; DefinitionEdits.NameTaken(version, container, name) != null; n++)
            name = baseName + n;

        var before = string.Join(", ", members.Select(m => m.Name));
        if (DefinitionEdits.CreateObjectArray(version, members, name) != null)
            return null;
        // members lose the prefix the object now carries: Items[i].Quantity, not Items[i].ItemQuantity
        for (var i = 0; i < members.Count; i++)
        {
            members[i].BeforeGrouping = members[i].Name;
            var rest = string.Concat(words[i].Skip(prefix));
            if (prefix > 0 && rest.Length > 0 && !char.IsDigit(rest[0]))
                DefinitionEdits.RenameField(version, members[i], rest);
        }
        var path = DefinitionEdits.JoinPath(container, name).Replace('/', '.');
        return $"Made the array of objects '{path}[{members[0].Repeat.First(r => r.Var != null).Count}]' "
            + $"from {before} ({how}): check the object and member names.";
    }
}
