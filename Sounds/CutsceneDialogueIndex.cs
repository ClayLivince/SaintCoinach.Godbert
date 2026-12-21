using System.Text.RegularExpressions;
using Godbert.Workspace;
using SaintCoinach.Paths;

namespace Godbert.Sounds;

sealed record CutsceneDialogue(string Path, string Text, CutsceneSpeaker? Speaker);

// Read the same TEXT keys used by CUTB subtitles once per catalog, including
// alternate branches. Only link a voice when its path resolves to this pack's entry.
sealed partial class CutsceneDialogueIndex
{
    sealed record Subtitle(CutsceneVoiceKey Key, string Text, CutsceneSpeaker? Speaker, bool Legacy);

    readonly List<Subtitle[]> scenes = [];

    public CutsceneDialogueIndex(ExCollection data, CancellationToken token)
    {
        var speakers = CutsceneSpeakerIndex.Build(data, token, Settings.Log);
        foreach (var sheetName in data.Reader.AvailableSheets)
        {
            token.ThrowIfCancellationRequested();
            bool legacy = sheetName.StartsWith("quest/", StringComparison.OrdinalIgnoreCase);
            if (
                legacy
                    ? !IsOpeningQuest(sheetName)
                    : !sheetName.StartsWith("cut_scene/", StringComparison.OrdinalIgnoreCase)
            )
                continue;
            try
            {
                var sheet = data.GetRawSheet(sheetName);
                if (sheet.Header.ColumnCount < 2)
                    continue;
                var lines = new List<Subtitle>();
                foreach (int id in sheet.Keys)
                {
                    token.ThrowIfCancellationRequested();
                    var row = sheet[id];
                    if (
                        row.GetRaw(0)?.ToString() is not { } rawKey
                        || !CutsceneVoiceKey.TryParse(rawKey, out var key)
                        || !key.IsLineNumber
                        || key.Speaker.Contains('_')
                    )
                        continue;
                    var text = row.GetRaw(1)?.ToString()?.Trim() ?? "";
                    if (text.Length == 0)
                        continue;
                    var actor = speakers.Find(sheetName, rawKey);
                    lines.Add(new(key, text, actor, legacy));
                }
                scenes.AddRange(
                    lines.GroupBy(line => (line.Key.Group, line.Key.Scene)).Select(group => group.ToArray())
                );
            }
            catch (Exception e) when (e is not (OperationCanceledException or OutOfMemoryException))
            {
                Settings.Log($"{sheetName}: {e.Message}");
            }
        }
    }

    static bool IsOpeningQuest(string name)
    {
        var quest = name.AsSpan(name.LastIndexOf('/') + 1);
        return quest.StartsWith("ManFst", StringComparison.OrdinalIgnoreCase)
            || quest.StartsWith("ManWil", StringComparison.OrdinalIgnoreCase)
            || quest.StartsWith("ManSea", StringComparison.OrdinalIgnoreCase);
    }

    public Dictionary<ulong, CutsceneDialogue?> Match(
        SC.Pack pack,
        Language language,
        CancellationToken token
    )
    {
        var matches = new Dictionary<ulong, CutsceneDialogue?>();
        var expansion = pack.Id.Expansion;
        foreach (var scene in scenes)
        {
            token.ThrowIfCancellationRequested();
            var first = scene[0];
            if (first.Legacy && pack.Id.ExpansionKey != 0)
                continue;
            uint folder = SC.Hash.Compute(first.Key.Directory(expansion, first.Legacy));
            if (pack.Source is SC.IndexSource source && !source.Index.Directories.ContainsKey(folder))
                continue;
            foreach (var line in scene)
            {
                token.ThrowIfCancellationRequested();
                var stem = line.Key.Stem(expansion, line.Legacy);
                foreach (var path in CutsceneVoiceKey.Variants(stem))
                {
                    if (!pack.TryConfirmPath(path, out var entry, out _))
                        continue;
                    var identity = SC.Pack.Identity(pack.UsesFullHashes ? null : folder, entry.FileKey);
                    var text = CleanSubtitle(line.Text, path[stem.Length + 1] == 'f', language);
                    var match = new CutsceneDialogue(path, text, line.Speaker);
                    if (!matches.TryAdd(identity, match) && matches[identity] != match)
                        matches[identity] = null;
                }
            }
        }
        return matches;
    }

    [GeneratedRegex(@"<If\(PlayerParameter\(4\)\)>(.*?)<Else/>(.*?)</If>", RegexOptions.Singleline)]
    private static partial Regex GenderText();

    [GeneratedRegex(@"<UIForeground>[^<]*</UIForeground>|<[^>]+>")]
    private static partial Regex Formatting();

    internal static string CleanSubtitle(string text, bool female, Language language)
    {
        if (text.Contains('<'))
        {
            text = GenderText().Replace(text, female ? "$1" : "$2");
            text = Formatting().Replace(text, "");
        }
        var separator = language
            is Language.ChineseSimplified
                or Language.TraditionalChinese
                or Language.ChineseTraditional
                or Language.Japanese
            ? ""
            : " ";
        return text.ReplaceLineEndings(separator).Trim();
    }
}
