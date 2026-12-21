using System.Numerics;
using Godbert.Workspace;
using SaintCoinach.Graphics.ShPk;
using SharpDX.D3DCompiler;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using Buffer = SharpDX.Direct3D11.Buffer;

namespace Godbert.Studio.Rendering;

sealed partial class DirectRenderer
{
    const int ShadowSize = 1536;
    bool lightingReady;
    RenderTargetView? crystalWrite;
    ShaderResourceView? crystalRead;
    SamplerState wrap = null!,
        clamp = null!;
    VertexShader materialVs = null!;
    PixelShader depthPs = null!;
    ShaderResourceView shadowRead = null!,
        normalRead = null!,
        surfaceRead = null!,
        propertiesRead = null!,
        zRead = null!;
    DepthStencilView shadowDepth = null!,
        preDepth = null!;
    RenderTargetView shadowWrite = null!,
        normalWrite = null!,
        surfaceWrite = null!,
        propertiesWrite = null!;
    internal readonly HashSet<StudioMaterial> Paired = new(ReferenceEqualityComparer.Instance);
    internal readonly HashSet<StudioMaterial> WaterSubmitted = new(ReferenceEqualityComparer.Instance);
    internal readonly HashSet<StudioMaterial> Submitted = new(ReferenceEqualityComparer.Instance);
    readonly Dictionary<byte[], PixelShader?> programs = [];
    readonly Dictionary<byte[], string> shaderFailures = [];

    internal string? FallbackReason(StudioMaterial material)
    {
        if (material.Native is not { } pass)
            return null;
        if (shaderFailures.TryGetValue(pass.Code, out var failure))
            return failure;
        if (pass.Vertex is { } vs)
        {
            if (shaderFailures.TryGetValue(vs.Code, out var layout))
                return layout;
            return Submitted.Contains(material) && !Paired.Contains(material)
                ? UiText.Viewport_MissingAttributes
                : null;
        }
        return $"{pass.Geometry.Issue} {pass.Geometry.Resource}".TrimEnd();
    }

    readonly Buffer[] inputs = new Buffer[5];
    readonly float[] materialData = new float[1024],
        custom = new float[48];
    public int MaterialDraws { get; private set; }
    static readonly Lazy<(byte[], byte[])> LightingCode = new(() =>
    {
        using var vs = ShaderBytecode.Compile(
            ShaderSource,
            "MaterialVS",
            "vs_5_0",
            ShaderFlags.OptimizationLevel3
        );
        using var ps = ShaderBytecode.Compile(
            ShaderSource,
            "DepthPS",
            "ps_5_0",
            ShaderFlags.OptimizationLevel3
        );
        return (vs.Bytecode.Data, ps.Bytecode.Data);
    });

    Buffer? noiseTable;

    // cNoiseTables0 reads X as an integer permutation and Y as a floating-point
    // sample. The client creates the table at runtime. The preview uses its own
    // stable seed so a seek, camera change or device reset never moves the pattern.
    private static float[] PreviewNoise()
    {
        var random = new Random(1701);
        int[] order = Enumerable.Range(0, 256).ToArray();
        random.Shuffle(order);
        var data = new float[256 * 4];
        for (int row = 0; row < order.Length; row++)
        {
            data[row * 4] = BitConverter.Int32BitsToSingle(order[row]);
            data[row * 4 + 1] = random.NextSingle();
        }
        return data;
    }

    void AllocateLighting()
    {
        if (materialVs == null)
        {
            var (vs, ps) = LightingCode.Value;
            materialVs = Own(shared, new VertexShader(device, vs));
            depthPs = Own(shared, new PixelShader(device, ps));
            var camera = new float[59 * 4];
            foreach (int row in new[] { 3, 55 })
                for (int i = 0; i < 3; i++)
                    camera[(row + i) * 4 + i] = 1;
            var instance = new float[198 * 4];
            instance[3] = instance[19] = 1;
            for (int i = 7; i <= 8; i++)
                instance[4 * i] = instance[4 * i + 1] = instance[4 * i + 2] = 1;
            float[][] data = [materialData, new float[20], camera, instance, custom];
            for (int i = 0; i < inputs.Length; i++)
                inputs[i] = Own(shared, Buffer.Create(device, BindFlags.ConstantBuffer, data[i]));
        }
        Texture2D Texture(Format format, BindFlags flags, bool shadow = false) =>
            Own(
                targets,
                new Texture2D(
                    device,
                    new Texture2DDescription
                    {
                        Width = shadow ? ShadowSize : width,
                        Height = shadow ? ShadowSize : height,
                        Format = format,
                        ArraySize = 1,
                        MipLevels = 1,
                        SampleDescription = new(1, 0),
                        BindFlags = flags,
                    }
                )
            );
        RenderTargetView Color(out ShaderResourceView view, bool shadow = false)
        {
            var t = Texture(
                shadow ? Format.R32_Float : Format.R8G8B8A8_UNorm,
                BindFlags.RenderTarget | BindFlags.ShaderResource,
                shadow
            );
            view = Own(targets, new ShaderResourceView(device, t));
            return Own(targets, new RenderTargetView(device, t));
        }
        shadowWrite = Color(out shadowRead, true);
        shadowDepth = Own(
            targets,
            new DepthStencilView(device, Texture(Format.D32_Float, BindFlags.DepthStencil, true))
        );
        normalWrite = Color(out normalRead);
        surfaceWrite = Color(out surfaceRead);
        waveWrite = Color(out waveRead);
        waveDepth = Own(
            targets,
            new DepthStencilView(device, Texture(Format.D32_Float, BindFlags.DepthStencil))
        );
        propertiesWrite = Color(out propertiesRead);
        var z = Texture(Format.R32_Typeless, BindFlags.DepthStencil | BindFlags.ShaderResource);
        preDepth = Own(
            targets,
            new DepthStencilView(
                device,
                z,
                new DepthStencilViewDescription
                {
                    Format = Format.D32_Float,
                    Dimension = DepthStencilViewDimension.Texture2D,
                }
            )
        );
        zRead = Own(
            targets,
            new ShaderResourceView(
                device,
                z,
                new ShaderResourceViewDescription
                {
                    Format = Format.R32_Float,
                    Dimension = SharpDX.Direct3D.ShaderResourceViewDimension.Texture2D,
                    Texture2D = new ShaderResourceViewDescription.Texture2DResource { MipLevels = 1 },
                }
            )
        );
        lightingReady = true;
    }

    PixelShader? Program(StudioMaterial.MaterialPass pass)
    {
        if (programs.TryGetValue(pass.Code, out var cached))
            return cached;
        programs[pass.Code] = null;
        try
        {
            using var code = new ShaderBytecode(pass.Code);
            if (pass.Constants.Length > materialData.Length * 4)
            {
                shaderFailures[pass.Code] = string.Format(
                    UiText.Viewport_ConstantSize,
                    pass.Constants.Length,
                    materialData.Length * 4
                );
                return null;
            }
            if (
                !Dx11ShaderPack.SupportsGBuffer(
                    code.Disassemble(),
                    pass.Kind,
                    pass.Inputs.Length,
                    pass.BackgroundDetail != null,
                    pass.ReflectionMap
                )
            )
            {
                shaderFailures[pass.Code] = string.Format(
                    UiText.Viewport_GBufferMismatch,
                    pass.Kind,
                    pass.Inputs.Length
                );
                return null;
            }
            return programs[pass.Code] = Own(shared, new PixelShader(device, pass.Code));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            shaderFailures[pass.Code] = ex.Message;
            Settings.Log("SHPK G-buffer " + ex.Message);
            return null;
        }
    }

    readonly Dictionary<object, ShaderResourceView> sharedResourceViews = new(
        ReferenceEqualityComparer.Instance
    );

    ShaderResourceView SharedResourceView(object source, bool cube = false)
    {
        if (sharedResourceViews.TryGetValue(source, out var held))
            return held;
        ShaderResourceView view;
        if (source is uint[] profiles)
        {
            using var data = new Buffer(
                device,
                new BufferDescription
                {
                    SizeInBytes = profiles.Length * 4,
                    BindFlags = BindFlags.ShaderResource,
                    OptionFlags = ResourceOptionFlags.BufferStructured,
                    StructureByteStride = 128,
                }
            );
            ctx.UpdateSubresource(profiles, data);
            view = new ShaderResourceView(device, data);
        }
        else
        {
            var layers = source as Pixels[];
            int w = layers?[0].Width ?? 8,
                h = layers?[0].Height ?? 32;
            using var tex = new Texture2D(
                device,
                new Texture2DDescription
                {
                    Width = w,
                    Height = h,
                    ArraySize = layers?.Length ?? 1,
                    OptionFlags = cube ? ResourceOptionFlags.TextureCube : ResourceOptionFlags.None,
                    MipLevels = 1,
                    SampleDescription = new(1, 0),
                    Format = layers == null ? Format.R16G16B16A16_Float : Format.B8G8R8A8_UNorm,
                    BindFlags = BindFlags.ShaderResource,
                }
            );
            if (layers == null)
                ctx.UpdateSubresource((byte[])source, tex, 0, w * 8);
            else
                for (int i = 0; i < layers.Length; i++)
                    ctx.UpdateSubresource(layers[i].Bgra, tex, i, w * 4);
            view = new ShaderResourceView(device, tex);
        }
        return sharedResourceViews[source] = Own(assets, view);
    }

    void BindCharacter(StudioMaterial.MaterialPass pass)
    {
        var data = pass.Character!;
        int slot = 0;
        if (pass.Kind is 9 or 11)
            ctx.PixelShader.SetShaderResource(slot++, SharedResourceView(data.Profiles));
        foreach (var p in pass.Inputs)
            ctx.PixelShader.SetShaderResource(slot++, Map(p, true));
        if (pass.Table != null)
            ctx.PixelShader.SetShaderResource(slot++, SharedResourceView(pass.Table));
        ctx.PixelShader.SetShaderResource(slot++, SharedResourceView(data.Orb));
        ctx.PixelShader.SetShaderResource(slot, SharedResourceView(data.Normal));
    }

    void PrepareLighting(GpuView view, Scene model, ref Draw draw)
    {
        Paired.Clear();
        WaterSubmitted.Clear();
        Submitted.Clear();
        geometryCamera = null;
        lastInstance = null;
        lastWorld = null;
        MaterialDraws = 0;
        GeometryDraws = 0;
        if (meshes.Count == 0 || !view.Details)
            return;
        if (!lightingReady)
            AllocateLighting();
        ctx.PixelShader.SetShaderResource(16, null);
        for (int i = 9; i <= 13; i++)
            ctx.PixelShader.SetShaderResource(i, null);
        var direction = Vector3.Normalize(new Vector3(MathF.Sin(draw.Angle), .85f, MathF.Cos(draw.Angle)));
        if (draw.WeatherEnabled > 0)
            direction = new Vector3(draw.Sun.X, draw.Sun.Y, draw.Sun.Z) * (draw.Sun.Y < 0 ? -1 : 1);
        // Fit the shadow map to the neighbourhood of a moving eye. Snap in light
        // space, not camera space, so turning the camera cannot rotate the texel grid.
        if (direction.LengthSquared() < 1e-6f)
            direction = Vector3.UnitY;
        direction = Vector3.Normalize(direction);
        var up = Math.Abs(direction.Y) > .98f ? Vector3.UnitZ : Vector3.UnitY;
        var basis = Matrix4x4.CreateLookAt(Vector3.Zero, -direction, up);
        float radius = Math.Max(model.Diameter * .51f, .001f);
        float reach = radius;
        var focus = model.Center;
        if (model.IsTerrain && view.RenderEye is { } eye)
        {
            radius = Math.Min(radius, 72 + view.Altitude);
            reach = Math.Max(radius, Math.Min(220, model.Diameter));
            focus = eye;
        }
        var center = Vector3.Transform(focus, basis);
        float texel = 2 * radius / ShadowSize;
        center.X = MathF.Round(center.X / texel) * texel;
        center.Y = MathF.Round(center.Y / texel) * texel;
        var worldToLight =
            basis
            * Matrix4x4.CreateTranslation(-center)
            * Matrix4x4.CreateScale(1 / radius, 1 / radius, -1 / reach);
        draw.LightMatrix = model.IsTerrain
            ? Matrix4x4.Transpose(draw.Rotation) * worldToLight
            : Matrix4x4.CreateTranslation(-Vector3.Transform(model.Center, draw.Rotation))
                * basis
                * Matrix4x4.CreateScale(1 / radius, 1 / radius, -1 / reach);
        var shadow = draw;
        shadow.Perspective = default;
        shadow.PositionTransform = draw.Rotation * draw.LightMatrix;
        State(true, true, WriteRgb);
        ctx.OutputMerger.SetTargets(shadowDepth, shadowWrite);
        ctx.ClearRenderTargetView(shadowWrite, new(1, 1, 1, 1));
        ctx.ClearDepthStencilView(shadowDepth, DepthStencilClearFlags.Depth, 1, 0);
        ctx.Rasterizer.SetViewport(0, 0, ShadowSize, ShadowSize);
        ctx.PixelShader.Set(depthPs);
        bool Visible(GpuBatch batch, StudioMaterial? s) =>
            batch.Visible(view.SkyState)
            && (view.HiddenMaterial == null || view.HiddenMaterial != s?.Path)
            && s?.SolidPass != false;
        foreach (var (batch, buffer, _) in meshes)
        {
            var s = batch.Surface;
            if (!Visible(batch, s) || s?.CastsShadow == false)
                continue;
            shadow.PositionTransform = batch.World(view.SceneTime) * draw.Rotation * draw.LightMatrix;
            shadow.Wind = view.WorldMotion(s);
            shadow.Textured = s == null ? 0 : 1;
            shadow.Hair = s?.Strands == null ? 0 : 1;
            shadow.Alpha = s?.DepthCutoff ?? .46f;
            ctx.PixelShader.SetShaderResource(0, Map(s?.Strands ?? s?.Color));
            Submit(buffer, batch.Stride, 0, batch.Vertices.Length / batch.Stride, shadow, batch: batch);
        }
        draw.Shadows = 1;
        ctx.Rasterizer.SetViewport(0, 0, width, height);
        // Client G-buffer shaders may expect an earlier alpha test. A transparent
        // leaf must never displace the wall/ground material visible behind it.
        bool coverage = model.IsTerrain;
        if (coverage)
        {
            ctx.OutputMerger.SetTargets(preDepth, Array.Empty<RenderTargetView>());
            ctx.ClearDepthStencilView(preDepth, DepthStencilClearFlags.Depth, 1, 0);
            State(true, true, DepthOnly);
            foreach (var (batch, buffer, _) in meshes)
            {
                var s = batch.Surface;
                if (s?.Native == null || !Visible(batch, s) || GeometryPass(batch) != null)
                    continue;
                var mask = draw;
                mask.PositionTransform = batch.World(view.SceneTime) * draw.PositionTransform;
                mask.Rotation = batch.Facing(view.SceneTime) * draw.Rotation;
                mask.Wind = view.WorldMotion(s);
                mask.Textured = 1;
                mask.Alpha = s.DepthCutoff;
                mask.Hair = s.Strands == null ? 0 : 1;
                ctx.PixelShader.SetShaderResource(0, Map(s.Strands ?? s.Color));
                Submit(buffer, batch.Stride, 0, batch.Vertices.Length / batch.Stride, mask);
            }
        }
        bool crystalVisible = meshes.Any(item =>
            item.Batch.Surface?.Native?.Kind == StudioMaterial.MaterialPass.CrystalKind
        );
        if (crystalVisible && crystalWrite == null)
        {
            var description = color.Description;
            description.Format = Format.R16G16B16A16_Float;
            var auxiliary = Own(targets, new Texture2D(device, description));
            crystalWrite = Own(targets, new RenderTargetView(device, auxiliary));
            crystalRead = Own(targets, new ShaderResourceView(device, auxiliary));
        }
        if (crystalVisible)
            ctx.ClearRenderTargetView(crystalWrite, new(0, 0, 0, 0));
        State(true, !coverage, WriteRgba, coverage);
        ctx.OutputMerger.SetTargets(
            preDepth,
            crystalVisible
                ? new RenderTargetView[] { normalWrite, propertiesWrite, surfaceWrite, null!, crystalWrite! }
                : new RenderTargetView[] { normalWrite, propertiesWrite, surfaceWrite }
        );
        if (!coverage)
            ctx.ClearDepthStencilView(preDepth, DepthStencilClearFlags.Depth, 1, 0);
        ctx.ClearRenderTargetView(normalWrite, new(.5f, .5f, .5f, 0));
        ctx.ClearRenderTargetView(surfaceWrite, new(0, 0, 0, 0));
        ctx.ClearRenderTargetView(propertiesWrite, new(0, 0, 0, 0));
        ctx.VertexShader.Set(materialVs);
        for (int i = 0; i < 5; i++)
            ctx.PixelShader.SetConstantBuffer(i, inputs[i]);
        for (int i = 0; i < 16; i++)
            ctx.PixelShader.SetSampler(i, wrap);
        foreach (var (batch, buffer, _) in meshes)
        {
            var s = batch.Surface;
            if (
                s?.Native is not { } pass
                || !Visible(batch, s)
                || (pass.RequiresClientVertex && GeometryPass(batch) == null)
                || Program(pass) is not { } shader
            )
                continue;
            var item = draw;
            item.PositionTransform = batch.World(view.SceneTime) * draw.PositionTransform;
            item.Rotation = batch.Facing(view.SceneTime) * draw.Rotation;
            item.Wind = view.WorldMotion(s);
            item.Native = pass.Kind;
            item.Gain = new(s.HairGain, 1);
            var second = s.Terrain?.Scale ?? Vector2.One;
            item.UvScale = new(s.PrimaryScale, second.X, second.Y);
            Array.Clear(materialData);
            System.Buffer.BlockCopy(pass.Constants, 0, materialData, 0, pass.Constants.Length);
            ctx.UpdateSubresource(materialData, inputs[0]);
            Array.Clear(custom);
            if (pass.Kind == 11)
            {
                (pass.Tint * pass.Tint).CopyTo(custom, 0);
                custom[3] = 1;
                (pass.Accent * pass.Accent).CopyTo(custom, 4);
                custom[11] = 1;
                ctx.PixelShader.SetConstantBuffer(pass.HasWrinkleMaps ? 6 : 5, Upload("skin", custom));
                Array.Clear(custom);
            }
            else if (pass.Kind == 1)
            {
                var a = pass.Tint * pass.Tint;
                var b = pass.Accent * pass.Accent;
                a.CopyTo(custom, 8);
                b.CopyTo(custom, 12);
            }
            else if (pass.Kind is 7 or 8)
            {
                Vector3.One.CopyTo(custom, 0);
                pass.Tint.CopyTo(custom, 16);
                pass.Accent.CopyTo(custom, 20);
                Vector3.One.CopyTo(custom, 24);
                custom[43] = 1; // Neutral pupil exponent on newer clients.
            }
            ctx.UpdateSubresource(custom, inputs[4]);
            if (pass.Character != null)
                BindCharacter(pass);
            else
                for (int i = 0; i < pass.Inputs.Length; i++)
                {
                    bool srgb = pass.Kind == 2 && i == 0;
                    ctx.PixelShader.SetShaderResource(i, Map(pass.Inputs[i], true, srgb));
                }
            if (pass.EnvironmentLayers is { } environment)
                ctx.PixelShader.SetShaderResource(
                    3,
                    SharedResourceView(
                        environment,
                        pass.ReflectionMap == Dx11ShaderPack.CrystalReflection.Cube
                    )
                );
            if (pass.BackgroundDetail is { } layers)
            {
                ctx.PixelShader.SetShaderResource(pass.Inputs.Length, SharedResourceView(layers.Normal));
                ctx.PixelShader.SetShaderResource(pass.Inputs.Length + 1, SharedResourceView(layers.Color));
            }
            ctx.PixelShader.Set(shader);
            int cameraSlot = pass.UsesNoiseTable ? 3 : 2;
            if (pass.UsesNoiseTable)
                ctx.PixelShader.SetConstantBuffer(
                    2,
                    noiseTable ??= Upload("backgroundNoise", PreviewNoise())
                );
            ctx.PixelShader.SetConstantBuffer(
                cameraSlot,
                geometryCamera ??= Upload("camera", Camera(draw, view.RenderEye ?? Vector3.Zero))
            );
            ctx.PixelShader.SetConstantBuffer(cameraSlot + 1, inputs[3]);
            ctx.PixelShader.SetConstantBuffer(cameraSlot + 2, inputs[4]);
            if (pass.HasHairDecal)
            {
                ctx.PixelShader.SetConstantBuffer(4, Upload("neutralDecal", [1, 1, 1, 1]));
                ctx.PixelShader.SetConstantBuffer(5, inputs[4]);
            }
            if (pass.HasWrinkleMaps)
            {
                // No expression track supplies wrinkle weights in the static preview.
                ctx.PixelShader.SetConstantBuffer(4, Upload("restWrinkles", new float[12]));
                ctx.PixelShader.SetConstantBuffer(5, Upload("neutralDecal", [1, 1, 1, 1]));
            }
            if (GeometryPass(batch) is { } geometry)
            {
                if (coverage)
                    State(true, true, WriteRgba);
                ClientGeometry(view, draw, batch, buffer, geometry);
                Paired.Add(s);
                if (coverage)
                    State(true, false, WriteRgba, true);
                ctx.VertexShader.Set(materialVs);
                ctx.VertexShader.SetConstantBuffer(0, constants);
            }
            else
                Submit(buffer, batch.Stride, 0, batch.Vertices.Length / batch.Stride, item);
            Submitted.Add(s);
            MaterialDraws++;
        }
        ctx.OutputMerger.SetTargets(depth, target);
        Restore();
        ctx.PixelShader.SetSampler(1, clamp);
        ctx.PixelShader.SetShaderResource(9, normalRead);
        ctx.PixelShader.SetShaderResource(10, propertiesRead);
        ctx.PixelShader.SetShaderResource(11, surfaceRead);
        ctx.PixelShader.SetShaderResource(12, shadowRead);
        ctx.PixelShader.SetShaderResource(13, zRead);
        ctx.PixelShader.SetShaderResource(16, crystalVisible ? crystalRead : null);
        draw.Reflection =
            view.RenderEye != null || Submitted.Count == 0
                ? 0
                : radius
                    * (view.Fx == null ? 1.9f : .24f)
                    / (model.Diameter + 2 * Vector3.Distance(model.Focus, model.Center));
        draw.Gain.W = radius * 2;
    }
}
