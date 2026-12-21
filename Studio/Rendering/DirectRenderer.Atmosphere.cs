using System.Numerics;
using Godbert.Workspace;
using SharpDX.D3DCompiler;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using Buffer = SharpDX.Direct3D11.Buffer;

namespace Godbert.Studio.Rendering;

sealed partial class DirectRenderer
{
    readonly Dictionary<byte[], Pass?> skyPrograms = [];
    DepthStencilState? fogDepth;
    Texture2D? fogCurve;
    ShaderResourceView? fogLut;
    Buffer? dome;
    public int FogDraws,
        StarDraws;

    Pass? SkyProgram(byte[] pixel, byte[]? vertex = null)
    {
        if (skyPrograms.TryGetValue(pixel, out var cached))
            return cached;
        skyPrograms[pixel] = null;
        try
        {
            bool star = vertex != null;
            if (vertex == null)
            {
                using var code = ShaderBytecode.Compile(
                    ShaderSource,
                    "FogVS",
                    "vs_5_0",
                    ShaderFlags.OptimizationLevel3
                );
                vertex = code.Bytecode.Data;
            }
            var elements = new List<SharpDX.Direct3D11.InputElement>
            {
                new("POSITION", 0, Format.R32G32B32_Float, 0, 0),
            };
            if (star)
            {
                elements.Add(new("TEXCOORD", 0, Format.R32G32B32A32_Float, 12, 0));
                elements.Add(new("TEXCOORD", 1, Format.R32G32B32A32_Float, 28, 0));
            }
            var layout = Own(shared, new InputLayout(device, vertex, elements.ToArray()));
            return skyPrograms[pixel] = new(
                Own(shared, new VertexShader(device, vertex)),
                Own(shared, new PixelShader(device, pixel)),
                layout
            );
        }
        catch (SharpDX.SharpDXException e)
        {
            Settings.Log("Sky SHCD: " + e.Message);
            return null;
        }
    }

    void CopySky()
    {
        ctx.PixelShader.SetShaderResource(3, null);
        ctx.PixelShader.SetShaderResource(4, null);
        ctx.CopyResource(color, copy);
    }

    private readonly Dictionary<(byte[] Vertex, byte[] Pixel, bool Occlusion), Pass?> verticalPrograms = [];
    private Texture2D? fogSky;
    private ShaderResourceView? fogSkyView;
    private Buffer? verticalFogConstants;

    private Pass? VerticalProgram(StudioMaterial.FogProgram fog, bool occlusion)
    {
        var key = (fog.Pair.Vertex.Code, fog.Pair.Pixel.Code, occlusion);
        if (verticalPrograms.TryGetValue(key, out var cached))
            return cached;
        try
        {
            var layout = Own(
                shared,
                new InputLayout(
                    device,
                    key.Item1,
                    [
                        new("POSITION", 0, Format.R32G32B32_Float, 0, 0),
                        new("COLOR", 0, Format.R32G32B32A32_Float, occlusion ? 52 : 48, 0),
                    ]
                )
            );
            return verticalPrograms[key] = new(
                Own(shared, new VertexShader(device, key.Item1)),
                Own(shared, new PixelShader(device, key.Item2)),
                layout
            );
        }
        catch (SharpDX.SharpDXException error)
        {
            Settings.Log("Vertical fog SHPK " + error.Message);
            return verticalPrograms[key] = null;
        }
    }

    private void PrepareVerticalFog(Atmosphere sky, Vector3 eye, float scale, float visibility)
    {
        verticalFogConstants = null;
        if (!meshes.Any(entry => entry.Batch.Surface?.VerticalFog != null))
            return;
        fogSky ??= Own(targets, new Texture2D(device, copy.Description));
        fogSkyView ??= Own(targets, new ShaderResourceView(device, fogSky));
        ctx.CopyResource(copy, fogSky);
        var first = sky.Haze;
        var second = sky.Upper;
        var scatter = sky.Scatter;
        verticalFogConstants = Upload(
            "verticalFog",
            [
                sky.Fog.X,
                sky.Fog.Y,
                sky.Fog.Z,
                sky.Fog.W,
                sky.Air.Y,
                sky.Air.W,
                sky.Air.X,
                sky.Air.Z,
                0,
                0,
                .5f / 256 - scale * sky.Air.X,
                -scale,
                first.W,
                sky.MinimumOpacity,
                first.Y * visibility,
                first.Z,
                first.X,
                second.Y * visibility,
                second.Z,
                second.X,
                scatter.W,
                0,
                scatter.Z,
                scatter.X,
                sky.Glow.X,
                sky.Glow.Y,
                sky.Glow.Z,
                scatter.Y,
                eye.X,
                eye.Y,
                eye.Z,
                0,
                sky.Sun.X,
                sky.Sun.Y,
                sky.Sun.Z,
                0,
                0,
                0,
                0,
                0,
            ]
        );
    }

    private bool DrawVerticalFog(GpuView view, Draw draw, GpuBatch batch, Buffer buffer, int first, int count)
    {
        if (
            verticalFogConstants == null
            || batch.Surface?.VerticalFog is not { } fog
            || VerticalProgram(fog, batch.HasSkyOcclusion) is not { } pass
            || view.RenderEye is not { } eye
            || fog.Constants.Length > materialData.Length * sizeof(float)
        )
            return false;
        Array.Clear(materialData);
        System.Buffer.BlockCopy(fog.Constants, 0, materialData, 0, fog.Constants.Length);
        var materialBuffer = Upload("verticalMaterial", materialData);
        var common = Upload(
            "verticalViewport",
            [1f / width, 1f / height, 0, 0, 2f / width, -2f / height, -1, 1]
        );
        var camera = Upload("verticalCamera", Camera(draw, eye));
        var parameters = Upload(
            "verticalParameters",
            [eye.X, eye.Y, eye.Z, view.SceneTime, 1, 1, 1, 1, 1, 1, 1, 1]
        );
        var instance = batch.World(view.SceneTime).Translation;
        Bind(pass, buffer, batch.Stride * sizeof(float));
        ctx.VertexShader.SetConstantBuffer(0, materialBuffer);
        ctx.VertexShader.SetConstantBuffer(1, camera);
        ctx.VertexShader.SetConstantBuffer(2, parameters);
        ctx.VertexShader.SetConstantBuffer(
            3,
            Upload("verticalInstance", [instance.X, instance.Y, instance.Z, 1])
        );
        ctx.PixelShader.SetConstantBuffer(0, materialBuffer);
        ctx.PixelShader.SetConstantBuffer(1, common);
        ctx.PixelShader.SetConstantBuffer(2, camera);
        ctx.PixelShader.SetConstantBuffer(3, verticalFogConstants);
        ctx.PixelShader.SetConstantBuffer(4, parameters);
        ctx.PixelShader.SetShaderResource(0, waterDepthView);
        ctx.PixelShader.SetShaderResource(1, fogSkyView);
        ctx.PixelShader.SetShaderResource(2, fogLut);
        for (int slot = 0; slot < 3; slot++)
            ctx.PixelShader.SetSampler(slot, clamp);
        ctx.DrawIndexed(count, first, 0);
        for (int slot = 0; slot < 3; slot++)
            ctx.PixelShader.SetShaderResource(slot, null);
        Restore();
        FogDraws++;
        return true;
    }

    void DrawFog(GpuView v, Draw draw, Pass pass)
    {
        if (fogDepth == null)
        {
            var state = DepthStencilStateDescription.Default();
            state.DepthWriteMask = DepthWriteMask.Zero;
            state.DepthComparison = Comparison.Greater;
            fogDepth = Own(shared, new DepthStencilState(device, state));
            fogCurve = Own(
                shared,
                new Texture2D(
                    device,
                    new Texture2DDescription
                    {
                        Width = 256,
                        Height = 1,
                        ArraySize = 1,
                        MipLevels = 1,
                        Format = Format.R32G32_Float,
                        SampleDescription = new(1, 0),
                        BindFlags = BindFlags.ShaderResource,
                    }
                )
            );
            fogLut = Own(shared, new ShaderResourceView(device, fogCurve));
        }
        var sky = v.SkyState!;
        var eye = v.RenderEye ?? Vector3.Zero;
        var camera = Camera(draw, eye);
        var air = sky.Air;
        var fog = sky.Fog;
        var glow = sky.Glow;
        float visibility = v.FogScale;
        float far = Math.Max(air.X + (air.Y > 0 ? fog.W / air.Y : 0), air.W > 0 ? air.Z : air.X);
        float span = Math.Max(.0001f, far - air.X),
            scale = 255f / 256 / span;
        float[] curve = new float[512];
        for (int i = 0; i < 256; i++)
        {
            float offset = span * i / 255;
            float mix = far <= air.Z ? 0 : Math.Clamp((air.X + offset - air.Z) * air.W / (far - air.Z), 0, 1);
            curve[i * 2] = visibility * Math.Min(offset * air.Y, fog.W);
            curve[i * 2 + 1] = mix * mix;
        }
        ctx.UpdateSubresource(curve, fogCurve!, 0, 2048);
        PrepareVerticalFog(sky, eye, scale, visibility);
        ctx.PixelShader.SetShaderResource(14, null);
        ctx.CopyResource(opaqueDepth, waterDepth);
        State(false, false, 0);
        ctx.OutputMerger.SetDepthStencilState(fogDepth);
        Bind(pass, fullscreen, 40);
        float z = camera[18 * 4 + 10],
            w = camera[18 * 4 + 11];
        var a = sky.Haze;
        var b = sky.Upper;
        var s = sky.Scatter;
        ctx.PixelShader.SetConstantBuffer(0, Upload("viewport", [1, 1, 1, 1]));
        ctx.PixelShader.SetConstantBuffer(
            1,
            Upload(
                "fog",
                [
                    fog.X,
                    fog.Y,
                    fog.Z,
                    fog.W,
                    glow.X,
                    glow.Y,
                    glow.Z,
                    1,
                    sky.Sun.X,
                    sky.Sun.Y,
                    sky.Sun.Z,
                    1,
                    0,
                    0,
                    0,
                    1f / 512 - scale * air.X,
                    eye.X,
                    eye.Y,
                    eye.Z,
                    scale,
                    z / w,
                    1 / w,
                    0,
                    0,
                ]
            )
        );
        ctx.PixelShader.SetConstantBuffer(
            2,
            Upload(
                "height",
                [
                    a.W,
                    a.X,
                    a.Y * visibility,
                    a.Z,
                    sky.MinimumOpacity,
                    b.X,
                    b.Y * visibility,
                    b.Z,
                    s.X,
                    s.Y,
                    s.Z,
                    s.W,
                ]
            )
        );
        ctx.PixelShader.SetConstantBuffer(3, Upload("clip", camera[40..56]));
        ctx.PixelShader.SetShaderResource(0, waterDepthView);
        ctx.PixelShader.SetShaderResource(1, screen);
        ctx.PixelShader.SetShaderResource(2, fogLut);
        ctx.PixelShader.SetShaderResource(3, null);
        for (int i = 0; i < 4; i++)
            ctx.PixelShader.SetSampler(i, clamp);
        ctx.Draw(3, 0);
        for (int i = 0; i < 3; i++)
            ctx.PixelShader.SetShaderResource(i, null);
        Restore();
        FogDraws++;
    }

    // Six sphere patches. The two UV sets address points, twinkle and the galactic band.
    const int StarSteps = 16,
        StarCount = 6 * StarSteps * StarSteps * 6;

    Buffer StarMesh()
    {
        var stream = new float[StarCount * 11];
        int at = 0;
        void Point(int face, int i, int j)
        {
            float x = i / 8f - 1,
                y = j / 8f - 1,
                u = j * .5f,
                v = (16 - i) * .5f;
            var n = Vector3.Normalize(
                face switch
                {
                    0 => new Vector3(1, y, x),
                    1 => new(-1, y, -x),
                    2 => new(x, 1, y),
                    3 => new(x, -1, -y),
                    4 => new(-x, y, 1),
                    _ => new(x, y, -1),
                }
            );
            n.CopyTo(stream, at);
            at += 3;
            stream[at++] = u;
            stream[at++] = v;
            stream[at++] = 4 * u;
            stream[at++] = 4 * v;
            stream[at++] = u / 4;
            stream[at++] = v / 2 + .5f;
            stream[at++] = 1;
            stream[at++] = Math.Max(0, 1 - Math.Abs(n.Y) * 4);
        }
        for (int f = 0; f < 6; f++)
        for (int j = 0; j < StarSteps; j++)
        for (int i = 0; i < StarSteps; i++)
        {
            Point(f, i, j);
            Point(f, i + 1, j);
            Point(f, i, j + 1);
            Point(f, i, j + 1);
            Point(f, i + 1, j);
            Point(f, i + 1, j + 1);
        }
        return Own(shared, Buffer.Create(device, BindFlags.VertexBuffer, stream));
    }

    void DrawStars(GpuView v, Draw draw)
    {
        if (v.SkyState?.Stars is not { } stars || SkyProgram(stars.Pixel, stars.Vertex) is not { } pass)
            return;
        CopySky();
        State(false, false, 0);
        Bind(pass, dome ??= StarMesh(), 44);
        var rotation = new Matrix4x4(
            -.707107f,
            -.704416f,
            -.061628f,
            0,
            0,
            .087156f,
            -.996195f,
            0,
            .707107f,
            -.704416f,
            -.061628f,
            0,
            0,
            0,
            0,
            1
        );
        float[] world = new float[12],
            clip = new float[16];
        MatrixRows(world, 0, rotation, 3);
        MatrixRows(
            clip,
            0,
            rotation * Matrix4x4.CreateTranslation(v.RenderEye ?? Vector3.Zero) * draw.ClipTransform
        );
        var k = v.SkyState.StarIntensity;
        var param = Upload(
            "star",
            [
                .000554f,
                .000985f,
                1.418846f,
                v.SceneTime % 1,
                k.X,
                k.Y,
                k.Z,
                k.W,
                10,
                0,
                0,
                0,
                0,
                0,
                0,
                0,
                1,
                1,
                0,
                0,
            ]
        );
        ctx.VertexShader.SetConstantBuffer(0, Upload("dome", world));
        ctx.VertexShader.SetConstantBuffer(2, Upload("domeClip", clip));
        ctx.VertexShader.SetConstantBuffer(3, param);
        ctx.PixelShader.SetConstantBuffer(0, param);
        ctx.PixelShader.SetConstantBuffer(
            1,
            Upload("common", [0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1])
        );
        ctx.PixelShader.SetShaderResource(0, Map(stars.Points, true));
        ctx.PixelShader.SetShaderResource(1, Map(stars.Band, true));
        ctx.PixelShader.SetShaderResource(2, Map(stars.Noise, true));
        ctx.PixelShader.SetShaderResource(3, screen);
        for (int i = 0; i < 4; i++)
            ctx.PixelShader.SetSampler(i, i == 3 ? clamp : wrap);
        ctx.Draw(StarCount, 0);
        ctx.PixelShader.SetShaderResource(3, null);
        ctx.PixelShader.SetSampler(1, clamp);
        Restore();
        StarDraws++;
    }
}
