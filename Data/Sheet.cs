using System.Text;
using Godbert.Workspace;
using ParentRow = SaintCoinach.Ex.Variant2.DataRow;

namespace Godbert.Data;

sealed partial class Sheet
{
    readonly IDataSheet<IDataRow> data;
    readonly DefinedSheet? defined;
    public readonly string Name;
    public readonly string Status;
    public readonly Field[] Fields;
    public readonly RowKey[] Keys;

    internal static (
        IDataSheet<IDataRow> Data,
        DefinedSheet? Definition,
        Dictionary<int, string> Names,
        string Status
    ) Bind(Session session, string name)
    {
        var gameData = session.GameData;
        var data = gameData.GetRawSheet(name);
        var names = new Dictionary<int, string>();
        DefinedSheet? definition = null;
        string status;
        try
        {
            status = gameData.CheckSheet(name).Status.ToString();
            if (gameData.CanReadSheet(name))
            {
                definition = gameData.GetDefinedSheet(name);
                foreach (var field in definition.Fields)
                    names.TryAdd(definition.GetColumnIndex(field), field);
                if (definition.IsInferred)
                    status += " · " + string.Format(UiText.Data_InferredFieldsCount, names.Count);
            }
        }
        catch (Exception error) when (error is not (OperationCanceledException or OutOfMemoryException))
        {
            status = string.Format(UiText.Data_RawColumnsError, error.Message);
            Settings.Log($"{name}: {error.Message}");
        }
        if (data.Language != Language.None && data.Language != session.Language)
            status += " · " + string.Format(UiText.Data_LanguageFallback, data.Language);
        return (data, definition, names, status);
    }

    public Sheet(Session s, string name, CancellationToken ct)
    {
        Name = name;
        var binding = Bind(s, name);
        data = binding.Data;
        defined = binding.Definition;
        Status = binding.Status;
        var names = binding.Names;
        var pages = data.Header.DataFileRanges.ToArray();
        int present = pages.Length - data.Header.MissingPages(s.Packs, data.Language);
        if (present < pages.Length)
            Status += string.Format(UiText.Data_PartialEXDPages, present, pages.Length);
        Fields = data
            .Header.Columns.Select(c =>
            {
                var name = names.GetValueOrDefault(c.Index);
                return new Field(
                    c.Index,
                    name == null ? $"#{c.Index}" : (defined?.IsInferred == true ? "~" : "") + name,
                    c.Offset,
                    c.ValueType,
                    name != null && defined?.IsIcon(name) == true,
                    name != null && HasIcon(defined?.LinkTarget(name))
                );
            })
            .ToArray();
        Keys = ClientInventory
            .Keys(data, ct)
            .OrderBy(k => k.Row)
            .Select(k => new RowKey(k.Row, k.Sub))
            .ToArray();
    }

    static bool HasIcon(string? name) => name is "Item" or "Action" or "Quest" or "Status";

    static int? Badge(DefinedValue link)
    {
        try
        {
            return link.Sheet.Name switch
            {
                nameof(Xiv.Quest) => link.AsRow<Xiv.Quest>()?.EventIconId(),
                nameof(Xiv.Item) => link.AsRow<Xiv.Item>()?.Icon?.Id,
                nameof(Xiv.Action) => link.AsRow<Xiv.Action>()?.Icon?.Id,
                nameof(Xiv.Status) => link.AsRow<Xiv.Status>()?.Icon?.Id,
                _ => null,
            };
        }
        catch (Exception e) when (e is not (OutOfMemoryException or OperationCanceledException)) { }
        return null;
    }

    static string LinkText(DefinedValue link)
    {
        try
        {
            var name = link.DefaultField?.Raw?.ToString();
            if (!string.IsNullOrWhiteSpace(name))
                return name;
        }
        catch (Exception e) when (e is not (OutOfMemoryException or OperationCanceledException)) { }
        return $"#{link.Sheet.Name} {link.RowId}";
    }

    static string Display(object? o) =>
        o switch
        {
            null => "",
            IconReference ic => string.Format(UiText.Common_IconNumber, ic.Id),
            DefinedValue v => LinkText(v),
            _ => o.ToString() ?? "",
        };

    public Cell Read(RowKey k, Field f, bool raw, bool decorate = false)
    {
        string source = "";
        try
        {
            var row = data[k.Row];
            if (k.Sub is int sub)
                row = ((ParentRow)row).GetSubRow(sub);
            source = Display(row.GetRaw(f.Column));
            if (defined == null || f.Name.StartsWith('#'))
                return new(source, source);
            if (raw)
                return new(source, source);
            var value = (k.Sub is int i ? defined[k.Row, i] : defined[k.Row])[
                defined.IsInferred ? f.Name[1..] : f.Name
            ].Value;
            string txt = Display(value);
            return value switch
            {
                DefinedValue v => new(txt, source, v.Sheet.Name, v.RowId, Badge: decorate ? Badge(v) : null),
                IconReference ic => new(txt, source, Icon: ic),
                _ => new(txt, source),
            };
        }
        catch (Exception e)
        {
            return new(source + "  ⚠ " + ErrorMessage(e), source, Failed: true);
        }
    }

    public RowKey[] Search(string q, Field[] fields, bool raw, CancellationToken ct)
    {
        if (q.Length == 0)
            return Keys;
        if (
            q[0] == '#'
            && q[1..].Split('.') is [var parent, var child]
            && int.TryParse(parent, out int rowId)
            && int.TryParse(child, out int subId)
        )
            return Keys.Where(k => k.Row == rowId && k.Sub == subId).ToArray();
        if (q[0] == '#' && int.TryParse(q[1..], out int key))
            return Keys.Where(k => k.Row == key).ToArray();
        var found = new List<RowKey>();
        foreach (var k in Keys)
        {
            ct.ThrowIfCancellationRequested();
            if (
                k.ToString() == q
                || fields.Any(f => Read(k, f, raw).Text.Contains(q, StringComparison.OrdinalIgnoreCase))
            )
                found.Add(k);
        }
        return found.ToArray();
    }

    public void Export(string file, RowKey[] rows, Field[] fields, bool raw, CancellationToken ct)
    {
        static string Quote(string text) => "\"" + text.Replace("\"", "\"\"") + "\"";
        string temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var writer = new StreamWriter(temp, false, new UTF8Encoding(true)))
            {
                writer.WriteLine("Key," + string.Join(',', fields.Select(f => Quote(f.Name))));
                foreach (var k in rows)
                {
                    ct.ThrowIfCancellationRequested();
                    writer.WriteLine(
                        k + "," + string.Join(',', fields.Select(f => Quote(Read(k, f, raw).Text)))
                    );
                }
            }
            File.Move(temp, file, true);
        }
        finally
        {
            if (File.Exists(temp))
                File.Delete(temp);
        }
    }
}
