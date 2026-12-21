namespace Godbert.Studio.Viewport;

internal static class MaterialReportRows
{
    public static IEnumerable<string> Create(Scene scene, Func<StudioMaterial?, string> describePass)
    {
        yield return "Model\tMesh\tIMC material\tMaterial\tShader\tClient\tSelected passes\tLast draw by material\tAdapter VS\tAdapter PS\tMaterial keys\tMTRL overrides (id@offset+bytes)\tSampler ID\tSampler name\tSlot\tRequested\tResolved\tU\tV\tLOD bias";
        foreach (var part in scene.Parts)
        {
            var surface = part.Surface;
            var binding = surface?.BindingInfo;
            var passes = string.Join(
                " ",
                (surface?.Passes ?? []).Select(pass => $"{pass.Id:X8} VS{pass.Vertex} PS{pass.Pixel}")
            );
            var keys = string.Join(
                " ",
                (binding?.ShaderKeys ?? []).Select(key => $"{key.Category:X8}={key.Value:X8}")
            );
            var constants = string.Join(
                " ",
                (binding?.Overrides ?? []).Select(value => $"{value.Id:X8}@{value.Offset}+{value.Size}")
            );
            var common = string.Join(
                "\t",
                part.ModelPath,
                part.MeshIndex,
                part.Variant,
                surface?.Path,
                surface?.Shader,
                surface?.Client,
                passes,
                describePass(surface),
                binding?.VertexProgram,
                binding?.PixelProgram,
                keys,
                constants
            );
            if (binding == null || binding.Slots.Length == 0)
            {
                yield return common + new string('\t', 8);
                continue;
            }
            foreach (var slot in binding.Slots.OrderBy(slot => slot.Sampler.ParameterId))
            {
                var sampler = slot.Sampler;
                yield return string.Join(
                    "\t",
                    common,
                    sampler.ParameterId.ToString("X8"),
                    slot.Name,
                    sampler.BoundTexture,
                    slot.RequestedPath,
                    slot.ResolvedPath,
                    sampler.AddressU,
                    sampler.AddressV,
                    sampler.LodBias.ToString(System.Globalization.CultureInfo.InvariantCulture)
                );
            }
        }
    }
}
