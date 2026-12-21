namespace Godbert.Sounds;

// A participant ID is local to one CUTB. Only the resolved resident ID can be
// used outside that sequence. Never assign a resident ID from a script alias.
sealed record CutsceneSpeaker(string Name, int ResidentId);

sealed class CutsceneSpeakerIndex
{
    readonly Dictionary<(string Sheet, string Key), CutsceneSpeaker?> bindings = [];

    public CutsceneSpeaker? Find(string sheet, string key) => bindings.GetValueOrDefault((sheet, key));

    public static CutsceneSpeakerIndex Build(ExCollection data, CancellationToken token, Action<string> log)
    {
        var result = new CutsceneSpeakerIndex();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var table = data.TryGetSheet<Xiv.Cutscene>();
            if (table == null)
                return result;
            foreach (int id in table.Keys)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    var path = CutsceneSequence.PathFor(table[id].Path.ToString());
                    if (
                        path.Length == 0
                        || !seen.Add(path)
                        || !data.Packs.TryGetFile(path, out var file)
                        || file.CommonHeader.UncompressedLength > 16 << 20
                    )
                        continue;
                    var bytes = file.GetData();
                    if (bytes.AsSpan().IndexOf("TEXT_"u8) < 0)
                        continue;
                    result.Add(new CutsceneSequence(CutbFile.Read(bytes)), data);
                }
                catch (Exception error)
                    when (error is not (OperationCanceledException or OutOfMemoryException))
                {
                    log($"Cutscene {id}: {error.Message}");
                }
            }
        }
        catch (Exception error) when (error is not (OperationCanceledException or OutOfMemoryException))
        {
            log(error.Message);
        }
        return result;
    }

    void Add(CutsceneSequence sequence, ExCollection data)
    {
        if (sequence.Sheet is not { Length: > 0 } sheet)
            return;
        var cast = CutsceneCast.Characters(sequence, data).ToLookup(actor => actor.ActorId);
        foreach (var cue in sequence.Cues)
        {
            if (cue.Command.Instruction is not TimelineCommand.Subtitle { Key: { Length: > 0 } key })
                continue;
            foreach (var actor in cast[cue.Participant])
            {
                if (
                    actor.ResidentId is not int id
                    || data.Tables.ENpcResident.GetOrDefault(id)?.Singular.ToString().Trim()
                        is not { Length: > 0 } name
                )
                    continue;
                var speaker = new CutsceneSpeaker(name, id);
                // Conflicting bindings for a shared key must stay unresolved.
                if (!bindings.TryAdd((sheet, key), speaker) && bindings[(sheet, key)] != speaker)
                    bindings[(sheet, key)] = null;
            }
        }
    }
}
