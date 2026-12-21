using Godbert.Controls;

namespace Godbert.Studio.Animation;

sealed class PreviewVolume : UserControl
{
    readonly Slider level = new()
    {
        Minimum = 0,
        Maximum = 100,
        Value = 20,
        Width = 94,
    };
    readonly Button toggle;
    volatile float gain;
    bool muted = true;

    public event Action? Changed;
    public bool Audible => gain > 0;

    public PreviewVolume()
    {
        toggle = Glyph.Button(
            "",
            "",
            () =>
            {
                if (level.Value == 0)
                    level.Value = 20;
                else
                    SetMuted(!muted);
            }
        );
        level.ValueChanged += (_, _) => SetMuted(level.Value == 0);
        ToolTip.SetTip(level, UiText.Studio_Volume);
        VerticalAlignment = VerticalAlignment.Center;
        Content = HorizontalStack(toggle, level);
        SetMuted(true);
    }

    public void CopyFrom(PreviewVolume other)
    {
        level.Value = other.level.Value;
        SetMuted(other.muted);
    }

    public void SetMuted(bool value)
    {
        muted = value;
        gain = muted ? 0 : (float)(level.Value / 100);
        Glyph.Set(toggle, muted ? "\uF6A9" : "\uF028", muted ? UiText.Studio_Unmute : UiText.Studio_Mute);
        Changed?.Invoke();
    }

    // Called by the audio worker. Never change the Windows device or session volume.
    public void Apply(Span<short> samples)
    {
        float multiplier = gain;
        for (int index = 0; index < samples.Length; index++)
            samples[index] = (short)(samples[index] * multiplier);
    }
}
