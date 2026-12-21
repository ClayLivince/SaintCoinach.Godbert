using Godbert.Controls;
using Godbert.Desktop;

namespace Godbert.Explorer;

sealed class AudioTrackRow : UserControl
{
    readonly Shell owner;
    readonly Func<byte[]>? decode;
    readonly Action<AudioTrackRow> activate;
    readonly AudioPreview output = new();
    readonly Button play;
    readonly Slider progress = new() { Maximum = 1, VerticalAlignment = VerticalAlignment.Center };
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(50) };
    CancellationTokenSource? loading;
    byte[]? samples;
    WaveAudio.PcmInfo format;
    double startSeconds;
    bool playing;
    bool updating;
    bool seekPending;

    public AudioTrackRow(
        Shell owner,
        string title,
        Func<byte[]>? decode,
        Action? export,
        Action<AudioTrackRow> activate
    )
    {
        this.owner = owner;
        this.decode = decode;
        this.activate = activate;
        play = Glyph.Button("\uF04B", UiText.Common_Play, () => owner.RunTask(() => Play(false)));
        PlaybackShortcut.Register(play);
        var restart = Glyph.Button("\uF2F9", UiText.Common_Restart, () => owner.RunTask(Restart));
        var save = Glyph.Button("\uF019", UiText.Explorer_ExportAudio, () => export?.Invoke());
        save.IsEnabled = export != null;
        play.IsEnabled = restart.IsEnabled = progress.IsEnabled = decode != null;
        ToolTip.SetTip(progress, title);
        Content = GridWithColumns("Auto,Auto,*,Auto", play, restart, progress, save);
        progress.SmallChange = 0.01;
        progress.LargeChange = 0.1;
        progress.ValueChanged += (_, _) =>
        {
            if (!updating && samples != null)
                seekPending = true;
        };
        timer.Tick += (_, _) =>
        {
            try
            {
                if (seekPending)
                    StartAtSlider();
                double position = startSeconds + output.ElapsedSeconds(format);
                if (position >= Duration)
                    Stop();
                else
                    SetProgress(position / Duration);
            }
            catch (Exception error)
            {
                Stop();
                owner.SetStatus(error.Message);
            }
        };
        DetachedFromVisualTree += (_, _) => Stop();
    }

    double Duration => (double)format.Length / format.BytesPerSecond;

    void SetProgress(double value)
    {
        updating = true;
        progress.Value = value;
        updating = false;
    }

    void SetPlaying(bool value)
    {
        playing = value;
        if (value)
            timer.Start();
        else
            timer.Stop();
        Glyph.Set(play, value ? "\uF04C" : "\uF04B", value ? UiText.Common_Pause : UiText.Common_Play);
    }

    public Task Restart() => Play(true);

    async Task Play(bool restart)
    {
        if (decode == null)
            return;
        PlaybackShortcut.Select(play);
        activate(this);
        if (restart)
            SetProgress(0);
        if (loading != null)
        {
            if (!restart)
                Stop();
            return;
        }
        try
        {
            if (playing && !restart)
            {
                output.Pause();
                if (!seekPending)
                    SetProgress((startSeconds + output.ElapsedSeconds(format)) / Duration);
                SetPlaying(false);
                return;
            }
            if (samples != null && !restart && !seekPending && progress.Value < 1)
            {
                output.Resume();
                SetPlaying(true);
                return;
            }
            if (samples == null)
            {
                using var request = new CancellationTokenSource();
                loading = request;
                var token = request.Token;
                Glyph.Set(play, "\uF04C", UiText.Common_Pause);
                try
                {
                    var data = await Task.Run(
                        async () =>
                        {
                            using var buffer = new MemoryStream();
                            await WaveAudio.DecodeAsync(decode(), buffer, token);
                            return buffer.ToArray();
                        },
                        token
                    );
                    if (token.IsCancellationRequested)
                        return;
                    format = WaveAudio.ReadPcm(data);
                    samples = data;
                }
                catch (Exception) when (token.IsCancellationRequested)
                {
                    return;
                }
                finally
                {
                    if (loading == request)
                        loading = null;
                }
            }
            StartAtSlider();
            SetPlaying(true);
        }
        catch
        {
            Stop();
            throw;
        }
    }

    void StartAtSlider()
    {
        seekPending = false;
        startSeconds = progress.Value >= 1 ? 0 : progress.Value * Duration;
        output.Open(samples!, startSeconds);
        output.Play();
    }

    public void Stop()
    {
        loading?.Cancel();
        loading = null;
        SetPlaying(false);
        output.Dispose();
        samples = null;
        seekPending = false;
        SetProgress(0);
    }
}
