using System.Text;

namespace SaintCoinach.Schema.GameData;

/// <summary>
/// Turns a raw SeString into plain text for display: text runs are kept, macro payloads
/// (0x02 type length body 0x03) become a short placeholder such as "&lt;48&gt;".
/// </summary>
public static class SeStringText
{
    private const byte PayloadStart = 0x02;
    private const byte PayloadEnd = 0x03;
    private const byte NewLine = 0x10;

    public static string ToDisplayText(ReadOnlySpan<byte> raw)
    {
        if (raw.IndexOf(PayloadStart) < 0)
            return Encoding.UTF8.GetString(raw);

        var sb = new StringBuilder();
        var pos = 0;
        while (pos < raw.Length)
        {
            var next = raw[pos..].IndexOf(PayloadStart);
            if (next < 0)
            {
                sb.Append(Encoding.UTF8.GetString(raw[pos..]));
                break;
            }
            sb.Append(Encoding.UTF8.GetString(raw.Slice(pos, next)));
            pos += next + 1;
            if (pos >= raw.Length)
                break;
            var type = raw[pos++];
            if (!TryReadInteger(raw, ref pos, out var length) || pos + length >= raw.Length + 1)
                break;
            pos += (int)length;
            if (pos < raw.Length && raw[pos] == PayloadEnd)
                pos++;
            sb.Append(type == NewLine ? "\n" : $"<{type:X2}>");
        }
        return sb.ToString();
    }

    /// <summary>SeString packed integer: one byte below 0xF0 is value+1, otherwise the low nibble says which bytes follow.</summary>
    private static bool TryReadInteger(ReadOnlySpan<byte> raw, ref int pos, out uint value)
    {
        value = 0;
        if (pos >= raw.Length)
            return false;
        var marker = raw[pos++];
        if (marker < 0xF0)
        {
            value = (uint)(marker - 1);
            return true;
        }
        var flags = (marker + 1) & 0x0F;
        for (var bit = 3; bit >= 0; bit--)
        {
            if ((flags & (1 << bit)) == 0)
                continue;
            if (pos >= raw.Length)
                return false;
            value |= (uint)raw[pos++] << (bit * 8);
        }
        return true;
    }
}
