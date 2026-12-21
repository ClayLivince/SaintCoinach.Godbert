using Godbert.Workspace;

namespace Godbert.Diagnostics;

sealed partial class Checks
{
    void CheckCutsceneTracks()
    {
        using var session = new Session(root, "", Language.ChineseSimplified);
        string folder = Environment.GetCommandLineArgs().Last();
        int branches = 0;
        int speech = 0,
            weapons = 0,
            lipTracks = 0;
        foreach (string sample in Directory.EnumerateFiles(folder, "*.bin"))
        {
            var sequence = new CutsceneSequence(CutbFile.Read(File.ReadAllBytes(sample)));
            foreach (var choice in sequence.Branches)
            {
                var preview = sequence.Preview(choice);
                Require(preview.SelectedBranch?.TrackOffset == choice.TrackOffset, "selection not retained");
                var active = preview
                    .Cues.Where(cue => cue.Active && cue.Track.ConditionOffset != 0)
                    .ToArray();
                Require(
                    active.All(cue =>
                        cue.Node == choice.Node && cue.Track.Conditions.SequenceEqual(choice.Conditions)
                    ),
                    "unrelated branch activated"
                );
                Require(
                    !sequence.Cues.Any(cue => cue.Active && cue.Track.ConditionOffset != 0),
                    "preview modified original"
                );
                branches++;
            }
            var colors = sequence
                .Cues.Where(cue => cue.Command.Instruction is TimelineCommand.ActorColor)
                .ToLookup(cue => cue.Participant);
            if (sequence.Tracks.NestedTimelines.Length == 0 && colors.Count == 0)
                continue;
            var animations = new CutsceneAnimations(session.Packs, sequence, token, Log);
            var cast = CutsceneCast.Resolve(
                sequence,
                session.GameData,
                new CharacterPreset { Face = 2 },
                token
            );
            foreach (var actor in cast)
            {
                foreach (var colored in colors[actor.Participant.Id])
                {
                    var state = sequence.ActorAt(actor.Participant, colored.Start);
                    Log($"Tint {state.Tint} {actor.Source} {actor.Warning}");
                    Require(
                        state.Tint.Y > 1 && actor.Model?.Parts.Any(part => part.IsWeapon) == true,
                        "C093 weapon"
                    );
                    weapons++;
                }
                var nested = sequence.Tracks.NestedTimelines.FirstOrDefault(cue =>
                    cue.Participant == actor.Participant.Id
                );
                if (nested == null)
                    continue;
                speech++;
                var clip = animations.Bind(actor, token, Log);
                Log(
                    $"Nested {sample} {actor.Source} {actor.Character?.FaceSkeleton} expressions {clip?.ExpressionCount} lips {clip?.LipSyncCount}"
                );
                if (clip == null || clip.LipSyncCount == 0)
                    continue;
                lipTracks += clip.LipSyncCount;
                clip.SampleCutscene(nested.Start + 5);
                var positions = clip.Scene.Parts.SelectMany(part => part.Positions).ToArray();
                clip.SampleCutscene(nested.Start + 45);
                clip.SampleCutscene(nested.Start + 5);
                Require(
                    positions.SequenceEqual(clip.Scene.Parts.SelectMany(part => part.Positions)),
                    "Lip sync seek"
                );
            }
        }
        Log($"Conditional previews {branches}");
        Log($"Nested timelines {speech}, bound lip tracks {lipTracks}, weapon tints {weapons}");
        Require(speech == 2 && weapons == 2 && lipTracks >= 4, "Incomplete cutscene bindings");
        Log("DONE");
    }
}
