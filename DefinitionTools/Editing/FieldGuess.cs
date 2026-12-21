using System.Globalization;
using SaintCoinach.Schema.GameData;
using SaintCoinach.Schema.Model;

namespace SaintCoinach.Schema.Editing;

public sealed class FieldGuess
{
    public sealed record Value(object Raw, int Count);

    public sealed record Match(int Hits, int Total, string? Missing);

    private readonly ExcelTable table;
    private readonly Dictionary<object, List<(int Row, int Column)>> occurrences = [];
    private readonly Dictionary<int, string> paths = [];

    private sealed record Scope(string Path, List<(string Name, int Column)> Members);

    private readonly Scope whole = new("", []);
    private readonly Dictionary<int, Scope> objects = [];
    public IReadOnlyList<Value> Values { get; }

    public static string Text(object value) =>
        value switch
        {
            float f => f.ToString("R", CultureInfo.InvariantCulture),
            string s => System.Text.Json.JsonSerializer.Serialize(s, StringOptions),
            _ => CellFormatter.FormatRaw(value),
        };

    private static readonly System.Text.Json.JsonSerializerOptions StringOptions = new()
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public FieldGuess(ExcelTable table, SheetVersion version, FieldDefinition field, CancellationToken token)
    {
        this.table = table;
        var scopes = new Dictionary<string, Scope>();
        foreach (var (index, column) in field.Elements())
        {
            var path = version.FlatName(field, index);
            paths[column] = path;
            if (field.Group == null)
                continue;
            // FlatName consumes bound dimensions in the object path, not in the leaf name.
            var end = 0;
            foreach (var part in field.Group.Split('/'))
                end = path.IndexOf('.', end) + 1;
            var prefix = path[..end];
            if (!scopes.TryGetValue(prefix, out var scope))
                scopes[prefix] = scope = new Scope(prefix.TrimEnd('.'), []);
            objects[column] = scope;
        }
        var headers = new string?[table.ColumnCount];
        foreach (var other in version.Fields)
        foreach (var (index, column) in other.Elements())
        {
            token.ThrowIfCancellationRequested();
            if (column < 0 || column >= table.ColumnCount)
                continue;
            var path = headers[column] = version.FlatName(other, index);
            for (var i = path.IndexOf('.'); i >= 0; i = path.IndexOf('.', i + 1))
                if (scopes.TryGetValue(path[..(i + 1)], out var scope))
                    scope.Members.Add((path[(i + 1)..], column));
        }
        for (var c = 0; c < headers.Length; c++)
            whole.Members.Add((headers[c] ?? $"Column{c}", c));
        for (var row = 0; row < table.RowCount; row++)
        {
            token.ThrowIfCancellationRequested();
            foreach (var c in paths.Keys)
            {
                var raw = table.Get(row, c) ?? "";
                if (!occurrences.TryGetValue(raw, out var rows))
                    occurrences[raw] = rows = [];
                rows.Add((row, c));
            }
        }
        Values = occurrences
            .Select(p => new Value(p.Key, p.Value.Count))
            .OrderByDescending(v => v.Count)
            .ToList();
    }

    public sealed class Comparison
    {
        public sealed record Entry(int Row, string ObjectPath, int[] Columns);

        public required List<Entry> Rows { get; init; }
        public required string[] Headers { get; init; }
        public required string[] Shared { get; init; }

        public int Column(int row, int col) => Rows[row].Columns[col];
    }

    public Comparison Compare(
        Value value,
        bool wholeRows,
        CancellationToken token,
        CellFormatter? formatter = null
    )
    {
        var entries = new List<Comparison.Entry>();
        var seen = new HashSet<(int, Scope)>();
        var layouts = new Dictionary<Scope, int[]>();
        string[]? names = null;
        foreach (var (row, c) in occurrences[value.Raw])
        {
            token.ThrowIfCancellationRequested();
            var scope = wholeRows || objects.Count == 0 ? whole : objects[c];
            if (!seen.Add((row, scope)))
                continue;
            if (!layouts.TryGetValue(scope, out var columns))
            {
                names ??= scope.Members.Select(m => m.Name).ToArray();
                if (scope.Members.Select(m => m.Name).SequenceEqual(names))
                    columns = scope.Members.Select(m => m.Column).ToArray();
                else
                {
                    var byName = scope.Members.ToDictionary(m => m.Name, m => m.Column);
                    columns = names.Select(n => byName[n]).ToArray();
                }
                layouts.Add(scope, columns);
            }
            entries.Add(new(row, scope.Path, columns));
        }

        var shared = new List<string>();
        var varying = new List<int>();
        var first = entries[0];
        for (var i = 0; i < first.Columns.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            var raw = table.Get(first.Row, first.Columns[i]);
            var display = formatter?.Format(first.Row, first.Columns[i]) ?? Text(raw ?? "");
            var conditional = formatter?.IsConditional(first.Columns[i]) == true;
            var same = true;
            for (var j = 1; j < entries.Count; j++)
            {
                if ((j & 1023) == 0)
                    token.ThrowIfCancellationRequested();
                var entry = entries[j];
                var col = entry.Columns[i];
                if (
                    Equals(raw, table.Get(entry.Row, col))
                    && (!conditional || formatter!.Format(entry.Row, col) == display)
                )
                    continue;
                same = false;
                break;
            }
            if (same)
                shared.Add($"{names![i]} = {display}");
            else
                varying.Add(i);
        }
        // All entries from one object position share the same physical column map.
        foreach (var columns in layouts.Values)
            for (var i = 0; i < varying.Count; i++)
                columns[i] = columns[varying[i]];
        return new Comparison
        {
            Rows = entries,
            Headers = varying.Select(i => names![i]).ToArray(),
            Shared = shared.ToArray(),
        };
    }

    public sealed record Branch(int Key, int Occurrences, Match Match);

    public IReadOnlyList<Branch> CheckMap(
        string switchName,
        ExcelTable target,
        bool skipZero,
        CancellationToken token,
        int? targetColumn = null
    )
    {
        var byName = whole.Members.ToLookup(m => m.Name, m => m.Column, StringComparer.Ordinal);
        var switches = new Dictionary<int, int>();
        foreach (var (column, path) in paths)
        {
            var candidates = byName[switchName].ToArray();
            var i = path.LastIndexOf('.');
            if (candidates.Length == 0 && i >= 0)
                candidates = byName[path[..(i + 1)] + switchName].ToArray();
            if (candidates.Length != 1 || candidates[0] == column)
                throw new ArgumentException($"Choose a unique root or sibling switch for {path}.");
            switches[column] = candidates[0];
        }
        var groups = new SortedDictionary<int, (HashSet<object> Values, int Count)>();
        foreach (var (raw, positions) in occurrences)
        {
            if (skipZero && CellFormatter.TryKey(raw, out var zero) && zero == 0)
                continue;
            foreach (var (row, column) in positions)
            {
                token.ThrowIfCancellationRequested();
                if (
                    !CellFormatter.TryKey(table.Get(row, switches[column]), out var key)
                    || key > int.MaxValue
                )
                    throw new ArgumentException("Switch values must be non-negative 32-bit integers.");
                if (!groups.TryGetValue((int)key, out var group))
                    group = ([], 0);
                group.Values.Add(raw);
                groups[(int)key] = (group.Values, group.Count + 1);
            }
        }
        HashSet<uint>? keys = null;
        if (targetColumn is int col)
        {
            keys = [];
            for (int i = 0; i < target.RowCount; i++)
            {
                token.ThrowIfCancellationRequested();
                if (CellFormatter.TryKey(target.Get(i, col), out var key) && key != 0)
                    keys.Add(key);
            }
        }
        return groups
            .Select(g => new Branch(
                g.Key,
                g.Value.Count,
                CheckIds(g.Value.Values, target, false, token, keys)
            ))
            .ToList();
    }

    public Match Check(ExcelTable target, bool skipZero, CancellationToken token) =>
        CheckIds(Values.Select(v => v.Raw), target, skipZero, token);

    private static Match CheckIds(
        IEnumerable<object> values,
        ExcelTable target,
        bool skipZero,
        CancellationToken token,
        HashSet<uint>? keys = null
    )
    {
        int hits = 0,
            total = 0;
        string? missing = null;
        foreach (var raw in values)
        {
            token.ThrowIfCancellationRequested();
            var valid = raw is byte or sbyte or short or ushort or int or uint or long or ulong;
            var key = valid ? Convert.ToDecimal(raw, CultureInfo.InvariantCulture) : -1m;
            if (skipZero && key == 0)
                continue;
            total++;
            if (
                key >= 0
                && key <= uint.MaxValue
                && (keys?.Contains((uint)key) ?? (target.FindRow((uint)key) >= 0))
            )
                hits++;
            else
                missing ??= Text(raw);
        }
        return new(hits, total, missing);
    }
}
