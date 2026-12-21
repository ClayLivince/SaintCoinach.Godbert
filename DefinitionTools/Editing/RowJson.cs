using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using SaintCoinach.Schema.Model;

namespace SaintCoinach.Schema.Editing;

/// <summary>
/// One row as the object a definition makes of it: flat names such as "ItemDisposed.Item" or
/// "Params[2].Value" become nested objects and arrays. Works for any source (ours, EXDSchema,
/// legacy SC), since all of them come down to one flat name per column. Names that are not
/// paths ("Item{Disposed}") stay as plain keys; unnamed columns appear as "#12".
/// </summary>
public static partial class RowJson
{
    private static readonly JsonSerializerOptions Indented = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    [GeneratedRegex(@"^([^\[\].]+)((?:\[\d+\])*)$")]
    private static partial Regex PartRegex();

    [GeneratedRegex(@"\[(\d+)\]")]
    private static partial Regex IndexRegex();

    /// <param name="names">Flat name per column (null = unnamed).</param>
    /// <param name="value">The row's value in a column.</param>
    public static JsonObject Build(
        int columnCount,
        Func<int, string?> names,
        Func<int, object?> value,
        bool includeUnnamed = true
    )
    {
        var root = new JsonObject();
        for (var c = 0; c < columnCount; c++)
        {
            var name = names(c);
            var node = ToNode(value(c));
            if (name == null)
            {
                if (includeUnnamed)
                    root[$"#{c}"] = node;
                continue;
            }
            if (!TryPlace(root, name, node))
                root[Unique(root, name)] = node; // not a path, or clashes with what is there
        }
        return root;
    }

    public static string ToText(JsonNode node) => node.ToJsonString(Indented);

    private static bool TryPlace(JsonObject root, string name, JsonNode? node)
    {
        var parts = name.Split('.');
        var steps = new List<(string Key, int[] Index)>();
        foreach (var part in parts)
        {
            var m = PartRegex().Match(part);
            if (!m.Success)
                return false;
            steps.Add(
                (
                    m.Groups[1].Value,
                    IndexRegex()
                        .Matches(m.Groups[2].Value)
                        .Select(x =>
                            int.Parse(x.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture)
                        )
                        .ToArray()
                )
            );
        }

        // walk without changing anything first, so a clash leaves the tree as it was
        if (!Fits(root, steps, 0))
            return false;
        JsonNode container = root;
        for (var s = 0; s < steps.Count; s++)
        {
            var (key, index) = steps[s];
            var last = s == steps.Count - 1;
            var obj = (JsonObject)container;
            if (index.Length == 0)
            {
                if (last)
                {
                    obj[key] = node;
                    return true;
                }
                if (obj[key] is not JsonObject next)
                    obj[key] = next = new JsonObject();
                container = next;
                continue;
            }
            if (obj[key] is not JsonArray array)
                obj[key] = array = new JsonArray();
            for (var d = 0; d < index.Length; d++)
            {
                while (array.Count <= index[d])
                    array.Add(null);
                var lastDim = d == index.Length - 1;
                if (lastDim && last)
                {
                    array[index[d]] = node;
                    return true;
                }
                if (lastDim)
                {
                    if (array[index[d]] is not JsonObject element)
                        array[index[d]] = element = new JsonObject();
                    container = element;
                }
                else
                {
                    if (array[index[d]] is not JsonArray inner)
                        array[index[d]] = inner = new JsonArray();
                    array = inner;
                }
            }
        }
        return true;
    }

    /// <summary>True if the path can be placed: nothing on the way is a value of another kind.</summary>
    private static bool Fits(JsonNode? at, List<(string Key, int[] Index)> steps, int s)
    {
        if (s == steps.Count)
            return at == null; // the spot itself must be free
        if (at is not JsonObject obj)
            return at == null;
        var (key, index) = steps[s];
        var child = obj[key];
        if (index.Length == 0)
            return s == steps.Count - 1
                ? child == null && !obj.ContainsKey(key)
                : child == null && !obj.ContainsKey(key) || child is JsonObject && Fits(child, steps, s + 1);
        JsonNode? cur = child;
        if (cur != null && cur is not JsonArray)
            return false;
        for (var d = 0; d < index.Length; d++)
        {
            if (cur == null)
                return true;
            var array = (JsonArray)cur;
            var next = index[d] < array.Count ? array[index[d]] : null;
            if (d < index.Length - 1)
            {
                if (next != null && next is not JsonArray)
                    return false;
                cur = next;
            }
            else if (s == steps.Count - 1)
                return next == null;
            else
                return next == null || next is JsonObject && Fits(next, steps, s + 1);
        }
        return true;
    }

    private static string Unique(JsonObject obj, string name)
    {
        var key = name;
        for (var n = 2; obj.ContainsKey(key); n++)
            key = $"{name} ({n})";
        return key;
    }

    private static JsonNode? ToNode(object? value) =>
        value switch
        {
            null => null,
            string s => JsonValue.Create(s),
            bool b => JsonValue.Create(b),
            byte x => JsonValue.Create(x),
            sbyte x => JsonValue.Create(x),
            short x => JsonValue.Create(x),
            ushort x => JsonValue.Create(x),
            int x => JsonValue.Create(x),
            uint x => JsonValue.Create(x),
            long x => JsonValue.Create(x),
            ulong x => JsonValue.Create(x),
            float x => float.IsFinite(x)
                ? JsonValue.Create(x)
                : JsonValue.Create(x.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            double x => double.IsFinite(x)
                ? JsonValue.Create(x)
                : JsonValue.Create(x.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            _ => JsonValue.Create(value.ToString()),
        };
}
