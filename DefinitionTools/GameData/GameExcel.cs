using System.Text;

namespace SaintCoinach.Schema.GameData;

/// <summary>Excel sheet list and headers of one client.</summary>
public sealed class GameExcel : IDisposable
{
    private readonly SqPackRepository _repo;
    private readonly Dictionary<string, ExcelHeader?> _headers = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Sheet names from exd/root.exl, as written there (top-level sheets only unless asked).</summary>
    public IReadOnlyList<string> AllSheetNames { get; }

    public string? GameVersion => _repo.GameVersion;

    public GameExcel(string clientPath)
    {
        _repo = new SqPackRepository(clientPath);
        var exl = _repo.ReadFile("exd/root.exl") ?? throw new InvalidDataException("exd/root.exl not found.");
        var lines = Encoding
            .UTF8.GetString(exl)
            .Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        AllSheetNames = lines
            .Skip(1) // EXLT,2
            .Where(l => !l.StartsWith('#') && l.LastIndexOf(',') > 0)
            .Select(l => l[..l.LastIndexOf(',')])
            .Distinct(StringComparer.Ordinal)
            .ToArray();
    }

    /// <summary>Top-level sheets (no '/' in the name), which is what EXDSchema covers.</summary>
    public IEnumerable<string> SheetNames => AllSheetNames.Where(n => !n.Contains('/'));

    public ExcelHeader? GetHeader(string sheet)
    {
        lock (_headers)
        {
            if (_headers.TryGetValue(sheet, out var header))
                return header;
            var data = _repo.ReadFile($"exd/{sheet}.exh");
            header = data == null ? null : ExcelHeader.Parse(sheet, data);
            _headers[sheet] = header;
            return header;
        }
    }

    /// <summary>Rows of a sheet in one language (falls back to the sheet's only language for neutral sheets).</summary>
    public IEnumerable<ExcelRow> ReadRows(string sheet, ExcelLanguage language)
    {
        var header = GetHeader(sheet) ?? throw new KeyNotFoundException($"Sheet '{sheet}' not found.");
        return ExcelDataReader.ReadRows(_repo, header, language);
    }

    /// <summary>All rows of a sheet, decoded on demand.</summary>
    public ExcelTable LoadTable(string sheet, ExcelLanguage language)
    {
        var header = GetHeader(sheet) ?? throw new KeyNotFoundException($"Sheet '{sheet}' not found.");
        return ExcelDataReader.LoadTable(_repo, header, language);
    }

    public void Dispose() => _repo.Dispose();
}
