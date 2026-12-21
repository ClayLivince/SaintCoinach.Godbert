using System.Text;
using System.Text.RegularExpressions;

namespace SaintCoinach.Distribution;

// Canonical, scope-ordered membership only. No captions, notes, paths, client names or local exceptions.
public record InventoryHeader(string Build, string Language, bool Partial, bool TablesOnly);

public static class InventoryWire
{
    public const int Limit = 95_000_000;

    static Regex Pattern(string pattern) =>
        new(@"\A(?:" + pattern + @")\z", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    static readonly Regex Name = Pattern(@"[A-Za-z0-9_./-]{1,160}"),
        Row = Pattern(@"-?\d{1,10}(\.\d{1,10})?"),
        FileId = Pattern(@"[0-9a-f]{8}(/[0-9a-f]{8})?"),
        Number = Pattern("[0-9]{1,10}"),
        PathHash = Pattern("[a-f0-9]{64}"),
        Studio = Pattern(@"[A-Za-z0-9_]+:-?\d{1,10}"),
        Pack = Pattern(@"[0-9a-f]{6}(\.d)?");

    public static InventoryHeader Read(
        byte[] bytes,
        CancellationToken ct,
        Action<string, string, bool>? section = null,
        Action<string>? item = null
    )
    {
        if (bytes.Length > Limit)
            throw new InvalidDataException();
        using var r = new StreamReader(new MemoryStream(bytes), new UTF8Encoding(false, true), false, 65536);
        int remaining = Limit;
        char[] buffer = new char[65536];
        int start = 0,
            end = 0;
        string? Line()
        {
            ct.ThrowIfCancellationRequested();
            while (true)
            {
                int lf = Array.IndexOf(buffer, '\n', start, end - start);
                if (lf >= 0)
                {
                    int n = lf - start;
                    if (n > 320 || (remaining -= n + 1) < 0)
                        throw new InvalidDataException();
                    var line = new string(buffer, start, n);
                    start = lf + 1;
                    return line;
                }
                if (end - start > 320)
                    throw new InvalidDataException();
                Array.Copy(buffer, start, buffer, 0, end - start);
                end -= start;
                start = 0;
                int read = r.Read(buffer, end, buffer.Length - end);
                if (read == 0)
                    return end == 0 ? null : throw new InvalidDataException();
                end += read;
            }
        }
        var meta = Line()?.Split('\t');
        if (
            meta is not ["SC1", var build, var lang, "0" or "1", "0" or "1"]
            || !Regex.IsMatch(build, @"\A[0-9.]{0,40}\z")
            || lang != "None"
        )
            throw new InvalidDataException();
        string previous = "",
            prior = "";
        int groups = 0,
            entries = 0;
        Regex? valid = null;
        bool sheets = false;
        while (Line() is { } line)
        {
            if (line.StartsWith('#'))
            {
                if (
                    ++groups > 50000
                    || line[1..].Split('\t') is not [var kind, var scope, "0" or "1"]
                    || string.CompareOrdinal(previous, kind + "\t" + scope) >= 0
                )
                    throw new InvalidDataException();
                previous = kind + "\t" + scope;
                prior = "";
                valid = kind switch
                {
                    "Files" or "Sounds" when Pack.IsMatch(scope) => FileId,
                    "Icons" when scope == "Icon" => Number,
                    "Icon sets" when scope == "Set" => Number,
                    "Maps" when scope == "Map" => Number,
                    "Rows" when Name.IsMatch(scope) => Row,
                    "Sheets" when scope == "EXH" => Name,
                    "Studio" when scope is "PAP files" or "AVFX files" => PathHash,
                    "Studio" when Name.IsMatch(scope) => Studio,
                    _ => throw new InvalidDataException("Unknown scope"),
                };
                section?.Invoke(kind, scope, line[^1] == '1');
            }
            else
            {
                if (
                    valid == null
                    || ++entries > 12_000_000
                    || !valid.IsMatch(line)
                    || string.CompareOrdinal(prior, line) >= 0
                )
                    throw new InvalidDataException("Invalid inventory ID");
                if (valid == Name)
                    sheets = true;
                prior = line;
                item?.Invoke(line);
            }
        }
        if (!sheets)
            throw new InvalidDataException("Missing sheets");
        return new(build, lang, meta[3] == "1", meta[4] == "1");
    }
}
