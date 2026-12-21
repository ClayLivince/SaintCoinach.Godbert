using System.Text;
using SaintCoinach.Schema.GameData;
using YamlDotNet.RepresentationModel;

namespace SaintCoinach.Schema.Layout;

/// <summary>
/// Column layouts of every top-level sheet of one client (or of a columns.yml file).
/// The columns.yml format is the one EXDTooler's export-columns writes, so files from
/// EXDSchema's ver/* branches can be read directly.
/// </summary>
public sealed class LayoutSet
{
    public string? Version { get; init; }
    public IReadOnlyDictionary<string, SheetLayout> Sheets { get; }

    public LayoutSet(IEnumerable<SheetLayout> sheets, string? version = null)
    {
        Sheets = sheets.ToDictionary(s => s.Name, StringComparer.Ordinal);
        Version = version;
    }

    public static LayoutSet FromGame(
        GameExcel excel,
        bool includeNested = false,
        Action<string>? warning = null
    )
    {
        var layouts = new List<SheetLayout>();
        foreach (var name in includeNested ? excel.AllSheetNames : excel.SheetNames)
        {
            try
            {
                var header = excel.GetHeader(name);
                if (header != null)
                    layouts.Add(SheetLayout.FromHeader(header));
            }
            catch (Exception e)
                when (warning != null && e is not (OperationCanceledException or OutOfMemoryException))
            {
                warning($"{name}: {e.Message}");
            }
        }
        return new LayoutSet(layouts, excel.GameVersion);
    }

    public static LayoutSet FromColumnsFile(string path)
    {
        var yaml = new YamlStream();
        using (var reader = File.OpenText(path))
            yaml.Load(reader);
        var root = (YamlMappingNode)yaml.Documents[0].RootNode;
        var layouts = new List<SheetLayout>();
        foreach (var (keyNode, valueNode) in root.Children)
        {
            var key = ((YamlScalarNode)keyNode).Value!;
            var isSubrow = key.EndsWith("@Subrow", StringComparison.Ordinal);
            var name = isSubrow ? key[..^"@Subrow".Length] : key;
            var columns = new List<ExcelColumn>();
            if (valueNode is YamlSequenceNode seq)
            {
                foreach (YamlMappingNode col in seq.Children)
                {
                    var type = ColumnTypeNames.Parse(
                        ((YamlScalarNode)col.Children[new YamlScalarNode("type")]).Value!
                    );
                    var offset = ushort.Parse(
                        ((YamlScalarNode)col.Children[new YamlScalarNode("offset")]).Value!
                    );
                    columns.Add(new ExcelColumn(columns.Count, type, offset));
                }
            }
            layouts.Add(new SheetLayout(name, isSubrow, columns));
        }
        return new LayoutSet(layouts);
    }

    /// <summary>Writes the EXDTooler columns.yml format (sheets sorted ordinally).</summary>
    public void WriteColumnsFile(TextWriter writer)
    {
        foreach (var sheet in Sheets.Values.OrderBy(s => s.Name, StringComparer.Ordinal))
        {
            writer.Write(sheet.Name);
            if (sheet.IsSubrow)
                writer.Write("@Subrow");
            if (sheet.Columns.Count == 0)
            {
                writer.WriteLine(": []");
                continue;
            }
            writer.WriteLine(':');
            foreach (var col in sheet.Columns)
            {
                writer.Write("  - type: ");
                writer.WriteLine(col.Type.ToName());
                writer.Write("    offset: ");
                writer.WriteLine(col.Offset);
            }
        }
    }

    public string ToColumnsFileString()
    {
        var sb = new StringBuilder();
        using var w = new StringWriter(sb);
        WriteColumnsFile(w);
        return sb.ToString();
    }
}
