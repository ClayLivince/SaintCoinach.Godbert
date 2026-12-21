using System.Numerics;
using Godbert.Workspace;
using SaintCoinach.Graphics.ShPk;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using Buffer = SharpDX.Direct3D11.Buffer;

namespace Godbert.Studio.Rendering;

sealed partial class DirectRenderer
{
    public int CloudDraws { get; private set; }
    readonly Dictionary<(byte[], byte[]), Pass?> cloudPrograms = [];
    readonly Dictionary<bool, (Buffer Mesh, int Count)> cloudMeshes = [];
    readonly Dictionary<(string, int), Buffer> clientConstants = [];

    Buffer Upload(string name, float[] data) => UploadRegisters(name, data);

    Buffer UploadRegisters<T>(string name, T[] data)
        where T : unmanaged
    {
        var key = (name, data.Length * System.Runtime.CompilerServices.Unsafe.SizeOf<T>() / sizeof(float));
        if (!clientConstants.TryGetValue(key, out var buffer))
            clientConstants[key] = buffer = Own(
                shared,
                Buffer.Create(device, BindFlags.ConstantBuffer, data)
            );
        else
            ctx.UpdateSubresource(data, buffer);
        return buffer;
    }

    static void MatrixRows(float[] data, int start, Matrix4x4 m, int rows = 4)
    {
        for (int r = 0; r < rows; r++)
        for (int c = 0; c < 4; c++)
            data[(start + r) * 4 + c] = m[c, r];
    }

    static float[] Camera(Draw draw, Vector3 eye)
    {
        var view = Matrix4x4.CreateTranslation(-eye) * draw.Rotation;
        Matrix4x4.Invert(view, out var world);
        var vp = draw.ClipTransform;
        // Recovering a perspective matrix from inverse view and VP loses
        // precision in the near-plane term at large world coordinates.
        var projection = draw.Perspective;
        if (projection.M11 == 0)
        {
            vp *= Matrix4x4.CreateScale(1, 1, .5f) * Matrix4x4.CreateTranslation(0, 0, .5f);
            projection = world * vp;
        }
        Matrix4x4.Invert(vp, out var inverse);
        Matrix4x4.Invert(projection, out var ray);
        var data = new float[236];
        foreach (int i in new[] { 0, 26 })
        {
            MatrixRows(data, i, view, 3);
            MatrixRows(data, i + 3, world, 3);
            MatrixRows(data, i + 6, vp);
            MatrixRows(data, i + 10, inverse);
        }
        MatrixRows(data, 14, ray);
        MatrixRows(data, 18, projection);
        MatrixRows(data, 22, projection);
        MatrixRows(data, 40, projection);
        MatrixRows(data, 44, ray);
        MatrixRows(data, 48, Matrix4x4.Identity);
        MatrixRows(data, 52, Matrix4x4.Identity, 3);
        MatrixRows(data, 55, world, 3);
        return data;
    }

    Pass? CloudPass(Dx11ShaderPack.Pair? pair)
    {
        if (pair == null)
            return null;
        var key = (pair.Vertex.Code, pair.Pixel.Code);
        if (cloudPrograms.TryGetValue(key, out var pass))
            return pass;
        cloudPrograms[key] = null;
        if (
            pair.Vertex.Buffers.Concat(pair.Pixel.Buffers)
                .Any(b =>
                    b.Name
                        is not (
                            "g_WorldMatrix"
                            or "g_CameraParameter"
                            or "g_CommonParameter"
                            or "g_VSParam"
                            or "g_PSParam"
                        )
                )
            || pair.Vertex.Textures.Length != 0
            || pair.Pixel.Textures.Any(t => t.Name != "g_Sampler0" || t.Slot != 0)
        )
            return null;
        try
        {
            var layout = Own(
                shared,
                new InputLayout(
                    device,
                    key.Item1,
                    [
                        new("POSITION", 0, Format.R32G32B32A32_Float, 0, 0),
                        new("TEXCOORD", 0, Format.R32G32_Float, 16, 0),
                    ]
                )
            );
            return cloudPrograms[key] = new(
                Own(shared, new VertexShader(device, key.Item1)),
                Own(shared, new PixelShader(device, key.Item2)),
                layout
            );
        }
        catch (SharpDX.SharpDXException e)
        {
            Settings.Log("Cloud SHPK: " + e.Message);
            return null;
        }
    }

    (Buffer Mesh, int Count) CloudMesh(bool band)
    {
        if (cloudMeshes.TryGetValue(band, out var mesh))
            return mesh;
        const int steps = 64;
        var data = new float[steps * steps * 36];
        int at = 0;
        void Point(int i, int j)
        {
            float u = (float)i / steps,
                v = (float)j / steps;
            float x = 1 - 2 * u,
                z = 2 * v - 1;
            x *= Math.Abs(x);
            z *= Math.Abs(z);
            data[at++] = band ? MathF.Sin(MathF.Tau * u) : x;
            data[at++] = band ? -v : -x * x - z * z;
            data[at++] = band ? -MathF.Cos(MathF.Tau * u) : z;
            data[at++] = 1;
            data[at++] = band ? 3 * u : -x;
            data[at++] = band ? v : z;
        }
        for (int j = 0; j < steps; j++)
        for (int i = 0; i < steps; i++)
        {
            Point(i, j);
            Point(i + 1, j);
            Point(i, j + 1);
            Point(i, j + 1);
            Point(i + 1, j);
            Point(i + 1, j + 1);
        }
        return cloudMeshes[band] = (Own(shared, Buffer.Create(device, BindFlags.VertexBuffer, data)), at / 6);
    }

    void DrawCloud(GpuView v, Draw draw, Pass pass, bool band)
    {
        var sky = v.SkyState!;
        var pair = (band ? sky.BandProgram : sky.SheetProgram)!;
        var eye = v.RenderEye ?? Vector3.Zero;
        var sun = sky.Sun;
        var d = sky.CloudDiffuse * sky.CloudDiffuse;
        var a = sky.CloudAmbient * sky.CloudAmbient;
        var lean = new Vector2(sun.X, Math.Abs(sun.Z));
        lean *= .5f / Math.Max(.0001f, lean.Length());
        float up = Math.Abs(sun.Y);
        var world = band
            ? Matrix4x4.CreateScale(2000, 2000 + eye.Y, 2000)
                * Matrix4x4.CreateTranslation(eye.X, -eye.Y, eye.Z)
            : Matrix4x4.CreateScale(20000, 2000, 20000)
                * Matrix4x4.CreateTranslation(
                    MathF.Round(eye.X / 4000) * 4000,
                    1000,
                    MathF.Round(eye.Z / 4000) * 4000
                );
        float[] matrix = new float[12];
        MatrixRows(matrix, 0, world, 3);
        var buffers = new Dictionary<string, Buffer>
        {
            ["g_WorldMatrix"] = Upload("world", matrix),
            ["g_CameraParameter"] = Upload("camera", Camera(draw, eye)),
            ["g_CommonParameter"] = Upload("common", [0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1]),
            ["g_PSParam"] = Upload(
                "cloudPS",
                [sun.X, sun.Y, sun.Z, .5f, d.X, d.Y, d.Z, 1, a.X, a.Y, a.Z, 0, 2, 0, 10, -5, .125f, 50, 1, 0]
            ),
            ["g_VSParam"] = Upload(
                "cloudVS",
                band
                    ?
                    [
                        1,
                        1,
                        0,
                        0,
                        lean.X,
                        lean.Y,
                        sky.Reach * (.25f + .75f * up),
                        sky.Reach * .75f * (1 - up),
                        0,
                        0,
                        0,
                        0,
                        sun.X,
                        sun.Y,
                        sun.Z,
                        .5f,
                        eye.X,
                        eye.Y,
                        eye.Z,
                        eye.Y / 1000,
                    ]
                    : [10, 10, 0, 0, 1, 1, 1, 1, 0, 0, 0, 0, sun.X, sun.Y, sun.Z, 0, eye.X, eye.Y, eye.Z, 0]
            ),
        };
        State(false, false, 5);
        var mesh = CloudMesh(band);
        Bind(pass, mesh.Mesh, 24);
        foreach (var r in pair.Vertex.Buffers)
            ctx.VertexShader.SetConstantBuffer(r.Slot, buffers[r.Name]);
        foreach (var r in pair.Pixel.Buffers)
            ctx.PixelShader.SetConstantBuffer(r.Slot, buffers[r.Name]);
        ctx.PixelShader.SetSampler(0, wrap);
        ctx.PixelShader.SetShaderResource(0, Map(band ? sky.CloudBand : sky.CloudSheet, true));
        ctx.Draw(mesh.Count, 0);
        CloudDraws++;
    }

    public int WaterDraws { get; private set; }
    RenderTargetView waveWrite = null!;
    DepthStencilView waveDepth = null!;
    ShaderResourceView waveRead = null!;
    readonly Dictionary<float[], Buffer> waveMeshes = [];
    readonly Dictionary<(byte[], byte[]), Pass?> waterPrograms = [];

    Pass? WaveProgram(Dx11ShaderPack.Pair pair)
    {
        var key = (pair.Vertex.Code, pair.Pixel.Code);
        if (waterPrograms.TryGetValue(key, out var cached))
            return cached;
        waterPrograms[key] = null;
        if (
            pair
                .Vertex.Buffers.Concat(pair.Pixel.Buffers)
                .Any(r =>
                    r.Name
                        is not (
                            "g_MaterialParameter"
                            or "g_CameraParameter"
                            or "g_InstanceParameter"
                            or "g_WaterParameter"
                        )
                )
        )
            return null;
        try
        {
            SharpDX.Direct3D11.InputElement Element(string name, int offset, int index = 0) =>
                new(name, index, Format.R32G32B32A32_Float, offset * 16, 0);
            var layout = Own(
                shared,
                new InputLayout(
                    device,
                    key.Item1,
                    [
                        Element("POSITION", 0),
                        Element("NORMAL", 1),
                        Element("COLOR", 2),
                        Element("COLOR", 3, 1),
                        Element("TEXCOORD", 4),
                        Element("TEXCOORD", 5, 1),
                        Element("TEXCOORD", 6, 2),
                        Element("BINORMAL", 7),
                        Element("TANGENT", 8),
                    ]
                )
            );
            return waterPrograms[key] = new(
                Own(shared, new VertexShader(device, key.Item1)),
                Own(shared, new PixelShader(device, key.Item2)),
                layout
            );
        }
        catch (SharpDX.SharpDXException e)
        {
            Settings.Log("Water SHPK: " + e.Message);
            return null;
        }
    }

    void DrawWaterNormals(GpuView v, Draw draw)
    {
        ctx.PixelShader.SetShaderResource(15, null);
        ctx.OutputMerger.SetTargets(waveDepth, waveWrite);
        State(true, true, WriteRgba);
        ctx.ClearDepthStencilView(waveDepth, DepthStencilClearFlags.Depth, 1, 0);
        ctx.ClearRenderTargetView(waveWrite, new(0, 0, 0, 0));
        var eye = v.RenderEye ?? Vector3.Zero;
        var view = Matrix4x4.CreateTranslation(-eye) * draw.Rotation;
        float time = v.SceneTime;
        // g_WaterParameter declares nineteen float4 registers.
        float[] water = new float[19 * 4];
        var viewport = new Vector4(width, height, 0, 0);
        var pixels = new Vector4(1f / width, 1f / height, 0, 0);
        viewport.CopyTo(water, 4);
        pixels.CopyTo(water, 8);
        viewport.CopyTo(water, 12);
        pixels.CopyTo(water, 16);
        (pixels * 2).CopyTo(water, 20);
        draw.Fog.CopyTo(water, 56);
        Vector4.One.CopyTo(water, 72);
        water[0] = water[1] = water[2] = water[3] = time;
        water[54] = water[55] = water[63] = 1;
        var camera = Upload("camera", Camera(draw, eye));
        var clock = Upload("water", water);
        ctx.PixelShader.SetSampler(1, wrap);
        foreach (var (batch, _, _) in meshes)
        {
            if (
                !batch.Visible(v.SkyState)
                || batch.WaterVertices is not { } vertices
                || batch.Surface?.WaterNormals is not { } data
                || batch.Surface.Path == v.HiddenMaterial
                || WaveProgram(data.Pair) is not { } pass
            )
                continue;
            if (!waveMeshes.TryGetValue(vertices, out var buffer))
                waveMeshes[vertices] = buffer = Own(
                    assets,
                    Buffer.Create(device, BindFlags.VertexBuffer, vertices)
                );
            Bind(pass, buffer, 144);
            float[] instance = new float[16];
            MatrixRows(instance, 0, batch.World(time) * view, 3);
            instance[15] = 1;
            var model = Upload("waterInstance", instance);
            Array.Clear(materialData);
            System.Buffer.BlockCopy(
                data.Constants,
                0,
                materialData,
                0,
                Math.Min(data.Constants.Length, materialData.Length * 4)
            );
            var materialBuffer = Upload("waterMaterial", materialData);
            Buffer Resolve(string name) =>
                name switch
                {
                    "g_MaterialParameter" => materialBuffer,
                    "g_InstanceParameter" => model,
                    "g_CameraParameter" => camera,
                    _ => clock,
                };
            foreach (var r in data.Pair.Vertex.Buffers)
                ctx.VertexShader.SetConstantBuffer(r.Slot, Resolve(r.Name));
            foreach (var r in data.Pair.Pixel.Buffers)
                ctx.PixelShader.SetConstantBuffer(r.Slot, Resolve(r.Name));
            ctx.PixelShader.SetShaderResource(0, Map(data.Wave, true));
            ctx.PixelShader.SetShaderResource(1, Map(data.Second, true));
            ctx.Draw(vertices.Length / 36, 0);
            WaterSubmitted.Add(batch.Surface);
            WaterDraws++;
        }
        Restore();
        ctx.PixelShader.SetSampler(1, clamp);
        ctx.OutputMerger.SetTargets(depth, target);
        ctx.PixelShader.SetShaderResource(15, waveRead);
    }

    public int GeometryDraws { get; private set; }

    sealed record Geometry(VertexShader Shader, InputLayout Layout);

    readonly Dictionary<(byte[], int), Geometry?> geometries = [];
    readonly Dictionary<uint[], Buffer> attributeBuffers = [];

    Geometry? GeometryPass(GpuBatch batch)
    {
        if (batch.ShaderAttributes == null || batch.Surface?.Native?.Vertex is not { } vs)
            return null;
        if (geometries.TryGetValue((vs.Code, batch.Stride), out var cached))
            return cached;
        geometries[(vs.Code, batch.Stride)] = null;
        try
        {
            var layout = Own(
                shared,
                new InputLayout(
                    device,
                    vs.Code,
                    [
                        new("POSITION", 0, Format.R32G32B32_Float, 0, 0),
                        new("NORMAL", 0, Format.R32G32B32_Float, 12, 0),
                        new("TEXCOORD", 0, Format.R16G16B16A16_Float, 0, 1),
                        new("COLOR", 0, Format.R8G8B8A8_UNorm, 8, 1),
                        new("COLOR", 1, Format.R32G32B32_Float, (batch.Stride - 3) * sizeof(float), 0),
                        new("BINORMAL", 0, Format.R8G8B8A8_UNorm, 12, 1),
                        new("TANGENT", 0, Format.R8G8B8A8_UNorm, 16, 1),
                        new("TEXCOORD", 1, Format.R16G16B16A16_Float, 20, 1),
                    ]
                )
            );
            return geometries[(vs.Code, batch.Stride)] = new(
                Own(shared, new VertexShader(device, vs.Code)),
                layout
            );
        }
        catch (SharpDX.SharpDXException e)
        {
            shaderFailures[vs.Code] = e.Message;
            Settings.Log("Material vertex SHPK: " + e.Message);
            return null;
        }
    }

    Buffer? geometryCamera;
    Matrix4x4? lastInstance,
        lastWorld;
    readonly float[] instanceRows = new float[198 * 4],
        worldRows = new float[24];

    void ClientGeometry(GpuView v, Draw draw, GpuBatch batch, Buffer positions, Geometry program)
    {
        var attributes = batch.ShaderAttributes!;
        if (!attributeBuffers.TryGetValue(attributes, out var extra))
            attributeBuffers[attributes] = extra = Own(
                assets,
                Buffer.Create(device, BindFlags.VertexBuffer, attributes)
            );
        ctx.VertexShader.Set(program.Shader);
        ctx.InputAssembler.InputLayout = program.Layout;
        ctx.InputAssembler.SetVertexBuffers(
            0,
            new VertexBufferBinding(positions, batch.Stride * 4, 0),
            new VertexBufferBinding(extra, TangentFrame.AttributeStride * sizeof(uint), 0)
        );
        var eye = v.RenderEye ?? Vector3.Zero;
        var matrix = batch.World(v.SceneTime) * (Matrix4x4.CreateTranslation(-eye) * draw.Rotation);
        var vs = batch.Surface!.Native!.Vertex!;
        foreach (var binding in vs.Buffers)
        {
            Buffer value;
            switch (binding.Name)
            {
                case "g_CameraParameter":
                    value = geometryCamera ??= Upload("camera", Camera(draw, eye));
                    break;
                case "g_PreviousInstancingData":
                case "g_InstancingData":
                case "g_WorldViewMatrix":
                    bool instance = binding.Name != "g_WorldViewMatrix";
                    var rows = instance ? instanceRows : worldRows;
                    ref var previous = ref (instance ? ref lastInstance : ref lastWorld);
                    if (batch.Instances is { } placements && instance)
                    {
                        for (int i = 0; i < placements.Length; i++)
                        {
                            MatrixRows(rows, i * 6, placements[i] * matrix, 3);
                            rows[i * 24 + 12] = 1;
                            rows[i * 24 + 13] = v.SceneTime * 2;
                            rows[i * 24 + 14] = .5f;
                            rows[i * 24 + 19] = 1;
                        }
                        value = Upload("view", rows);
                        previous = null;
                    }
                    else if (previous == matrix)
                        value = clientConstants[("view", rows.Length)];
                    else
                    {
                        MatrixRows(rows, 0, matrix, 3);
                        if (instance)
                        {
                            rows[12] = 1;
                            rows[13] = v.SceneTime * 2;
                            rows[14] = .5f;
                            rows[19] = 1;
                        }
                        else
                            MatrixRows(rows, 3, matrix, 3);
                        value = Upload("view", rows);
                        previous = matrix;
                    }
                    break;
                case "g_WavingParam":
                case "g_PreviousWavingParam":
                    var wind = v.WorldMotion(batch.Surface);
                    var direction = Vector3.TransformNormal(new Vector3(wind.X, 0, wind.Y), draw.Rotation);
                    var cross = Vector3.TransformNormal(new Vector3(-wind.Y, 0, wind.X), draw.Rotation);
                    value = Upload(
                        "waving",
                        [direction.X, direction.Y, direction.Z, 0, cross.X, cross.Y, cross.Z, 0, 1, 1, .2f, 1]
                    );
                    break;
                case "g_ConnectionVertex":
                    // CPU deformation has already placed the mesh. The optional seam
                    // search uses an empty connection list and no previous frame.
                    value = Upload("connections", [0, 0, 0, 0]);
                    ctx.VertexShader.SetShaderResource(0, null);
                    ctx.VertexShader.SetShaderResource(1, null);
                    break;
                case "g_MaterialParameter":
                    value = inputs[0];
                    break;
                case "g_InstanceParameter":
                    value = inputs[3];
                    break;
                default:
                    value = Upload("model", [1, 0, 0, 0]);
                    break;
            }
            // The BG pixel program indexes six rows per instance, just like its vertex stage.
            if (binding.Name == "g_InstancingData")
                ctx.PixelShader.SetConstantBuffer(batch.Surface.Native.UsesNoiseTable ? 4 : 3, value);
            ctx.VertexShader.SetConstantBuffer(binding.Slot, value);
        }
        if (batch.Instances == null)
            ctx.Draw(batch.VertexCount, 0);
        else
        {
            ctx.DrawInstanced(batch.VertexCount, batch.Copies, 0, 0);
            InstancedDraws++;
        }
        GeometryDraws++;
    }
}
