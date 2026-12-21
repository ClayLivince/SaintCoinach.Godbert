using Godbert.Workspace;
using SaintCoinach.Graphics.ShPk;
using SharpDX.D3DCompiler;
using SharpDX.Direct3D11;
using Buffer = SharpDX.Direct3D11.Buffer;

namespace Godbert.Studio.Rendering;

sealed partial class DirectRenderer
{
    public int HairPasses { get; private set; }
    public int CopyPasses { get; private set; }

    sealed record Pass(VertexShader Vertex, PixelShader Pixel, InputLayout Layout);

    readonly Dictionary<byte[], Pass?> native = [];
    Buffer? material,
        scene;
    readonly float[] parameters = new float[68];

    // Only execute client programs whose input registers and resource use we can supply.
    // A different permutation or an absent SM5 file keeps the preview shader active.
    Pass? Resolve(byte[] bytes, bool hair)
    {
        if (native.TryGetValue(bytes, out var result))
            return result;
        // Several AVFX instances can use the same client program.
        foreach (var pair in native)
            if (pair.Key.AsSpan().SequenceEqual(bytes))
                return pair.Value;
        native[bytes] = null;
        try
        {
            using var shader = new ShaderBytecode(bytes);
            if (!Dx11ShaderPack.SupportsDepthOrCopy(shader.Disassemble(), hair))
                return null;
            using var vs = ShaderBytecode.Compile(
                ShaderSource,
                hair ? "HairVS" : "CopyVS",
                "vs_5_0",
                ShaderFlags.OptimizationLevel3
            );
            var elements = new List<SharpDX.Direct3D11.InputElement>
            {
                new("POSITION", 0, SharpDX.DXGI.Format.R32G32B32_Float, 0, 0),
            };
            if (hair)
            {
                elements.Add(new("TEXCOORD", 2, SharpDX.DXGI.Format.R32G32_Float, 40, 0));
                elements.Add(new("COLOR", 0, SharpDX.DXGI.Format.R32G32B32A32_Float, 48, 0));
            }
            return native[bytes] = new(
                Own(shared, new VertexShader(device, vs.Bytecode)),
                Own(shared, new PixelShader(device, bytes)),
                Own(shared, new InputLayout(device, vs.Bytecode, elements.ToArray()))
            );
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Settings.Log("SM5 pass: " + e.Message);
            return null;
        }
    }

    void Bind(Pass pass, Buffer buffer, int stride)
    {
        ctx.VertexShader.Set(pass.Vertex);
        ctx.PixelShader.Set(pass.Pixel);
        ctx.InputAssembler.InputLayout = pass.Layout;
        ctx.InputAssembler.SetVertexBuffers(0, new VertexBufferBinding(buffer, stride, 0));
    }

    void Restore()
    {
        ctx.VertexShader.Set(mainVs);
        ctx.VertexShader.SetConstantBuffer(0, constants);
        ctx.PixelShader.SetSampler(0, wrap);
        ctx.PixelShader.Set(mainPs);
        ctx.PixelShader.SetConstantBuffer(0, constants);
    }

    bool HairDepth(byte[] bytes, Buffer vertices, int count, Draw draw)
    {
        if (Resolve(bytes, true) is not { } pass)
            return false;
        material ??= Own(shared, Buffer.Create(device, BindFlags.ConstantBuffer, parameters));
        scene ??= Own(shared, Buffer.Create(device, BindFlags.ConstantBuffer, new float[4]));
        parameters[3] = draw.Alpha;
        ctx.UpdateSubresource(parameters, material);
        ctx.UpdateSubresource(ref draw, constants);
        State(true, true, DepthOnly);
        Bind(pass, vertices, 64);
        ctx.PixelShader.SetConstantBuffer(0, material);
        ctx.PixelShader.SetConstantBuffer(1, scene);
        ctx.Draw(count, 0);
        HairPasses++;
        Restore();
        State(true, false, WriteRgb, true);
        return true;
    }

    bool NativeCopy(byte[]? bytes)
    {
        if (bytes == null || Resolve(bytes, false) is not { } pass)
            return false;
        State(false, false, WriteRgb);
        ctx.OutputMerger.SetTargets(screenTarget);
        ctx.PixelShader.SetShaderResource(0, sceneView);
        Bind(pass, fullscreen, 40);
        ctx.Draw(3, 0);
        CopyPasses++;
        ctx.PixelShader.SetShaderResource(0, null);
        ctx.OutputMerger.SetTargets(depth, target);
        Restore();
        return true;
    }
}
