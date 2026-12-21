using System.IO.Compression;
using System.Text;
using SaintCoinach.Schema.GameData;
using SaintCoinach.Schema.Layout;

namespace SaintCoinach.Schema.Migration;

/// <summary>
/// The values of every column of one sheet on a fixed set of rows, reduced to 64-bit codes, so
/// two layouts of a sheet can be compared column by column. Codes: numbers and bools are their
/// value, strings are 0 when empty and a hash otherwise (so clients in different languages
/// still agree on which rows have text).
/// </summary>
public sealed class DataSample
{
    public required string Sheet { get; init; }
    public required uint Fingerprint { get; init; }
    public required ExcelLanguage Language { get; init; }

    /// <summary>Row keys: row id in the high 32 bits, subrow id + 1 (0 for plain rows) in the low 16.</summary>
    public required long[] Keys { get; init; }

    /// <summary>Codes per column, aligned with <see cref="Keys"/>; columns in EXH order.</summary>
    public required long[][] Columns { get; init; }

    public const int DefaultRowCount = 512;

    public static long Key(uint rowId, ushort? subRowId) =>
        ((long)rowId << 32) | (subRowId.HasValue ? subRowId.Value + 1L : 0);

    public static long Code(object? value) =>
        value switch
        {
            null => 0,
            string s => s.Length == 0 ? 0 : StringHash(s),
            bool b => b ? 1 : 0,
            float f => BitConverter.SingleToInt32Bits(f),
            ulong u => unchecked((long)u),
            IConvertible c => c.ToInt64(null),
            _ => 0,
        };

    public static bool IsStringCodeEmpty(long code) => code == 0;

    private static long StringHash(string s)
    {
        // FNV-1a 64; never 0, so 0 keeps meaning "empty"
        var h = 14695981039346656037UL;
        foreach (var ch in s)
        {
            h ^= ch;
            h *= 1099511628211UL;
        }
        return h == 0 ? 1 : unchecked((long)h);
    }

    /// <summary>
    /// Samples a table: <paramref name="keys"/> when given (rows missing here are skipped), otherwise
    /// up to <paramref name="rowCount"/> rows spread evenly over the sheet.
    /// </summary>
    public static DataSample FromTable(
        ExcelTable table,
        uint fingerprint,
        IReadOnlyList<long>? keys = null,
        int rowCount = DefaultRowCount
    )
    {
        var rows = new List<int>();
        var found = new List<long>();
        if (keys == null)
        {
            var step = Math.Max(1.0, table.RowCount / (double)rowCount);
            for (var r = 0.0; (int)r < table.RowCount && rows.Count < rowCount; r += step)
            {
                rows.Add((int)r);
                found.Add(Key(table.RowId((int)r), table.SubRowId((int)r)));
            }
        }
        else
        {
            foreach (var key in keys)
            {
                var row = table.FindRow((uint)(key >> 32));
                if (row < 0)
                    continue;
                var sub = (int)(key & 0xFFFF);
                if (sub > 0)
                {
                    while (
                        row < table.RowCount
                        && table.RowId(row) == (uint)(key >> 32)
                        && table.SubRowId(row) != sub - 1
                    )
                        row++;
                    if (row >= table.RowCount || table.RowId(row) != (uint)(key >> 32))
                        continue;
                }
                rows.Add(row);
                found.Add(key);
            }
        }
        var columns = new long[table.ColumnCount][];
        for (var c = 0; c < columns.Length; c++)
        {
            var codes = new long[rows.Count];
            for (var i = 0; i < rows.Count; i++)
                codes[i] = Code(table.Get(rows[i], c));
            columns[c] = codes;
        }
        return new DataSample
        {
            Sheet = table.Header.Name,
            Fingerprint = fingerprint,
            Language = table.Language,
            Keys = [.. found],
            Columns = columns,
        };
    }

    /// <summary>Samples a sheet of a client, preferring <paramref name="language"/>.</summary>
    public static DataSample? FromGame(
        GameExcel excel,
        string sheet,
        ExcelLanguage language,
        IReadOnlyList<long>? keys = null
    )
    {
        var header = excel.GetHeader(sheet);
        if (header == null)
            return null;
        var table = excel.LoadTable(sheet, language);
        return FromTable(table, SheetLayout.FromHeader(header).Fingerprint, keys);
    }

    /// <summary>This sample restricted to the given keys (in that order); keys it lacks are dropped.</summary>
    public (long[] Keys, long[][] Columns) Restrict(IReadOnlyList<long> keys)
    {
        var index = new Dictionary<long, int>(Keys.Length);
        for (var i = 0; i < Keys.Length; i++)
            index.TryAdd(Keys[i], i);
        var rows = keys.Where(index.ContainsKey).Select(k => index[k]).ToArray();
        return (
            rows.Select(r => Keys[r]).ToArray(),
            Columns.Select(col => rows.Select(r => col[r]).ToArray()).ToArray()
        );
    }

    // ---------- sample files: every sheet of a client, saved before the client is updated ----------

    private const string Magic = "SCSAMPLE1";

    public static void WriteFile(string path, string? gameVersion, IEnumerable<DataSample> samples)
    {
        using var file = File.Create(path);
        using var gz = new GZipStream(file, CompressionLevel.SmallestSize);
        using var w = new BinaryWriter(gz, Encoding.UTF8);
        w.Write(Magic);
        w.Write(gameVersion ?? "");
        foreach (var s in samples)
        {
            w.Write(true);
            w.Write(s.Sheet);
            w.Write(s.Fingerprint);
            w.Write((byte)s.Language);
            w.Write(s.Keys.Length);
            foreach (var k in s.Keys)
                w.Write(k);
            w.Write(s.Columns.Length);
            foreach (var col in s.Columns)
            foreach (var v in col)
                w.Write(v);
        }
        w.Write(false);
    }

    public static (string? GameVersion, Dictionary<string, DataSample> Samples) ReadFile(string path)
    {
        using var file = File.OpenRead(path);
        using var gz = new GZipStream(file, CompressionMode.Decompress);
        using var r = new BinaryReader(gz, Encoding.UTF8);
        if (r.ReadString() != Magic)
            throw new InvalidDataException($"{path} is not a sample file.");
        var version = r.ReadString();
        var samples = new Dictionary<string, DataSample>(StringComparer.Ordinal);
        while (r.ReadBoolean())
        {
            var sheet = r.ReadString();
            var fingerprint = r.ReadUInt32();
            var language = (ExcelLanguage)r.ReadByte();
            var keys = new long[r.ReadInt32()];
            for (var i = 0; i < keys.Length; i++)
                keys[i] = r.ReadInt64();
            var columns = new long[r.ReadInt32()][];
            for (var c = 0; c < columns.Length; c++)
            {
                columns[c] = new long[keys.Length];
                for (var i = 0; i < keys.Length; i++)
                    columns[c][i] = r.ReadInt64();
            }
            samples[sheet] = new DataSample
            {
                Sheet = sheet,
                Fingerprint = fingerprint,
                Language = language,
                Keys = keys,
                Columns = columns,
            };
        }
        return (version.Length == 0 ? null : version, samples);
    }
}
