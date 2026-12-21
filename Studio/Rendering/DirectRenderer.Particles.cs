using System.Numerics;
using Godbert.Workspace;
using SaintCoinach.Graphics.ShPk;
using SharpDX.D3DCompiler;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using Buffer = SharpDX.Direct3D11.Buffer;
using MapFlags = SharpDX.Direct3D11.MapFlags;

namespace Godbert.Studio.Rendering;

sealed partial class DirectRenderer
{
    sealed record ParticleProgram(VertexShader Vertex, InputLayout Layout, PixelShader Pixel);

    public int ApricotDraws { get; private set; }
    readonly Dictionary<byte[], ParticleProgram?> apricot = [];
    readonly Dictionary<string, (VertexShader Shader, InputLayout Layout)> particleVertices = [];
    readonly Dictionary<(int, int), SamplerState> particleSamplers = [];
    static readonly Pixels Neutral = new(1, 1, [255, 255, 255, 255]);
    Buffer? particleAttributes;

    unsafe void UploadParticleAttributes(Effect effect)
    {
        var attributes = effect.Attributes;
        if (attributes.IsEmpty)
            return;
        int bytes = attributes.Length * sizeof(Effect.ParticleAttributes);
        if (particleAttributes == null || particleAttributes.Description.SizeInBytes < bytes)
        {
            particleAttributes?.Dispose();
            particleAttributes = new Buffer(
                device,
                (int)BitOperations.RoundUpToPowerOf2((uint)bytes),
                ResourceUsage.Dynamic,
                BindFlags.VertexBuffer,
                CpuAccessFlags.Write,
                ResourceOptionFlags.None,
                0
            );
        }
        var mapped = ctx.MapSubresource(particleAttributes, 0, MapMode.WriteDiscard, MapFlags.None);
        try
        {
            attributes.CopyTo(
                new Span<Effect.ParticleAttributes>((void*)mapped.DataPointer, attributes.Length)
            );
        }
        finally
        {
            ctx.UnmapSubresource(particleAttributes, 0);
        }
    }

    // Apricot compacts unused interpolators. Match the actual signature, including
    // the gap before TEXCOORD3 on two-set programs, instead of assuming a register.
    ParticleProgram? ParticlePass(Dx11ShaderPack.Stage stage, bool model)
    {
        if (apricot.TryGetValue(stage.Code, out var program))
            return program;
        apricot[stage.Code] = null;
        if (
            stage.Buffers.Any(b =>
                b.Name
                    is not (
                        "g_PS_UvTransform"
                        or "g_PS_Parameters"
                        or "g_PS_InstanceExtraParameters"
                        or "g_PS_DocumentParameters"
                        or "g_PS_ModelSpecificParameters"
                        or "g_ToneMapParameter"
                        or "g_PS_DofCocParam"
                    )
            ) || stage.Samplers.Any(s => !stage.Textures.Any(t => t.Name == s.Name && t.Slot == s.Slot))
        )
            return null;
        try
        {
            using var reflection = new ShaderReflection(stage.Code);
            var inputs = Enumerable
                .Range(0, reflection.Description.InputParameters)
                .Select(reflection.GetInputParameterDescription)
                .ToArray();
            if (
                inputs.Length < 3
                || !string.Equals(inputs[0].SemanticName, "SV_Position", StringComparison.OrdinalIgnoreCase)
                || inputs.Skip(1).Any(p => p.SemanticName != "TEXCOORD" || p.SemanticIndex > 5)
            )
                return null;
            string fields = "",
                assignments = "";
            foreach (var input in inputs.Skip(1))
            {
                int index = input.SemanticIndex;
                string expression = index switch
                {
                    0 => "float4(rgb,alpha)",
                    1 => "uv01",
                    2 => "uv23",
                    3 => model ? "float4(position,o.clip.w)" : "parameters",
                    4 => model ? "normal" : "o.clip",
                    _ => "tangent",
                };
                string type = model && index >= 4 ? "float3" : "float4";
                fields += $"{type} varying{index}:TEXCOORD{index};";
                assignments += $"o.varying{index}={expression};";
            }
            string source = $$"""
                cbuffer ParticleView : register(b0) { row_major float4x4 positionTransform, perspectiveMatrix; };
                {{PositionShader}}
                cbuffer ParticleValues : register(b1) { float4 parameters; };
                struct Output {float4 clip:SV_Position; {{fields}} };
                Output ParticleVS(float3 position:POSITION,float3 rgb:NORMAL,float alpha:TEXCOORD0,
                    float4 uv01:TEXCOORD1,float4 uv23:TEXCOORD2,float3 normal:TEXCOORD3,float3 tangent:TEXCOORD4){
                    Output o;
                    o.clip=ProjectPosition(position);
                    {{assignments}}
                    return o;
                }
                """;
            if (!particleVertices.TryGetValue(source, out var vertex))
            {
                using var code = ShaderBytecode.Compile(
                    source,
                    "ParticleVS",
                    "vs_5_0",
                    ShaderFlags.OptimizationLevel3
                );
                var layout = new InputLayout(
                    device,
                    code,
                    [
                        new("POSITION", 0, Format.R32G32B32_Float, 0, 0),
                        new("NORMAL", 0, Format.R32G32B32_Float, 12, 0),
                        new("TEXCOORD", 0, Format.R32_Float, 32, 0),
                        new("TEXCOORD", 1, Format.R32G32B32A32_Float, 0, 1),
                        new("TEXCOORD", 2, Format.R32G32B32A32_Float, 16, 1),
                        new("TEXCOORD", 3, Format.R32G32B32_Float, 32, 1),
                        new("TEXCOORD", 4, Format.R32G32B32_Float, 44, 1),
                    ]
                );
                particleVertices[source] = vertex = (
                    Own(shared, new VertexShader(device, code)),
                    Own(shared, layout)
                );
            }
            return apricot[stage.Code] = new(
                vertex.Shader,
                vertex.Layout,
                Own(shared, new PixelShader(device, stage.Code))
            );
        }
        catch (SharpDX.SharpDXException ex)
        {
            Settings.Log(ex.Message);
            return null;
        }
    }

    SamplerState ParticleSampler(int address)
    {
        int u = address % 4,
            v = address / 4;
        if (particleSamplers.TryGetValue((u, v), out var sampler))
            return sampler;
        static TextureAddressMode Address(int mode) =>
            mode switch
            {
                1 => TextureAddressMode.Clamp,
                2 => TextureAddressMode.Mirror,
                _ => TextureAddressMode.Wrap,
            };
        var desc = SamplerStateDescription.Default();
        desc.AddressU = Address(u);
        desc.AddressV = Address(v);
        desc.Filter = Filter.MinMagMipLinear;
        return particleSamplers[(u, v)] = Own(shared, new SamplerState(device, desc));
    }

    // Match the game's float4 register blocks. All four UV sets have already
    // been sampled in SC. An identity transform avoids scrolling them twice.
    static readonly Vector4[] IdentityUv = Enumerable
        .Range(0, 4)
        .SelectMany(_ => new[] { Vector4.UnitX, Vector4.UnitY })
        .ToArray();
    static readonly Vector4[] NeutralTone = [Vector4.UnitW];
    static readonly Vector4[] NeutralDof = [Vector4.UnitY];
    readonly Vector4[] particleValues = new Vector4[1];
    readonly Vector4[] shapeValues = new Vector4[1];
    readonly Vector4[] instanceValues = new Vector4[2];
    readonly Vector4[] documentValues = new Vector4[5];
    readonly Vector4[] modelValues = new Vector4[6];

    unsafe bool Particle(Buffer vertices, Effect.Draw d, Draw draw, Vector3? eye)
    {
        if (
            particleAttributes == null
            || d.ColorProgram is not { } stage
            || ParticlePass(stage, d.Model) is not { } pass
        )
            return false;
        foreach (var texture in stage.Textures)
        {
            (Pixels? pixels, int address) = texture.Name switch
            {
                "g_SamplerColor1" => (d.Texture, d.WrapU + 4 * d.WrapV),
                "g_SamplerColor2" => (d.Second, d.SecondU + 4 * d.SecondV),
                "g_SamplerColor3" => (d.Third?.Texture, d.Third?.Address ?? 0),
                "g_SamplerColor4" => (d.Fourth?.Texture, d.Fourth?.Address ?? 0),
                "g_SamplerDistortion" => (d.Distortion, d.DistortionAddress),
                "g_SamplerNormal" => (d.Normal?.Texture, d.Normal?.Address ?? 0),
                "g_SamplerPalette" => (d.Palette, 5 * d.PaletteBorder),
                "g_SamplerReflection_" => (d.Reflection?.Texture, 5),
                "g_DofLutSampler" or "g_ToneMapSampler" => (Neutral, 5),
                _ => (null, 0),
            };
            bool cube = texture.Name == "g_SamplerReflection_";
            if (pixels == null || (cube && d.ReflectionFaces == null))
                return false;
            ctx.PixelShader.SetShaderResource(
                texture.Slot,
                cube ? SharedResourceView(d.ReflectionFaces!, true) : Map(pixels, true)
            );
            ctx.PixelShader.SetSampler(texture.Slot, ParticleSampler(address));
        }
        var camera = eye ?? Vector3.TransformNormal(Vector3.UnitZ * 1000, Matrix4x4.Transpose(draw.Rotation));
        particleValues[0] = new(d.Power, d.PaletteOffset, d.ReflectionPower, d.NormalPower);
        shapeValues[0] = new(d.Power, d.PaletteOffset, 1, 0);
        instanceValues[0] = new(1, d.IgnoreRgb ? 0 : 1, d.IgnoreAlpha ? 0 : 1, 0);
        documentValues[2] = Vector4.One;
        documentValues[4] = new(camera, 1);
        modelValues[0] = new(camera, 1);
        modelValues[1] = new(camera, d.FresnelPower);
        modelValues[2] = d.RimBegin;
        modelValues[3] = d.RimEnd;
        foreach (var buffer in stage.Buffers)
        {
            var registers = buffer.Name switch
            {
                "g_PS_Parameters" => particleValues,
                "g_PS_UvTransform" => IdentityUv,
                "g_PS_InstanceExtraParameters" => instanceValues,
                "g_PS_DocumentParameters" => documentValues,
                "g_PS_ModelSpecificParameters" => modelValues,
                "g_ToneMapParameter" => NeutralTone,
                _ => NeutralDof,
            };
            ctx.PixelShader.SetConstantBuffer(buffer.Slot, UploadRegisters(buffer.Name, registers));
        }
        if (!d.Model)
            ctx.VertexShader.SetConstantBuffer(1, UploadRegisters("ParticleValues", shapeValues));
        ctx.VertexShader.Set(pass.Vertex);
        ctx.PixelShader.Set(pass.Pixel);
        if (d.Blend == AvfxBlendMode.Multiply)
            State(d.Depth, d.Write, NativeMultiply);
        ctx.UpdateSubresource(ref draw, constants);
        ctx.InputAssembler.InputLayout = pass.Layout;
        ctx.InputAssembler.SetVertexBuffers(
            0,
            new VertexBufferBinding(vertices, 40, 0),
            new VertexBufferBinding(particleAttributes, sizeof(Effect.ParticleAttributes), 0)
        );
        ctx.Draw(d.Count, d.First);
        ctx.VertexShader.Set(mainVs);
        ctx.PixelShader.Set(mainPs);
        ctx.PixelShader.SetConstantBuffer(0, constants);
        ctx.PixelShader.SetSampler(0, wrap);
        ctx.PixelShader.SetSampler(1, clamp);
        ApricotDraws++;
        return true;
    }
}
