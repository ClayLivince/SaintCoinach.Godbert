using System.Diagnostics.CodeAnalysis;

namespace SaintCoinach.Paths;

/// <summary>A subtitle key identifies a voice stem, independent of audio language and player gender.</summary>
public sealed record CutsceneVoiceKey(string Group, string Scene, string Line, string Speaker)
{
    private static readonly string[] Languages = ["ja", "en", "de", "fr", "chs", "cht", "tc", "ko"];

    public static bool TryParse(string key, [NotNullWhen(true)] out CutsceneVoiceKey? result)
    {
        result = null;
        var parts = key.Split('_', 5);
        if (
            parts.Length < 4
            || !parts[0].Equals("TEXT", StringComparison.OrdinalIgnoreCase)
            || parts[1].Length < 6
            || parts[2].Length == 0
            || parts[3].Length == 0
        )
            return false;
        result = new(
            parts[1].ToLowerInvariant(),
            parts[2].ToLowerInvariant(),
            parts[3].ToLowerInvariant(),
            parts.Length == 5 ? parts[4] : ""
        );
        return true;
    }

    private string Folder(bool legacy) => legacy ? Group : $"{Group}_{Scene}";

    public string Directory(string expansion, bool legacy) =>
        $"cut/{expansion}/sound/{Group[..6]}/{Folder(legacy)}";

    public string Stem(string expansion, bool legacy) =>
        $"{Directory(expansion, legacy)}/vo_{Folder(legacy)}_{Line}";

    public bool IsLineNumber =>
        Line.Length == 6
        && char.IsAsciiLetterOrDigit(Line[0])
        && Line.AsSpan(1).IndexOfAnyExceptInRange('0', '9') < 0;

    public static IEnumerable<string> Variants(string stem)
    {
        foreach (var language in Languages)
        {
            yield return $"{stem}_m_{language}.scd";
            yield return $"{stem}_f_{language}.scd";
        }
    }

    internal static bool IsLanguage(string code) => Languages.Contains(code);
}
