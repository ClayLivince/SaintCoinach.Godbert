using System.Numerics;

namespace Godbert.Studio.Rendering;

sealed partial class GpuView
{
    internal sealed record ParticleEntry(int Layer, string? Source, ParticleTrace Particle);

    private List<ParticleEntry>? pendingParticleTrace;
    internal (int Layer, ParticleFilter Filter)? ParticleSelection { get; set; }

    internal async Task<ParticleEntry[]> InspectParticles(CancellationToken token)
    {
        if (pendingParticleTrace != null)
            throw new InvalidOperationException(UiText.Playback_InspectingParticles);
        var entries = new List<ParticleEntry>();
        pendingParticleTrace = entries;
        try
        {
            await Capture().WaitAsync(TimeSpan.FromSeconds(10), token);
            return entries.ToArray();
        }
        finally
        {
            pendingParticleTrace = null;
        }
    }

    internal void BeginParticleFrame() => pendingParticleTrace?.Clear();

    internal void BuildParticles(
        Effect effect,
        float time,
        Matrix4x4 rotation,
        EffectPlacement? placement,
        EffectPose? actor,
        int layer
    )
    {
        ParticleFilter? filter = null;
        if (layer >= 0 && ParticleSelection is { } selected)
        {
            if (selected.Layer == layer)
                filter = selected.Filter;
            else if (selected.Filter.Solo)
                filter = new ParticleFilter(-1, true);
        }
        var trace = layer >= 0 ? pendingParticleTrace : null;
        effect.Build(
            time,
            rotation,
            placement,
            actor,
            RenderEye,
            filter,
            trace == null ? null : particle => trace.Add(new(layer, effect.SourcePath, particle))
        );
    }
}
