using Godbert.Workspace;

namespace Godbert.Diagnostics;

sealed partial class Checks
{
    void CheckCutCorpus()
    {
        using var game = new Session(
            root,
            Environment.GetCommandLineArgs().Last(),
            Language.ChineseSimplified
        );
        int count = 0,
            errors = 0,
            restored = 0,
            held = 0,
            overview = 0;
        foreach (var pack in game.Archives.Where(a => (a.Id >> 16) == 3))
        {
            foreach (
                var file in game.Packs.GetPack(new SC.PackIdentifier(3, (byte)(pack.Id >> 8), (byte)pack.Id))
            )
            {
                token.ThrowIfCancellationRequested();
                if (file is not SC.FileDefault raw || raw.UncompressedLength > 48 << 20)
                    continue;
                try
                {
                    var bytes = raw.GetData();
                    if (!bytes.AsSpan().StartsWith("CUTB"u8))
                        continue;
                    count++;
                    var doc = CutbFile.Read(bytes);
                    Require(
                        !doc.Nodes.Any(node => node.Content is CutsceneContent.InvalidTimeline),
                        "Unexpected invalid CTTL"
                    );
                    if (doc.RestoredLineEndings)
                        restored++;
                    var seq = new CutsceneSequence(doc);
                    void Verify(float frame)
                    {
                        var camera = seq.PreviewCamera(frame, out string mode);
                        if (frame == 0 && mode != "Shot")
                            held++;
                        if (frame == 0 && mode == "Actor overview")
                            overview++;
                        Require(float.IsFinite(camera.View.M11 + camera.View.M42), "Invalid preview camera");
                    }
                    Verify(0);
                    foreach (var shot in seq.Shots.Where(s => s.Start > 0))
                        Verify(shot.Start);
                }
                catch (Exception e) when (e is not (OperationCanceledException or OutOfMemoryException))
                {
                    if (errors++ < 12)
                        Log($"{pack.Id:X6} {count} {e}");
                }
            }
            Log(
                $"{pack.Id:X6}   {count} CUTB, {errors} errors, {restored} restored, {held} preview starts, {overview} overviews"
            );
        }
        Require(count > 0 && errors == 0, "Cutscene corpus");
        Log("DONE");
    }
}
