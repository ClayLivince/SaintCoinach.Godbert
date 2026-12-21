using System.Text;
using Godbert.Desktop;
using SaintCoinach.Sound;

namespace Godbert.Explorer;

sealed class AudioTrackList : UserControl
{
    AudioTrackRow? activeTrack;
    readonly AudioTrackRow? firstPlayable;

    public Task PlayFirst() => firstPlayable?.Restart() ?? Task.CompletedTask;

    public string Details { get; }

    public void StopAudio()
    {
        activeTrack?.Stop();
        activeTrack = null;
    }

    public AudioTrackList(Shell owner, ScdFile source, string path, CancellationToken token)
    {
        var rows = VerticalStack();
        var details = new StringBuilder();
        details.AppendFormat(UiText.Explorer_Tracks, source.Entries.Length);
        foreach (var (index, head) in source.EntryHeaders.Index())
        {
            var entry = source.Entries[index];
            string title = string.Format(
                UiText.Explorer_TrackDetails,
                index,
                head.Codec,
                head.Frequency,
                head.ChannelCount
            );
            details
                .AppendLine()
                .AppendLine()
                .AppendLine(title)
                .AppendLine(string.Format(UiText.Explorer_DataBytesOffset, head.DataSize, head.SamplesOffset))
                .AppendLine(
                    string.Format(UiText.Explorer_LoopSamples, head.LoopStartSample, head.LoopEndSample)
                )
                .AppendLine(string.Format(UiText.Explorer_AuxiliaryFlags0x, head.AuxFlags));

            if (entry == null && head.DataSize == 0)
                continue;

            async Task ExportTrack()
            {
                if (entry == null)
                    return;
                var name = $"{Path.GetFileNameWithoutExtension(path)}-{index}.{entry.ExportExtension}";
                if (await owner.ChooseSavePath(name) is not string target)
                    return;
                owner.SetStatus(UiText.Explorer_Decoding);
                var data = await Task.Run(entry.GetDecoded, token);
                await File.WriteAllBytesAsync(target, data, token);
                owner.SetStatus(string.Format(UiText.Common_FileSaved, target));
            }

            var track = new AudioTrackRow(
                owner,
                title,
                entry?.CanPreview == true ? entry.GetDecoded : null,
                entry == null ? null : () => owner.RunTask(ExportTrack),
                row =>
                {
                    if (activeTrack != row)
                        StopAudio();
                    activeTrack = row;
                }
            );
            if (entry?.CanPreview == true)
                firstPlayable ??= track;
            if (source.Entries.Length > 1)
            {
                var label = CreateLabel($"#{index}", 12, Muted);
                ToolTip.SetTip(label, title);
                rows.Children.Add(GridWithColumns("Auto,*", label, track));
            }
            else
                rows.Children.Add(track);
        }
        Details = details.ToString();
        Content = new ScrollViewer { Content = rows };
    }
}
