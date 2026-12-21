using System.Numerics;
using SharpDX.D3DCompiler;
using SharpDX.Direct3D;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using Buffer = SharpDX.Direct3D11.Buffer;
using Device = SharpDX.Direct3D11.Device;
using MapFlags = SharpDX.Direct3D11.MapFlags;

namespace Godbert.Studio.Rendering;

sealed partial class DirectRenderer : IDisposable
{
    // Negative blend modes disable blending and select the render-target write mask.
    const int WriteRgba = -3;
    const int DepthOnly = -2;
    const int WriteRgb = -1;
    const int NativeMultiply = 13;
    const int ReverseColor = 14;

    readonly List<IDisposable> shared = [],
        targets = [],
        assets = [];

    static T Own<T>(List<IDisposable> group, T item)
        where T : IDisposable
    {
        group.Add(item);
        return item;
    }

    static void Clear(List<IDisposable> group)
    {
        for (int i = group.Count - 1; i >= 0; i--)
            group[i].Dispose();
        group.Clear();
    }

    public void Dispose()
    {
        stream?.Dispose();
        particleAttributes?.Dispose();
        transparentIndices?.Dispose();
        Clear(assets);
        Clear(targets);
        Clear(shared);
    }

    Device device = null!;
    DeviceContext ctx = null!;
    Buffer constants = null!,
        fullscreen = null!,
        guide = null!;
    readonly Dictionary<int, InputLayout> meshLayouts = [];
    readonly Dictionary<(bool Test, bool Write, bool Equal), DepthStencilState> depths = [];
    readonly Dictionary<int, BlendState> blends = [];
    readonly Dictionary<(Pixels, bool, bool), ShaderResourceView> maps = [];
    readonly List<(GpuBatch Batch, Buffer Buffer, TransparentRange[] Ranges)> meshes = [];
    readonly HashSet<(Pixels, bool, bool)> touched = [];
    bool tracking;
    GpuBatch[]? source;
    Effect? effect;
    Buffer? stream;
    readonly TransparentOrder transparency = new();
    Buffer? transparentIndices;
    int capacity;
    int width,
        height;
    Texture2D waterDepth = null!,
        opaqueDepth = null!;
    ShaderResourceView waterDepthView = null!;
    Texture2D color = null!,
        readback = null!,
        copy = null!;
    RenderTargetView target = null!;
    DepthStencilView depth = null!;
    ShaderResourceView screen = null!,
        sceneView = null!;
    RenderTargetView screenTarget = null!;
    VertexShader mainVs = null!;
    PixelShader mainPs = null!;
    static readonly Lazy<(byte[] Vs, byte[] Ps)> Code = new(() =>
    {
        using var vs = ShaderBytecode.Compile(ShaderSource, "VS", "vs_5_0", ShaderFlags.OptimizationLevel3);
        using var ps = ShaderBytecode.Compile(ShaderSource, "PS", "ps_5_0", ShaderFlags.OptimizationLevel3);
        return (vs.Bytecode.Data, ps.Bytecode.Data);
    });

    public void Init()
    {
        device = Own(
            shared,
            new Device(DriverType.Hardware, DeviceCreationFlags.BgraSupport, FeatureLevel.Level_11_0)
        );
        ctx = Own(shared, device.ImmediateContext);
        var (vs, ps) = Code.Value;
        ctx.VertexShader.Set(mainVs = Own(shared, new VertexShader(device, vs)));
        ctx.PixelShader.Set(mainPs = Own(shared, new PixelShader(device, ps)));
        InputLayout Layout(bool extra, bool occlusion, int windOffset) =>
            Own(
                shared,
                new InputLayout(
                    device,
                    vs,
                    [
                        new("POSITION", 0, Format.R32G32B32_Float, 0, 0),
                        new("NORMAL", 0, Format.R32G32B32_Float, 12, 0),
                        new("TEXCOORD", 0, Format.R32G32_Float, 24, 0),
                        new("TEXCOORD", 1, occlusion ? Format.R32G32B32_Float : Format.R32G32_Float, 32, 0),
                        new(
                            "TEXCOORD",
                            2,
                            Format.R32G32_Float,
                            extra
                                ? occlusion
                                    ? 44
                                    : 40
                                : 0,
                            0
                        ),
                        new(
                            "COLOR",
                            0,
                            Format.R32G32B32A32_Float,
                            extra
                                ? occlusion
                                    ? 52
                                    : 48
                                : 0,
                            0
                        ),
                        new("COLOR", 1, Format.R32G32B32_Float, windOffset, 0),
                    ]
                )
            );
        foreach (bool extra in new[] { false, true })
        foreach (bool occlusion in new[] { false, true })
        {
            int stride = (extra ? 16 : 10) + (occlusion ? 1 : 0);
            meshLayouts[stride] = Layout(extra, occlusion, 0);
            meshLayouts[stride + 3] = Layout(extra, occlusion, stride * sizeof(float));
        }
        ctx.InputAssembler.PrimitiveTopology = PrimitiveTopology.TriangleList;
        constants = Own(
            shared,
            new Buffer(
                device,
                System.Runtime.CompilerServices.Unsafe.SizeOf<Draw>(),
                ResourceUsage.Default,
                BindFlags.ConstantBuffer,
                CpuAccessFlags.None,
                ResourceOptionFlags.None,
                0
            )
        );
        guide = Own(shared, Buffer.Create(device, BindFlags.VertexBuffer, GpuView.Guide));
        fullscreen = Own(shared, Buffer.Create(device, BindFlags.VertexBuffer, GpuView.Fullscreen));
        ctx.VertexShader.SetConstantBuffer(0, constants);
        ctx.PixelShader.SetConstantBuffer(0, constants);
        var raster = RasterizerStateDescription.Default();
        raster.CullMode = CullMode.None;
        ctx.Rasterizer.State = Own(shared, new RasterizerState(device, raster));
        var sampler = SamplerStateDescription.Default();
        sampler.Filter = Filter.Anisotropic;
        sampler.MaximumAnisotropy = 4;
        sampler.AddressU = sampler.AddressV = TextureAddressMode.Wrap;
        wrap = Own(shared, new SamplerState(device, sampler));
        ctx.PixelShader.SetSampler(0, wrap);
        sampler.AddressU = sampler.AddressV = TextureAddressMode.Clamp;
        clamp = Own(shared, new SamplerState(device, sampler));
        ctx.PixelShader.SetSampler(1, clamp);
    }

    void Resize(int w, int h, bool enablePost)
    {
        if (w == width && h == height && enablePost == postEnabled)
            return;
        Clear(targets);
        postEnabled = enablePost;
        width = w;
        height = h;
        var d = new Texture2DDescription
        {
            Width = w,
            Height = h,
            Format = enablePost ? Format.R16G16B16A16_Float : Format.B8G8R8A8_UNorm,
            ArraySize = 1,
            MipLevels = 1,
            SampleDescription = new SampleDescription(1, 0),
            BindFlags = BindFlags.RenderTarget | BindFlags.ShaderResource,
        };
        color = Own(targets, new Texture2D(device, d));
        target = Own(targets, new RenderTargetView(device, color));
        sceneView = Own(targets, new ShaderResourceView(device, color));
        copy = Own(targets, new Texture2D(device, d));
        screenTarget = Own(targets, new RenderTargetView(device, copy));
        screen = Own(targets, new ShaderResourceView(device, copy));
        d.Format = Format.B8G8R8A8_UNorm;
        if (enablePost)
            CreatePostTargets(d);
        d.BindFlags = BindFlags.None;
        d.Usage = ResourceUsage.Staging;
        d.CpuAccessFlags = CpuAccessFlags.Read;
        readback = Own(targets, new Texture2D(device, d));
        d.Format = Format.D32_Float;
        d.Usage = ResourceUsage.Default;
        d.CpuAccessFlags = CpuAccessFlags.None;
        d.BindFlags = BindFlags.DepthStencil;
        d.Format = Format.R32_Typeless;
        opaqueDepth = Own(targets, new Texture2D(device, d));
        depth = Own(
            targets,
            new DepthStencilView(
                device,
                opaqueDepth,
                new DepthStencilViewDescription
                {
                    Format = Format.D32_Float,
                    Dimension = DepthStencilViewDimension.Texture2D,
                }
            )
        );
        d.BindFlags = BindFlags.ShaderResource;
        waterDepth = Own(targets, new Texture2D(device, d));
        waterDepthView = Own(
            targets,
            new ShaderResourceView(
                device,
                waterDepth,
                new ShaderResourceViewDescription
                {
                    Format = Format.R32_Float,
                    Dimension = ShaderResourceViewDimension.Texture2D,
                    Texture2D = new ShaderResourceViewDescription.Texture2DResource { MipLevels = 1 },
                }
            )
        );
        lightingReady = false;
        crystalRead = null;
        crystalWrite = null;
        fogSky = null;
        fogSkyView = null;
        ctx.OutputMerger.SetTargets(depth, target);
        ctx.Rasterizer.SetViewport(0, 0, w, h);
    }

    unsafe ShaderResourceView? Map(Pixels? p, bool native = false, bool srgb = false)
    {
        if (p == null)
            return null;
        if (tracking)
            touched.Add((p, native, srgb));
        if (maps.TryGetValue((p, native, srgb), out var srv))
            return srv;
        var d = new Texture2DDescription
        {
            Width = p.Width,
            Height = p.Height,
            Format =
                srgb ? Format.B8G8R8A8_UNorm_SRgb
                : native ? Format.B8G8R8A8_UNorm
                : Format.R8G8B8A8_UNorm,
            ArraySize = 1,
            MipLevels = 0,
            SampleDescription = new SampleDescription(1, 0),
            BindFlags = BindFlags.ShaderResource | BindFlags.RenderTarget,
            OptionFlags = ResourceOptionFlags.GenerateMipMaps,
        };
        using var tex = new Texture2D(device, d);
        fixed (byte* b = p.Bgra)
            ctx.UpdateSubresource(new SharpDX.DataBox((nint)b, p.Width * 4, 0), tex);
        srv = Own(assets, new ShaderResourceView(device, tex));
        ctx.GenerateMips(srv);
        return maps[(p, native, srgb)] = srv;
    }

    void State(bool test, bool write, int blend, bool equal = false)
    {
        if (!depths.TryGetValue((test, write, equal), out var z))
        {
            var d = DepthStencilStateDescription.Default();
            d.IsDepthEnabled = test;
            d.DepthWriteMask = write ? DepthWriteMask.All : DepthWriteMask.Zero;
            d.DepthComparison = equal ? Comparison.Equal : Comparison.Less;
            z = depths[(test, write, equal)] = Own(shared, new DepthStencilState(device, d));
        }
        ctx.OutputMerger.SetDepthStencilState(z);
        if (!blends.TryGetValue(blend, out var b))
        {
            var d = BlendStateDescription.Default();
            ref var rt = ref d.RenderTarget[0];
            rt.IsBlendEnabled = blend >= 0;
            rt.SourceBlend = blend switch
            {
                1 or NativeMultiply => BlendOption.DestinationColor,
                ReverseColor => BlendOption.InverseDestinationColor,
                6 or 7 => BlendOption.One,
                4 or 5 => BlendOption.One,
                _ => BlendOption.SourceAlpha,
            };
            rt.DestinationBlend = blend switch
            {
                2 or 3 or 6 or 7 => BlendOption.One,
                NativeMultiply => BlendOption.Zero,
                4 => BlendOption.InverseSourceColor,
                _ => BlendOption.InverseSourceAlpha,
            };
            rt.BlendOperation = blend switch
            {
                3 => BlendOperation.ReverseSubtract,
                6 => BlendOperation.Minimum,
                7 => BlendOperation.Maximum,
                _ => BlendOperation.Add,
            };
            rt.RenderTargetWriteMask =
                blend == DepthOnly ? 0
                : blend == WriteRgba ? ColorWriteMaskFlags.All
                : ColorWriteMaskFlags.Red | ColorWriteMaskFlags.Green | ColorWriteMaskFlags.Blue;
            b = blends[blend] = Own(shared, new BlendState(device, d));
        }
        ctx.OutputMerger.SetBlendState(b);
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    struct Draw
    {
        public Matrix4x4 PositionTransform,
            Perspective,
            Rotation;
        public float Hair,
            Terrain,
            Unlit,
            Alpha,
            Tiles;
        public Vector2 Scale0,
            Scale1,
            Scale2;
        public float Textured,
            Wire,
            Exposure,
            Angle,
            Cut,
            Transparent,
            Details,
            Particles,
            Premultiply,
            InvWidth,
            InvHeight,
            Warp,
            Blur,
            Split,
            Native,
            Shadows,
            Reflection;
        public Matrix4x4 LightMatrix;
        public Vector4 UvScale,
            Gain;
        public float ActorVisibility,
            HasSpec,
            Landscape,
            WeatherEnabled;
        public Vector4 WeatherLight,
            Sun,
            SkyView,
            Fog,
            Air,
            Wind;
        public Matrix4x4 Lamps,
            LampColors,
            Harmonics;
        public Vector4 Haze,
            Upper,
            CloudDiffuse,
            CloudAmbient,
            WorldParams;
        public Matrix4x4 WaterData;
        public Vector4 ActorTint;
        public Matrix4x4 LampMin,
            LampMax,
            QuadraticHarmonics;
        public Vector4 ZonalHarmonics;
        public Matrix4x4 Underwater;
        public Vector4 InstanceOptions;
        public Vector4 DistortionOptions;
        public Matrix4x4 ThirdLayer,
            FourthLayer;
        public Vector4 Palette;
        public readonly Matrix4x4 ClipTransform =>
            Perspective.M11 > 0 ? PositionTransform * Perspective : PositionTransform;
    }

    readonly float[] transforms = new float[GpuBatch.InstanceLimit * 16];
    public int InstancedDraws { get; private set; }

    void Submit(
        Buffer vertices,
        int stride,
        int first,
        int count,
        Draw draw,
        bool indexed = false,
        GpuBatch? batch = null
    )
    {
        if (batch?.Instances is { } instances)
        {
            for (int i = 0; i < instances.Length; i++)
            {
                var transform = instances[i];
                transform.M14 = 1 - batch.InstanceMeshes![i].SkyVisibility;
                MatrixRows(transforms, i * 4, Matrix4x4.Transpose(transform));
            }
            draw.InstanceOptions.X = 1;
            ctx.VertexShader.SetConstantBuffer(11, Upload("placements", transforms));
        }
        ctx.UpdateSubresource(ref draw, constants);
        ctx.InputAssembler.InputLayout = meshLayouts[stride];
        ctx.InputAssembler.SetVertexBuffers(0, new VertexBufferBinding(vertices, stride * 4, 0));
        if (batch?.Instances != null)
        {
            ctx.DrawInstanced(count, batch.Copies, first, 0);
            InstancedDraws++;
        }
        else if (indexed)
            ctx.DrawIndexed(count, first, 0);
        else
            ctx.Draw(count, first);
    }

    void Snapshot(Effect fx)
    {
        ctx.PixelShader.SetShaderResource(4, null);
        ctx.PixelShader.SetShaderResource(0, null);
        if (!NativeCopy(fx.CopyShader))
            ctx.CopyResource(color, copy);
    }

    public unsafe void Render(GpuView v, Avalonia.Platform.ILockedFramebuffer frame, bool dirty)
    {
        int w = frame.Size.Width,
            h = frame.Size.Height;
        Resize(w, h, v.Model?.IsTerrain == true && v.SkyState != null);
        var bg = v.ClearRgb;
        ctx.ClearRenderTargetView(target, new(bg.X, bg.Y, bg.Z, 1));
        ctx.ClearDepthStencilView(depth, DepthStencilClearFlags.Depth, 1, 0);
        if (source != v.Batches || effect != v.Fx)
        {
            // Flight swaps a subset of batches. Keep distant geometry and texture uploads.
            var reuse = new Dictionary<GpuBatch, Buffer>(ReferenceEqualityComparer.Instance);
            if (v.Model?.IsTerrain == true && source != null && effect == v.Fx)
            {
                tracking = true;
                touched.Clear();
                foreach (var old in meshes)
                    reuse[old.Batch] = old.Buffer;
            }
            else
            {
                Clear(assets);
                maps.Clear();
                sharedResourceViews.Clear();
                waveMeshes.Clear();
                attributeBuffers.Clear();
            }
            meshes.Clear();
            source = v.Batches;
            effect = v.Fx;
            foreach (
                var batch in source.SelectMany(entry =>
                    entry.Instances != null && GeometryPass(entry) == null ? entry.Expand() : new[] { entry }
                )
            )
            {
                var a = batch.Vertices;
                if (a.Length == 0)
                    continue;
                var ranges = batch.BlendRanges();
                if (!reuse.Remove(batch, out var buffer))
                    buffer = Own(assets, Buffer.Create(device, BindFlags.VertexBuffer, a));
                meshes.Add((batch, buffer, ranges));
            }
            if (reuse.Count > 0)
            {
                var retired = reuse.Values.ToHashSet();
                foreach (var batch in reuse.Keys)
                {
                    if (batch.ShaderAttributes is { } a && attributeBuffers.Remove(a, out var extra))
                        retired.Add(extra);
                    if (batch.WaterVertices is { } wv && waveMeshes.Remove(wv, out var water))
                        retired.Add(water);
                }
                assets.RemoveAll(x => x is Buffer b && retired.Contains(b));
                foreach (var buffer in retired)
                    buffer.Dispose();
            }
        }
        if (dirty)
        {
            for (int i = 0; i < meshes.Count; i++)
            {
                var mesh = meshes[i];
                if (
                    (v.Lens != null || v.HasResidents)
                    && mesh.Batch.Cast?.Animation == null
                    && mesh.Batch.Resident == null
                )
                    continue;
                ctx.UpdateSubresource(mesh.Batch.Vertices, mesh.Buffer);
                if (
                    mesh.Batch.ShaderAttributes is { } attributes
                    && attributeBuffers.TryGetValue(attributes, out var buffer)
                )
                    ctx.UpdateSubresource(attributes, buffer);
                if (mesh.Batch.Surface?.Blend == true)
                    meshes[i] = mesh with { Ranges = mesh.Batch.BlendRanges() };
            }
        }
        InstancedDraws = 0;
        v.BeginParticleFrame();
        v.ParticleVertices = 0;
        ApricotDraws = 0;
        if (v.Model is { } model)
        {
            var pose = v.Pose;
            var rotation = v.ViewRotation;
            // Keep world-to-view and perspective separate. Both native and
            // preview shaders must round position in the same coordinate space.
            Matrix4x4 positionTransform,
                perspective = default;
            if (v.RenderEye is { } eye)
            {
                perspective = v.Perspective(model, w, h, eye);
                positionTransform = Matrix4x4.CreateTranslation(-eye) * rotation;
            }
            else
                positionTransform = v.Projection(model, w, h, rotation);
            var draw = new Draw
            {
                WeatherEnabled = v.WeatherLight.HasValue ? 1 : 0,
                WeatherLight = v.WeatherLight ?? default,
                Landscape = model.IsTerrain ? 1 : 0,
                ActorVisibility = v.ActorVisibility,
                PositionTransform = positionTransform,
                Perspective = perspective,
                Rotation = rotation,
                Wire = pose.Wire ? 1 : 0,
                // Meter the scene before applying the user's exposure compensation.
                Exposure = postEnabled ? 1 : v.Exposure,
                Angle = v.LightAngle,
                Cut = v.Cut,
                InvWidth = 1f / w,
                InvHeight = 1f / h,
            };
            draw.SkyView = v.SkyProjection(w, h);
            draw.Underwater = postWater = v.Underwater();
            (draw.Lamps, draw.LampColors, draw.LampMin, draw.LampMax) = v.Lights(rotation);
            if (v.SkyState is { } state)
            {
                draw.Haze = state.Haze;
                draw.Upper = state.Upper;
                draw.Upper.W = v.RenderEye?.Y ?? 0;
                draw.Harmonics = state.Harmonics;
                draw.QuadraticHarmonics = state.QuadraticHarmonics;
                draw.ZonalHarmonics = state.ZonalHarmonics;
                draw.Sun = state.Sun;
                draw.Fog = state.Fog;
                draw.Fog.W *= v.FogScale;
                draw.Air = state.Air;
                draw.CloudDiffuse = state.CloudDiffuse;
                draw.CloudAmbient = state.CloudAmbient;
                draw.WorldParams.X = state.Air.Z;
                draw.WorldParams.W = v.NearPlane;
                draw.Air.Z = state.Depth;
            }
            PrepareLighting(v, model, ref draw);
            CloudDraws = 0;
            WaterDraws = 0;
            FogDraws = 0;
            verticalFogConstants = null;
            StarDraws = 0;
            var fogPass =
                draw.SkyView.X > 0 && v.SkyState is { Sky: not null, FogProgram: { } codeFog }
                    ? SkyProgram(codeFog)
                    : null;
            if (v.SkyState?.Sky != null && draw.SkyView.X > 0)
            {
                var sky = v.SkyState;
                var sheet = sky.CloudDiffuse.W > 0 ? CloudPass(sky.SheetProgram) : null;
                var band = sky.CloudAmbient.W > 0 ? CloudPass(sky.BandProgram) : null;
                if (sheet != null)
                    draw.CloudDiffuse.W = 0;
                if (band != null)
                    draw.CloudAmbient.W = 0;
                Screen(5);
                DrawStars(v, draw);
                if (band != null)
                    DrawCloud(v, draw, band, true);
                if (sheet != null)
                    DrawCloud(v, draw, sheet, false);
                if (CloudDraws > 0)
                    Restore();
                if (fogPass != null)
                {
                    CopySky();
                    draw.Fog.W = 0;
                }
            }
            if (v.GridPlane != 0)
            {
                State(false, false, 0);
                var pass = draw;
                pass.Particles = -1;
                pass.PositionTransform = v.GridMatrix(model, draw.ClipTransform);
                pass.Perspective = default;
                Submit(guide, 10, 0, 6, pass);
            }
            foreach (bool blend in new[] { false, true })
            {
                if (blend && fogPass != null)
                {
                    DrawFog(
                        v,
                        draw with
                        {
                            PositionTransform = positionTransform,
                            Rotation = rotation,
                        },
                        fogPass
                    );
                    draw.Fog = v.SkyState!.Fog;
                    draw.Fog.W *= v.FogScale;
                }
                if (blend && draw.SkyView.X > 0 && meshes.Any(m => m.Batch.Surface?.Flowing == true))
                {
                    ctx.PixelShader.SetShaderResource(0, null);
                    ctx.PixelShader.SetShaderResource(4, null);
                    ctx.PixelShader.SetShaderResource(14, null);
                    ctx.CopyResource(color, copy);
                    ctx.CopyResource(opaqueDepth, waterDepth);
                    if (v.Details && v.ClientWater)
                        DrawWaterNormals(
                            v,
                            draw with
                            {
                                PositionTransform = positionTransform,
                                Rotation = rotation,
                            }
                        );
                    ctx.PixelShader.SetShaderResource(14, waterDepthView);
                }
                State(true, !blend, blend ? 0 : WriteRgb);
                if (blend)
                {
                    if (
                        transparency.Update(
                            meshes
                                .Index()
                                .Where(entry => entry.Item.Ranges.Length != 0)
                                .Select(entry =>
                                    (
                                        entry.Index,
                                        entry.Item.Ranges,
                                        entry.Item.Batch.World(v.SceneTime) * rotation
                                    )
                                )
                        )
                    )
                    {
                        transparentIndices?.Dispose();
                        transparentIndices =
                            transparency.Indices.Length == 0
                                ? null
                                : Buffer.Create(device, BindFlags.IndexBuffer, transparency.Indices);
                    }
                    ctx.InputAssembler.SetIndexBuffer(transparentIndices, Format.R32_UInt, 0);
                }
                var ordered = blend
                    ? transparency.Draws.AsEnumerable()
                    : meshes
                        .Index()
                        .Where(entry => entry.Item.Batch.Surface?.SolidPass != false)
                        .Select(entry => (entry.Index, 0, entry.Item.Batch.VertexCount));
                foreach (var (batchIndex, firstVertex, vertexCount) in ordered)
                {
                    var (batch, buffer, _) = meshes[batchIndex];
                    var s = batch.Surface;
                    if (v.HiddenMaterial != null && s?.Path == v.HiddenMaterial)
                        continue;
                    if (!batch.Visible(v.SkyState))
                        continue;
                    if (v.Lens != null || model.MovingInstances > 0)
                    {
                        draw.PositionTransform = batch.World(v.SceneTime) * positionTransform;
                        draw.Rotation = batch.Facing(v.SceneTime) * rotation;
                        draw.Landscape = batch.Cast == null && model.IsTerrain ? 1 : 0;
                    }

                    if (
                        blend
                        && s?.VerticalFog != null
                        && DrawVerticalFog(
                            v,
                            draw with
                            {
                                PositionTransform = positionTransform,
                                Rotation = rotation,
                            },
                            batch,
                            buffer,
                            firstVertex,
                            vertexCount
                        )
                    )
                        continue;
                    draw.ActorTint = batch.Cast?.Tint ?? Vector4.One;
                    draw.ActorVisibility = batch.Cast?.Opacity ?? (batch.IsTarget ? 1 : v.ActorVisibility);
                    draw.Native = !blend && s?.Native is { } pass && Submitted.Contains(s) ? pass.Kind : 0;
                    draw.Hair = s?.Strands == null ? 0 : Math.Max(.01f, s.Cutoff);
                    draw.Wind = v.WorldMotion(s);
                    if (s?.Flowing == true)
                    {
                        draw.WaterData = GpuView.WaterData(s.Water!);
                        if (WaterSubmitted.Contains(s))
                            draw.Native = -1;
                        draw.WorldParams.Y = s.Waves == null ? 0 : 1;
                        draw.WorldParams.Z = s.Whitecaps == null ? 0 : 1;
                        ctx.PixelShader.SetShaderResource(2, Map(s.Waves));
                        ctx.PixelShader.SetShaderResource(3, Map(s.Whitecaps));
                        ctx.PixelShader.SetShaderResource(4, screen);
                    }
                    draw.Terrain = s?.Terrain == null ? 0 : 1;
                    draw.Unlit = s?.Unlit == true ? 1 : 0;
                    draw.Alpha = s?.DepthCutoff ?? .46f;
                    draw.Tiles = s?.Tiles.Length ?? 0;
                    draw.Textured = s == null ? 0 : 1;
                    draw.Transparent = blend ? 1 : 0;
                    draw.HasSpec =
                        s?.Reflectance == null ? 0
                        : s.AmbientOcclusion == null ? 1
                        : 2;
                    ctx.PixelShader.SetShaderResource(6, Map(s?.Reflectance));
                    ctx.PixelShader.SetShaderResource(
                        7,
                        Map(
                            s?.Flowing == true ? v.SkyState?.Sky : s?.SecondReflectance ?? s?.AmbientOcclusion
                        )
                    );
                    draw.Details = v.Details && s?.Detail != null ? 1 : 0;
                    ctx.PixelShader.SetShaderResource(0, Map(s?.Strands ?? s?.Color));
                    ctx.PixelShader.SetShaderResource(1, Map(s?.Detail));
                    if (s?.Terrain is { } terrain)
                    {
                        ctx.PixelShader.SetShaderResource(2, Map(terrain.Color));
                        ctx.PixelShader.SetShaderResource(3, Map(terrain.Detail));
                    }
                    if (s?.Tiles.Length > 0)
                    {
                        ctx.PixelShader.SetShaderResource(2, Map(s.TileWeights));
                        for (int i = 0; i < s.Tiles.Length; i++)
                            ctx.PixelShader.SetShaderResource(3 + i, Map(s.Tiles[i].Detail));
                        draw.Scale0 = s.Tiles[0].Scale;
                        draw.Scale1 = s.Tiles.ElementAtOrDefault(1)?.Scale ?? Vector2.One;
                        draw.Scale2 = s.Tiles.ElementAtOrDefault(2)?.Scale ?? Vector2.One;
                    }
                    bool native =
                        !blend
                        && v.Cut == 0
                        && s?.NativeHairDepth is { } code
                        && HairDepth(code, buffer, batch.Vertices.Length / batch.Stride, draw);
                    Submit(buffer, batch.Stride, firstVertex, vertexCount, draw, blend, batch);
                    if (native)
                        State(true, true, WriteRgb);
                }
            }
            void Screen(int mode)
            {
                State(false, false, WriteRgb);
                var pass = draw;
                pass.PositionTransform = Matrix4x4.Identity;
                pass.Perspective = default;
                pass.Particles = mode;
                if (mode == 5)
                {
                    pass.Wind = v.WorldMotion(null);
                    ctx.PixelShader.SetShaderResource(2, Map(v.SkyState?.CloudSheet));
                    ctx.PixelShader.SetShaderResource(3, Map(v.SkyState?.CloudBand));
                }
                ctx.PixelShader.SetShaderResource(0, mode == 5 ? Map(v.SkyState?.Sky) : screen);
                Submit(fullscreen, 10, 0, 3, pass);
            }
            if (v.Lens != null || model.MovingInstances > 0)
            {
                draw.PositionTransform = positionTransform;
                draw.Rotation = rotation;
                draw.ActorVisibility = 1;
            }
            foreach (var (fx, time, placement, actor, layerIndex) in v.ActiveEffects(effect))
            {
                v.BuildParticles(fx, time, rotation, placement, actor, layerIndex);
                v.ParticleVertices += fx.Used / 10;
                if (fx.ReferenceGrid && model == fx.Stage)
                    Screen(4);
                if (fx.Draws.Any(d => d.Screen))
                    Snapshot(fx);
                if (fx.Used > 0)
                {
                    if (stream == null || capacity < fx.Used)
                    {
                        stream?.Dispose();
                        capacity = checked((int)BitOperations.RoundUpToPowerOf2((uint)fx.Used));
                        stream = new Buffer(
                            device,
                            capacity * 4,
                            ResourceUsage.Dynamic,
                            BindFlags.VertexBuffer,
                            CpuAccessFlags.Write,
                            ResourceOptionFlags.None,
                            0
                        );
                    }
                    var mappedFx = ctx.MapSubresource(stream, 0, MapMode.WriteDiscard, MapFlags.None);
                    try
                    {
                        fx.Stream[..fx.Used].CopyTo(new Span<float>((void*)mappedFx.DataPointer, fx.Used));
                    }
                    finally
                    {
                        ctx.UnmapSubresource(stream, 0);
                    }
                    UploadParticleAttributes(fx);
                    foreach (var d in fx.Draws)
                    {
                        int blend = d.Blend switch
                        {
                            AvfxBlendMode.Opaque => -1,
                            AvfxBlendMode.Reverse => ReverseColor,
                            _ => (int)d.Blend,
                        };
                        State(d.Depth, d.Write, blend);
                        if (Particle(stream, d, draw, v.RenderEye))
                            continue;
                        draw.DistortionOptions = new(
                            d.DistortPrimary ? 1 : 0,
                            d.DistortSecondary ? 1 : 0,
                            d.DistortionAddress,
                            0
                        );
                        draw.Blur = d.IgnoreRgb ? 1 : 0;
                        draw.Split = d.IgnoreAlpha ? 1 : 0;
                        draw.Particles = d.Screen ? 2 : 1;
                        draw.Premultiply = d.Premultiply ? 1 : 0;
                        draw.Scale0 = new(d.WrapU + 4 * d.WrapV, d.SecondU + 4 * d.SecondV);
                        draw.Scale1 = d.Ratio;
                        draw.Scale2 = d.Bias;
                        draw.Gain = new(d.Cross.X, d.Cross.Y, d.WarpCross.X, d.WarpCross.Y);
                        draw.UvScale = new(d.WarpRatio.X, d.WarpRatio.Y, d.WarpBias.X, d.WarpBias.Y);
                        draw.Tiles = d.Second == null ? 0 : d.Combine + 1;
                        draw.Terrain = d.AlphaMode;
                        draw.ThirdLayer = GpuView.ParticleLayer(d.Third);
                        draw.FourthLayer = GpuView.ParticleLayer(d.Fourth);
                        draw.Palette = new(
                            d.Palette == null ? 0 : 1 + d.PaletteBorder,
                            d.PaletteOffset,
                            0,
                            0
                        );
                        ctx.PixelShader.SetShaderResource(2, Map(d.Second));
                        ctx.PixelShader.SetShaderResource(3, Map(d.Third?.Texture));
                        ctx.PixelShader.SetShaderResource(4, Map(d.Fourth?.Texture));
                        ctx.PixelShader.SetShaderResource(5, Map(d.Palette));
                        draw.Warp = d.Distortion == null ? 0 : d.Power;
                        ctx.PixelShader.SetShaderResource(0, d.Screen ? screen : Map(d.Texture));
                        ctx.PixelShader.SetShaderResource(1, Map(d.Distortion));
                        Submit(stream, 10, d.First, d.Count, draw);
                    }
                }
                if (fx.HasFilters)
                {
                    (draw.Blur, draw.Split) = fx.FilterAt(time);
                    Snapshot(fx);
                    Screen(3);
                }
            }
        }
        if (tracking)
        {
            tracking = false;
            foreach (var key in maps.Keys.Where(k => !touched.Contains(k)).ToArray())
            {
                var srv = maps[key];
                maps.Remove(key);
                assets.Remove(srv);
                srv.Dispose();
            }
            touched.Clear();
        }
        ctx.CopyResource(postEnabled ? ResolveScene(v) : color, readback);
        var mapped = ctx.MapSubresource(readback, 0, MapMode.Read, MapFlags.None);
        try
        {
            for (int y = 0; y < h; y++)
                System.Buffer.MemoryCopy(
                    (void*)(mapped.DataPointer + y * mapped.RowPitch),
                    (void*)(frame.Address + y * frame.RowBytes),
                    frame.RowBytes,
                    w * 4
                );
        }
        finally
        {
            ctx.UnmapSubresource(readback, 0);
        }
    }
}
