using Godbert.Controls;
using Godbert.Studio.Rendering;

namespace Godbert.Studio.Animation;

sealed partial class PlaybackPanel
{
    private readonly string sourcePath;

    private Button CreateParticleInspector()
    {
        int snapshotVersion = 0;
        var button = new Button { Content = UiText.Playback_Particles };
        var selection = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        var details = CreateOutputBox();
        details.Height = 190;
        var previous = new Button { Content = UiText.Playback_PreviousFrame };
        var next = new Button { Content = UiText.Playback_NextFrame };
        var solo = CreateButton(UiText.Playback_Solo, () => SelectParticle(true));
        var hide = CreateButton(UiText.Playback_HideParticle, () => SelectParticle(false));
        var reset = CreateButton(
            UiText.Playback_ShowAll,
            () =>
            {
                gpu.ParticleSelection = null;
                Draw();
            }
        );
        var panel = GridWithRows(
            "Auto,Auto,Auto",
            selection,
            details,
            GridWithColumns("Auto,Auto,Auto,Auto,Auto", previous, next, solo, hide, reset)
        );
        panel.Width = 510;
        var popup = new Flyout { Content = panel };
        button.Flyout = popup;
        previous.Click += (_, _) => Step(-1);
        next.Click += (_, _) => Step(1);

        GpuView.ParticleEntry? Selected() => (selection.SelectedItem as Named<GpuView.ParticleEntry>)?.Value;

        void SelectParticle(bool isolate)
        {
            if (snapshotVersion != layerVersion || Selected() is not { } entry)
                return;
            gpu.ParticleSelection = (entry.Layer, new ParticleFilter(entry.Particle.Index, isolate));
            Draw();
        }

        void Step(int delta)
        {
            Play(false);
            seek.Value = Math.Clamp(seek.Value + delta / 60.0, 0, seek.Maximum);
            RefreshSnapshot();
        }

        selection.SelectionChanged += (_, _) =>
        {
            if (Selected() is not { } entry)
                return;
            var particle = entry.Particle;
            details.Text = string.Format(
                UiText.Playback_ParticleDetails,
                entry.Source,
                particle.EmitterOffset,
                particle.ParticleOffset,
                particle.Born,
                particle.Frame,
                particle.Lifetime,
                particle.Transform.Translation,
                particle.Transform.GetDeterminant(),
                particle.MinimumUv,
                particle.MaximumUv,
                particle.TextureTransform,
                particle.TexturePath,
                particle.SecondaryPath,
                particle.DistortionPath,
                particle.DrawMode,
                particle.DepthTest,
                particle.DepthWrite,
                particle.VertexCount
            );
        };
        popup.Opened += (_, _) =>
        {
            Play(false);
            gpu.ParticleSelection = null;
            RefreshSnapshot();
        };
        return button;

        async void RefreshSnapshot()
        {
            previous.IsEnabled = next.IsEnabled = solo.IsEnabled = hide.IsEnabled = false;
            selection.ItemsSource = null;
            details.Text = UiText.Playback_InspectingParticles;
            snapshotVersion = layerVersion;
            try
            {
                var trace = await gpu.InspectParticles(lifetime.Token);
                if (snapshotVersion != layerVersion || trace.Length == 0)
                {
                    details.Text = UiText.Playback_NoParticles;
                    return;
                }
                selection.ItemsSource = trace
                    .Select(entry => new Named<GpuView.ParticleEntry>(
                        string.Format(
                            UiText.Playback_ParticleLabel,
                            entry.Layer,
                            entry.Particle.Index,
                            entry.Particle.Kind,
                            entry.Particle.ParticleOffset
                        ),
                        entry
                    ))
                    .ToArray();
                selection.SelectedIndex = 0;
                solo.IsEnabled = hide.IsEnabled = true;
            }
            catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
            catch (Exception error)
            {
                details.Text = ErrorMessage(error);
            }
            finally
            {
                previous.IsEnabled = next.IsEnabled = true;
            }
        }
    }
}
