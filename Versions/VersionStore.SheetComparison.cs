using Godbert.Workspace;
using SaintCoinach.Schema.GameData;
using SaintCoinach.Schema.Layout;

namespace Godbert.Versions;

static partial class VersionStore
{
    internal static SheetLayout Layout(Session session, string name)
    {
        var h = session.Excel.GetHeader(name);
        return new SheetLayout(
            name,
            h.Variant == 2,
            h.Columns.Select(c => new ExcelColumn(c.Index, (ColumnType)c.Type, checked((ushort)c.Offset)))
                .ToArray()
        )
        {
            FixedRowSize = checked((ushort)h.FixedSizeDataLength),
        };
    }

    internal static byte[] EncodeLayout(SheetLayout layout)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(layout.IsSubrow);
        writer.Write(layout.FixedRowSize.GetValueOrDefault());
        foreach (var col in layout.Columns)
        {
            writer.Write((ushort)col.Type);
            writer.Write((ushort)col.Offset);
        }
        return stream.ToArray();
    }

    internal static SheetLayout DecodeLayout(string name, byte[] bytes)
    {
        if (bytes.Length < 3 || bytes.Length % 4 != 3 || bytes.Length > 262143)
            throw new InvalidDataException(UiText.Versions_InvalidExhLayout);
        using var reader = new BinaryReader(new MemoryStream(bytes));
        bool sub = reader.ReadBoolean();
        var size = reader.ReadUInt16();
        return new SheetLayout(
            name,
            sub,
            Enumerable
                .Range(0, bytes.Length / 4)
                .Select(i => new ExcelColumn(i, (ColumnType)reader.ReadUInt16(), reader.ReadUInt16()))
                .ToArray()
        )
        {
            FixedRowSize = size,
        };
    }

    internal static SheetLayout? ReadLayout(Snapshot baseline, string name)
    {
        using var db = Open(baseline.File);
        using var exists = CreateCommand(
            db,
            "SELECT 1 FROM sqlite_master WHERE type='table' AND name='exh_layouts'"
        );
        if (exists.ExecuteScalar() == null)
            return null;
        using var cmd = CreateCommand(db, "SELECT layout FROM exh_layouts WHERE name=$p0", name);
        return cmd.ExecuteScalar() is byte[] bytes ? DecodeLayout(name, bytes) : null;
    }
}
