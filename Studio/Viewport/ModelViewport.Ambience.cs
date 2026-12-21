using System.Numerics;
using Godbert.Explorer;
using SaintCoinach.Sound;

namespace Godbert.Studio.Viewport;

sealed partial class ModelViewport
{
    readonly CheckBox ambience = new() { Content = UiText.Viewport_Ambience };
    readonly DispatcherTimer soundTimer = new() { Interval = TimeSpan.FromMilliseconds(150) };
    CancellationTokenSource? soundPlayback;
    volatile AmbientSource[] audible = [];

    void StopAmbience()
    {
        soundPlayback?.Cancel();
        soundPlayback = null;
        audible = [];
    }

    async void UpdateAmbience()
    {
        if (
            ambience.IsChecked != true
            || !view.IsLoaded
            || !View.IsEffectivelyVisible
            || software
            || scene is not { IsTerrain: true } map
            || gpu.RenderEye is not { } ear
            || Lifetime.IsCancellationRequested
        )
        {
            StopAmbience();
            return;
        }
        var right = Vector3.TransformNormal(Vector3.UnitX, Matrix4x4.Transpose(gpu.ViewRotation));
        audible = map.SampleSounds(gpu.SkyState, ear, right);
        if (soundPlayback != null || audible.Length == 0)
            return;
        using var playback = CancellationTokenSource.CreateLinkedTokenSource(Lifetime.Token);
        soundPlayback = playback;
        var token = playback.Token;
        try
        {
            await Task.Run(
                () => AudioPreview.StreamAmbience(map.CreateAmbienceMixer(), () => audible, token),
                token
            );
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (soundPlayback == playback)
            {
                ToolTip.SetTip(ambience, error.Message);
                ambience.IsChecked = false;
            }
        }
        finally
        {
            if (soundPlayback == playback)
                soundPlayback = null;
        }
    }
}
