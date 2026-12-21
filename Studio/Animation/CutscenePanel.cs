using Godbert.Workspace;

namespace Godbert.Studio.Animation;

sealed class CutscenePanel : UserControl, IDisposable
{
    readonly Action<string>? reportStatus;

    public void ToggleMetadata() => playback.ToggleMetadata();

    private CutscenePlayback playback;
    private CutsceneSequence current;
    private readonly string source;
    private readonly Action<string, int>? openRow;

    public static CutsceneSequence Read(SC.File source, CancellationToken token)
    {
        if (
            source.CommonHeader.Length > 48L << 20
            || source is SC.FileDefault raw && raw.UncompressedLength > 48L << 20
        )
            throw new IOException(UiText.Common_FileExceedsPreviewLimit);
        var data = source.GetData();
        token.ThrowIfCancellationRequested();
        return new(CutbFile.Read(data));
    }

    public CutscenePanel(
        Session session,
        CutsceneSequence sequence,
        CancellationToken token,
        CharacterPreset? player = null,
        string sourcePath = "",
        Action<string, int>? openRow = null,
        Action<string>? reportStatus = null
    )
    {
        source = sourcePath;
        this.reportStatus = reportStatus;
        this.openRow = openRow;
        current = sequence;
        playback = new(session, current, token, player, sourcePath, openRow, reportStatus);
        Control WithMetadataButton(Control body) =>
            reportStatus != null
                ? body
                : GridWithRows("Auto,*", CreateButton(UiText.Explorer_Meta, ToggleMetadata), body);
        if (sequence.Branches.Length == 0)
        {
            Content = WithMetadataButton(playback);
            return;
        }

        var container = new ContentControl { Content = playback };
        var choices = new[] { UiText.Cutscene_DefaultBranch }
            .Concat(
                sequence.Branches.Select(branch =>
                    string.Format(UiText.Cutscene_Branch, branch.Node, branch.TrackId, branch.TrackCount)
                )
            )
            .ToArray();
        var selector = CreateComboBox(
            choices,
            Array.FindIndex(sequence.Branches, branch => branch == sequence.SelectedBranch) + 1
        );
        selector.SelectionChanged += (_, _) =>
        {
            if (token.IsCancellationRequested || selector.SelectedIndex < 0)
                return;
            var choice = sequence.Branches.ElementAtOrDefault(selector.SelectedIndex - 1);
            current = sequence.Preview(choice);
            var next = new CutscenePlayback(
                session,
                current,
                token,
                player,
                sourcePath,
                openRow,
                reportStatus
            );
            next.CopyPositionFrom(playback);
            container.Content = next;
            playback.Dispose();
            playback = next;
        };
        Content = WithMetadataButton(
            GridWithRows(
                "Auto,*",
                GridWithColumns("Auto,*", CreateLabel(UiText.Cutscene_BranchPreview), selector),
                container
            )
        );
    }

    public CutscenePanel ChangePlayer(Session session, CancellationToken token, CharacterPreset? preset)
    {
        var next = new CutscenePanel(session, current, token, preset, source, openRow, reportStatus);
        next.playback.CopyPositionFrom(playback);
        return next;
    }

    public void Dispose() => playback.Dispose();
}
