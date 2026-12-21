using System.Text;
using System.Text.RegularExpressions;
using SaintCoinach.Inspection;

namespace SaintCoinach.Paths;

// Read every track, including branches skipped by the playback preview. The caller
// verifies all emitted paths against the installed archives before recording them.
internal sealed partial class ResourceReferences
{
    private readonly HashSet<string> voiceStems = new(StringComparer.Ordinal);

    [GeneratedRegex(
        @"(?:ui|common|bgcommon|bg|chara|sound|music|vfx|cut|shader|exd|game_script)/[a-zA-Z0-9_./-]{1,480}\.[a-zA-Z0-9_]{2,8}(?=\x00|\z)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant
    )]
    private static partial Regex EmbeddedPath();

    internal void Read(
        string extension,
        string expansion,
        byte[] bytes,
        Action<string, string> emit,
        Action<string> warn,
        CancellationToken token
    )
    {
        token.ThrowIfCancellationRequested();
        void Reference(string? path, string suffix)
        {
            if (string.IsNullOrWhiteSpace(path) || !path.Contains('/'))
                return;
            emit(path.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) ? path : path + suffix, extension);
        }

        void Timeline(TmbFile timeline)
        {
            foreach (var item in timeline.Items)
            {
                token.ThrowIfCancellationRequested();
                switch (item.Instruction)
                {
                    case TimelineCommand.Subtitle { Key: { } key } when extension == ".cutb":
                        Dialogue(expansion, key, emit);
                        break;
                    case TimelineCommand.Sound sound:
                        Reference(sound.Path, ".scd");
                        break;
                    case TimelineCommand.NestedTimeline nested:
                        Reference(nested.Path, ".tmb");
                        break;
                    case TimelineCommand.Effect effect:
                        Reference(effect.Path, ".avfx");
                        break;
                    case TimelineCommand.CutsceneEffect effect:
                        Reference(effect.Path, ".avfx");
                        break;
                    case TimelineCommand.LoopEffect effect:
                        Reference(effect.Path, ".avfx");
                        break;
                    case TimelineCommand.Motion motion:
                        Reference(motion.MotionPath, ".pap");
                        break;
                    case TimelineCommand.TimedMotion motion:
                        Reference(motion.MotionPath, ".pap");
                        break;
                    case TimelineCommand.Motion40 motion:
                        Reference(motion.MotionPath, ".pap");
                        break;
                    case TimelineCommand.Motion90 motion:
                        Reference(motion.MotionPath, ".pap");
                        break;
                }
            }
        }

        try
        {
            switch (extension)
            {
                case ".cutb":
                    foreach (var node in CutbFile.Read(bytes).Nodes)
                    {
                        token.ThrowIfCancellationRequested();
                        if (node.Content is CutsceneContent.Resources resources)
                            foreach (var resource in resources.Items)
                                emit(resource.Path, extension);
                        else if (node.Content is CutsceneContent.Timeline timeline)
                            Timeline(timeline.File);
                        else if (node.Content is CutsceneContent.InvalidTimeline invalid)
                            warn(invalid.Reason);
                    }
                    break;
                case ".pap":
                    foreach (var timeline in AssetInspector.PapTimelines(bytes))
                    {
                        try
                        {
                            Timeline(timeline.Read());
                        }
                        catch (InvalidDataException error)
                        {
                            warn(error.Message);
                        }
                    }
                    break;
                case ".tmb":
                    Timeline(TmbFile.Read(bytes));
                    break;
                case ".avfx":
                    var effect = AvfxFile.Read(bytes);
                    foreach (var texture in effect.Textures)
                        emit(texture, extension);
                    void ReadSounds(AvfxBlock block)
                    {
                        if (block.Tag == AvfxTag.Sound)
                            Reference(block.Path, ".scd");
                        foreach (var child in block.Children)
                            ReadSounds(child);
                    }
                    ReadSounds(effect.Root);
                    break;
            }
        }
        catch (Exception error) when (error is not (OperationCanceledException or OutOfMemoryException))
        {
            warn(error.Message);
        }

        // Unknown blocks and older file versions can still contain literal paths.
        var text = Encoding.Latin1.GetString(bytes);
        foreach (var match in EmbeddedPath().EnumerateMatches(text))
        {
            token.ThrowIfCancellationRequested();
            emit(text.Substring(match.Index, match.Length), extension);
        }
    }

    internal void Dialogue(string expansion, string key, Action<string, string> emit)
    {
        if (!CutsceneVoiceKey.TryParse(key, out var voice))
            return;
        Variants(voice.Stem(expansion, legacy: false), "CUTB dialogue", emit);
        // Early ARR scenes omit the quest ID from the voice path.
        if (expansion == "ffxiv" && (voice.IsLineNumber || voice.Line.All(char.IsAsciiDigit)))
            Variants(voice.Stem(expansion, legacy: true), "CUTB dialogue", emit);
    }

    internal void KnownVoice(string path, Action<string, string> emit)
    {
        if (
            !path.EndsWith(".scd", StringComparison.Ordinal)
            || !path.Contains("/vo_", StringComparison.Ordinal)
        )
            return;
        int split = path.LastIndexOf('_');
        if (
            split < 3
            || path[split - 2] != '_'
            || path[split - 1] is not ('f' or 'm')
            || !CutsceneVoiceKey.IsLanguage(path[(split + 1)..^4])
        )
            return;
        Variants(path[..(split - 2)], "Cutscene voice variant", emit);
    }

    private void Variants(string stem, string source, Action<string, string> emit)
    {
        if (!voiceStems.Add(stem))
            return;
        foreach (var path in CutsceneVoiceKey.Variants(stem))
            emit(path, source);
    }
}
