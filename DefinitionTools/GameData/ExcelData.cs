using System.Buffers.Binary;

namespace SaintCoinach.Schema.GameData;

/// <summary>Language ids used in EXH files and the suffix of the matching EXD files.</summary>
public enum ExcelLanguage : byte
{
    None = 0,
    Japanese = 1,
    English = 2,
    German = 3,
    French = 4,
    ChineseSimplified = 5,
    ChineseTraditional = 6,
    Korean = 7,
    TraditionalChinese = 8,
}

public static class ExcelLanguages
{
    public static string Suffix(this ExcelLanguage language) =>
        language switch
        {
            ExcelLanguage.None => "",
            ExcelLanguage.Japanese => "_ja",
            ExcelLanguage.English => "_en",
            ExcelLanguage.German => "_de",
            ExcelLanguage.French => "_fr",
            ExcelLanguage.ChineseSimplified => "_chs",
            ExcelLanguage.ChineseTraditional => "_cht",
            ExcelLanguage.Korean => "_ko",
            ExcelLanguage.TraditionalChinese => "_tc",
            _ => throw new ArgumentOutOfRangeException(nameof(language)),
        };
}

/// <summary>One row (or sub-row) of a sheet with its values in column order.</summary>
/// <param name="RowId">Row id.</param>
/// <param name="SubRowId">Sub-row id for variant 2 sheets, otherwise null.</param>
/// <param name="Values">One value per EXH column: string, bool, sbyte, byte, short, ushort, int, uint, float, long or ulong.</param>
public sealed record ExcelRow(uint RowId, ushort? SubRowId, object?[] Values);

/// <summary>Reads rows from EXD files. Values are decoded only as far as needed to look at them.</summary>
public static class ExcelDataReader
{
    /// <summary>
    /// Enumerates the rows of a sheet in one language. If the header has no such language the
    /// first language it has is used (language-neutral sheets have only <see cref="ExcelLanguage.None"/>).
    /// </summary>
    public static IEnumerable<ExcelRow> ReadRows(
        SqPackRepository repo,
        ExcelHeader header,
        ExcelLanguage language
    )
    {
        var lang = header.Languages.Contains((byte)language)
            ? language
            : (ExcelLanguage)header.Languages.FirstOrDefault();
        foreach (var (startId, _) in header.Pages)
        {
            var data = repo.ReadFile($"exd/{header.Name}_{startId}{lang.Suffix()}.exd");
            if (data == null)
                continue;
            foreach (var row in ReadPage(header, data))
                yield return row;
        }
    }

    private static IEnumerable<ExcelRow> ReadPage(ExcelHeader header, byte[] data)
    {
        if (data.Length < 0x20 || data[0] != 'E' || data[1] != 'X' || data[2] != 'D' || data[3] != 'F')
            throw new InvalidDataException($"'{header.Name}' page is not an EXD file.");
        var indexSize = BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(0x08));
        for (var p = 0x20; p < 0x20 + indexSize; p += 8)
        {
            var rowId = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(p));
            var offset = BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(p + 4));
            var subRowCount = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(offset + 4));
            var start = offset + 6;
            if (header.Variant != 2)
            {
                yield return new ExcelRow(rowId, null, ReadValues(header, data, start));
                continue;
            }
            for (var s = 0; s < subRowCount; s++)
            {
                var subStart = start + s * (header.FixedRowSize + 2);
                var subId = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(subStart));
                yield return new ExcelRow(rowId, subId, ReadValues(header, data, subStart + 2));
            }
        }
    }

    private static object?[] ReadValues(ExcelHeader header, byte[] data, int start)
    {
        var values = new object?[header.Columns.Count];
        for (var i = 0; i < values.Length; i++)
            values[i] = ReadValue(header, data, start, i);
        return values;
    }

    /// <summary>Decodes one cell. <paramref name="start"/> is where the row's fixed-size data begins.</summary>
    internal static object? ReadValue(ExcelHeader header, byte[] data, int start, int column)
    {
        var span = data.AsSpan();
        var col = header.Columns[column];
        var at = start + col.Offset;
        return col.Type switch
        {
            ColumnType.String => ReadString(
                data,
                start + header.FixedRowSize + BinaryPrimitives.ReadInt32BigEndian(span[at..])
            ),
            ColumnType.Bool => data[at] != 0,
            ColumnType.Int8 => (sbyte)data[at],
            ColumnType.UInt8 => data[at],
            ColumnType.Int16 => BinaryPrimitives.ReadInt16BigEndian(span[at..]),
            ColumnType.UInt16 => BinaryPrimitives.ReadUInt16BigEndian(span[at..]),
            ColumnType.Int32 => BinaryPrimitives.ReadInt32BigEndian(span[at..]),
            ColumnType.UInt32 => BinaryPrimitives.ReadUInt32BigEndian(span[at..]),
            ColumnType.Float32 => BinaryPrimitives.ReadSingleBigEndian(span[at..]),
            ColumnType.Int64 => BinaryPrimitives.ReadInt64BigEndian(span[at..]),
            ColumnType.UInt64 => BinaryPrimitives.ReadUInt64BigEndian(span[at..]),
            >= ColumnType.PackedBool0 and <= ColumnType.PackedBool7 => (
                data[at] & (1 << (col.Type - ColumnType.PackedBool0))
            ) != 0,
            _ => null,
        };
    }

    /// <summary>Loads every row of a sheet, keeping the raw pages and decoding cells on demand.</summary>
    public static ExcelTable LoadTable(SqPackRepository repo, ExcelHeader header, ExcelLanguage language)
    {
        var lang = header.Languages.Contains((byte)language)
            ? language
            : (ExcelLanguage)header.Languages.FirstOrDefault();
        var rows = new List<ExcelTable.RowRef>();
        foreach (var (startId, _) in header.Pages)
        {
            var data = repo.ReadFile($"exd/{header.Name}_{startId}{lang.Suffix()}.exd");
            if (data == null)
                continue;
            var indexSize = BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(0x08));
            for (var p = 0x20; p < 0x20 + indexSize; p += 8)
            {
                var rowId = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(p));
                var offset = BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(p + 4));
                var subRowCount = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(offset + 4));
                var start = offset + 6;
                if (header.Variant != 2)
                {
                    rows.Add(new ExcelTable.RowRef(data, start, rowId, null));
                    continue;
                }
                for (var sub = 0; sub < subRowCount; sub++)
                {
                    var subStart = start + sub * (header.FixedRowSize + 2);
                    rows.Add(
                        new ExcelTable.RowRef(
                            data,
                            subStart + 2,
                            rowId,
                            BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(subStart))
                        )
                    );
                }
            }
        }
        return new ExcelTable(header, lang, rows);
    }

    private static string ReadString(byte[] data, int start)
    {
        var end = Array.IndexOf(data, (byte)0, start);
        return SeStringText.ToDisplayText(data.AsSpan(start, (end < 0 ? data.Length : end) - start));
    }
}

/// <summary>
/// All rows of a sheet in one language. Only the raw EXD pages are kept; a cell is decoded when
/// it is asked for, so even sheets with thousands of columns stay small in memory.
/// </summary>
public sealed class ExcelTable
{
    internal readonly record struct RowRef(byte[] Page, int Start, uint RowId, ushort? SubRowId);

    private readonly List<RowRef> _rows;

    internal ExcelTable(ExcelHeader header, ExcelLanguage language, List<RowRef> rows)
    {
        Header = header;
        Language = language;
        _rows = rows;
    }

    public ExcelHeader Header { get; }
    public ExcelLanguage Language { get; }
    public int RowCount => _rows.Count;
    public int ColumnCount => Header.Columns.Count;

    public uint RowId(int row) => _rows[row].RowId;

    public ushort? SubRowId(int row) => _rows[row].SubRowId;

    public object? Get(int row, int column)
    {
        var r = _rows[row];
        return ExcelDataReader.ReadValue(Header, r.Page, r.Start, column);
    }

    /// <summary>Index of the first row with this id (binary search; rows are in id order), or -1.</summary>
    public int FindRow(uint rowId)
    {
        int lo = 0,
            hi = _rows.Count - 1;
        while (lo <= hi)
        {
            var mid = (lo + hi) / 2;
            var id = _rows[mid].RowId;
            if (id < rowId)
                lo = mid + 1;
            else if (id > rowId || (mid > 0 && _rows[mid - 1].RowId == rowId))
                hi = mid - 1;
            else
                return mid;
        }
        return -1;
    }
}
