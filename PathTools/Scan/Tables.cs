using System.Text.RegularExpressions;
using SaintCoinach.Ex;
using ARealmReversed = SaintCoinach.ARealmReversed;

static class Tables
{
    public static void Scan(
        ARealmReversed game,
        string output,
        Action<string, string> add,
        CancellationToken ct,
        Action<string> log,
        Action<int, int>? reportProgress = null
    )
    {
        var lang = game.DefaultLanguage;
        var excel = game.GameData.Reader;
        using var report = File.CreateText(Path.Combine(output, "columns.tsv"));
        using var errors = File.CreateText(Path.Combine(output, "errors.log"));
        report.WriteLine("sheet\tcolumn\tfield\ttype\tsample");
        int sheets = 0;
        add("exd/root.exl", "EXL");
        var namesToScan = excel.InstalledSheets.Order().ToArray();
        for (int index = 0; index < namesToScan.Length; index++)
        {
            if (index % 32 == 0)
                reportProgress?.Invoke(index, namesToScan.Length);
            var name = namesToScan[index];
            ct.ThrowIfCancellationRequested();
            try
            {
                add($"exd/{name}.exh", "EXH");
                var h = excel.GetHeader(name);
                foreach (var page in h.DataFileRanges)
                foreach (var l in h.AvailableLanguages)
                    add($"exd/{name}_{page.Start}{l.GetSuffix()}.exd", "EXD");
                sheets++;
                Dictionary<int, string> names = [];
                try
                {
                    if (game.GameData.CheckSheet(name).Compatible)
                    {
                        var def = game.GameData.GetDefinedSheet(name);
                        foreach (var field in def.Fields)
                            names.TryAdd(def.GetColumnIndex(field), field);
                    }
                }
                catch (Exception ex) when (ex is not (OutOfMemoryException or OperationCanceledException))
                {
                    errors.WriteLine($"{name} raw columns: {ex.Message}");
                }
                var cols = h.Columns.Where(c => c.Type == 0).Select(c => c.Index).ToArray();
                if (cols.Length == 0)
                    continue;
                var samples = new Dictionary<int, string>();
                var direct = new HashSet<int>();
                var sheet = excel.GetRawSheet(name, excel.AvailableLanguage(h, lang));
                foreach (var key in sheet.Keys)
                {
                    ct.ThrowIfCancellationRequested();
                    var parent = sheet[key];
                    if (parent is SaintCoinach.Ex.Variant2.DataRow p)
                        foreach (var sub in p.SubRows)
                            Row(sub);
                    else
                        Row(parent);
                }
                void Row(IDataRow row)
                {
                    foreach (int col in cols)
                    {
                        // XivString markup can be malformed or binary in generated DefineClient cells.
                        // Paths are ASCII. Read the byte slice directly without evaluating text macros.
                        var bytes = row.Sheet.GetBuffer();
                        var rel = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(
                            bytes.AsSpan(row.Offset + h.GetColumn(col).Offset)
                        );
                        int limit = row switch
                        {
                            SaintCoinach.Ex.Variant1.DataRow single => single.Offset + single.Length,
                            SaintCoinach.Ex.Variant2.SubRow
                            {
                                ParentRow: SaintCoinach.Ex.Variant2.DataRow group
                            } => group.Offset + group.Length,
                            _ => bytes.Length,
                        };
                        int start = row.Offset + h.FixedSizeDataLength + rel;
                        if (rel < 0 || (uint)start >= (uint)limit)
                            continue;
                        var slice = bytes.AsSpan(start, Math.Min(513, limit - start));
                        int n = slice.IndexOf((byte)0);
                        if (n <= 0 || slice[..n].IndexOfAnyExceptInRange((byte)32, (byte)126) >= 0)
                            continue;
                        var text = System.Text.Encoding.ASCII.GetString(slice[..n]);
                        if (string.IsNullOrWhiteSpace(text) || text.Length > 512)
                            continue;
                        bool slash = text.Contains('/') || text.Contains((char)92);
                        string field = names.GetValueOrDefault(col, "#" + col);
                        bool named = Regex.IsMatch(
                            field,
                            "path|file|^bg$|^key$|^vfx$|^asset|^uld$|^resource|^sound$",
                            RegexOptions.IgnoreCase
                        );
                        if (!named && !slash)
                            continue;
                        var value = text.Trim().ToLowerInvariant().Replace((char)92, '/');
                        if (!Regex.IsMatch(value, @"^[a-z0-9_. /-]+$"))
                            continue;
                        if (slash && direct.Add(col))
                            samples[col] = value;
                        samples.TryAdd(col, value);
                        if (slash || named)
                            add(value, name + "." + field);
                    }
                }
                foreach (var (i, v) in samples)
                    report.WriteLine($"{name}\t{i}\t{names.GetValueOrDefault(i)}\tstring\t{v}");
            }
            catch (Exception ex) when (ex is not (OutOfMemoryException or OperationCanceledException))
            {
                errors.WriteLine($"{name} {ex.Message}");
                foreach (var l in LanguageExtensions.Languages.Append(Language.None))
                    add($"exd/{name}_0{l.GetSuffix()}.exd", "EXD fallback");
            }
        }
        reportProgress?.Invoke(namesToScan.Length, namesToScan.Length);
        log($"EXH {sheets} sheets");
    }
}
