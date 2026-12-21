using System.Numerics;
using Avalonia.OpenGL;
using Godbert.Workspace;

namespace Godbert.Studio.Rendering;

sealed partial class GpuView : Panel
{
    const int Texture2D = 0x0DE1,
        ArrayBuffer = 0x8892,
        Rgba = 0x1908;
    readonly List<(
        int Buffer,
        int Count,
        int Texture,
        int Detail,
        bool Blend,
        TransparentRange[] Ranges,
        string? Material,
        float HairCut,
        StudioMaterial? Surface,
        int[] Layers,
        bool Target,
        GpuBatch Batch,
        int Spec0,
        int Spec1
    )> draws = [];
    readonly Dictionary<Pixels, int> textures = [];
    int program;
    public int DepthBits { get; private set; }
    int depth,
        depthW,
        depthH;

    unsafe void EnsureDepth(GlInterface gl, int w, int h)
    {
        var get = (delegate* unmanaged[Stdcall]<int, int*, void>)gl.GetProcAddress("glGetIntegerv");
        if (get == null)
            throw new InvalidOperationException(UiText.Viewport_MissingGlGetIntegerv);
        int bits = 0;
        get(0x0D56, &bits);
        if (bits == 0 || depth != 0 && (w != depthW || h != depthH))
        {
            if (depth == 0)
                depth = gl.GenRenderbuffer();
            gl.BindRenderbuffer(0x8D41, depth);
            gl.RenderbufferStorage(0x8D41, 0x81A5, w, h);
            gl.FramebufferRenderbuffer(0x8D40, 0x8D00, 0x8D41, depth);
            gl.BindRenderbuffer(0x8D41, 0);
            depthW = w;
            depthH = h;
            get(0x0D56, &bits);
        }
        if (bits == 0 || gl.CheckFramebufferStatus(0x8D40) != 0x8CD5)
            throw new InvalidOperationException(UiText.Viewport_DepthBufferUnavailable);
        DepthBits = bits;
    }

    Scene? loaded;

    public void RefreshVertices(Scene? target = null)
    {
        int batch = UpdateVertices(Model!, false, 0);
        if (target != null)
            UpdateVertices(target, true, batch);
        dirty = true;
        RequestNextFrameRendering();
    }

    public void UpdateActor(CastPose pose)
    {
        if (pose.Animation == null || pose.Opacity <= 0)
            return;
        UpdateVertices(pose.Animation.Scene, false, pose.FirstBatch);
        dirty = true;
    }

    GpuBatch[]? residentSource;
    (ResidentActor Actor, int First)[] residentRuns = [];
    readonly HashSet<Motion> failedResidents = [];
    int residentFrame = -1;

    internal bool HasResidents => residentRuns.Length != 0 || Model?.Residents.Count > 0;

    // Four rows shared by the fallback pixel programs. The last row stores
    // the UV address, distortion toggle and the two AVFX arithmetic selectors.
    internal static Matrix4x4 ParticleLayer(Effect.TextureLayer? layer)
    {
        if (layer is not { } slot)
            return default;
        var uv = slot.Transform;
        return new Matrix4x4(
            uv.M11,
            uv.M22,
            uv.M31,
            uv.M32,
            uv.M21,
            uv.M12,
            0,
            0,
            0,
            0,
            0,
            0,
            slot.Address,
            slot.Distorted ? 1 : 0,
            slot.ColorOperation + 1,
            slot.AlphaOperation
        );
    }

    internal void SampleResidents()
    {
        if (RenderEye is not { } eye || Model?.IsTerrain != true)
            return;
        int frame = (int)(SceneTime * 24);
        if (residentSource != Batches)
        {
            residentSource = Batches;
            failedResidents.Clear();
            residentRuns = Batches
                .Index()
                .Where(x =>
                    x.Item.Resident != null
                    && (x.Index == 0 || !ReferenceEquals(Batches[x.Index - 1].Resident, x.Item.Resident))
                )
                .Select(x => (x.Item.Resident!, x.Index))
                .ToArray();
        }
        else if (frame == residentFrame)
            return;
        residentFrame = frame;
        foreach (var (actor, first) in residentRuns)
        {
            if (
                actor.Animation is not { Duration: > 0 } motion
                || failedResidents.Contains(motion)
                || Vector3.DistanceSquared(eye, actor.Label) > 90 * 90
            )
                continue;
            try
            {
                motion.Sample(SceneTime % motion.Duration);
                UpdateVertices(motion.Scene, false, first, actor);
                dirty = true;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                failedResidents.Add(motion);
                Settings.Log(ex.Message);
            }
        }
    }

    int UpdateVertices(Scene scene, bool facingCaster, int batch, ResidentActor? actor = null)
    {
        int cursor = 0;
        var world = actor?.Point.World ?? Matrix4x4.Identity;
        Matrix4x4 normal = default;
        if (actor != null && Matrix4x4.Invert(world, out var inv))
            normal = Matrix4x4.Transpose(inv);
        var orientation = facingCaster ? Matrix4x4.CreateRotationY(MathF.PI) : world;
        foreach (var group in scene.Parts.GroupBy(p => p.Surface))
        foreach (var part in group)
        foreach (int k in part.Indices)
        {
            var vertices = Batches[batch].Vertices;
            var p = part.Positions[k];
            var n = part.Normals[k];
            if (actor != null)
            {
                if (!ReferenceEquals(Batches[batch].Resident, actor))
                    throw new InvalidDataException(UiText.Viewport_ResidentBatchMismatch);
                p = Vector3.Transform(p, world);
                n = Vector3.TransformNormal(n, normal);
                if (n.LengthSquared() > 1e-9f)
                    n = Vector3.Normalize(n);
            }
            if (facingCaster)
            {
                p = new(-p.X, p.Y, TargetSpan - p.Z);
                n = new(-n.X, n.Y, -n.Z);
            }
            if (Batches[batch].ShaderAttributes is { } output && part.ShaderAttributes is { } input)
            {
                int vertex = cursor / Batches[batch].Stride;
                int sourceOffset = k * TangentFrame.AttributeStride;
                int targetOffset = vertex * TangentFrame.AttributeStride;
                Array.Copy(input, sourceOffset + 3, output, targetOffset + 3, 2);
                if (actor != null || facingCaster)
                    TangentFrame.Read(input, k).Transform(orientation).Write(output, vertex);
            }
            vertices[cursor] = p.X;
            vertices[cursor + 1] = p.Y;
            vertices[cursor + 2] = p.Z;
            vertices[cursor + 3] = n.X;
            vertices[cursor + 4] = n.Y;
            vertices[cursor + 5] = n.Z;
            cursor += Batches[batch].Stride;
            if (cursor == vertices.Length)
            {
                cursor = 0;
                batch++;
            }
        }
        return batch;
    }

    bool dirty;
    public Effect? Fx;
    GpuBatch[]? loadedBatches;
    public float TargetSpan,
        TargetSize;
    internal Atmosphere? SkyState;
    internal Vector4? WeatherLight => SkyState?.Light;

    internal Vector4 SkyProjection(int w, int h)
    {
        var sky = SkyState?.Sky;
        return new(
            RenderEye != null ? MathF.Tan((Lens?.VerticalFov ?? 1.12f) * .5f) : 0,
            (float)w / h,
            sky == null ? 0 : 1f / sky.Width,
            sky == null ? 0 : (float)SkyState!.Depth / sky.Height
        );
    }

    internal Matrix4x4 Underwater()
    {
        if (RenderEye is not { } eye || Model?.WaterAbove(eye, SkyState, SceneTime) is not { } sample)
            return default;
        var water = sample.Water;
        var state = WaterData(water);
        var deep = Vector3.SquareRoot(Vector3.Clamp(water.Deep, Vector3.Zero, Vector3.One));
        state.M14 = sample.Depth;
        state.M21 = deep.X;
        state.M22 = deep.Y;
        state.M23 = deep.Z;
        // Rows 0-1 hold transmittance and deep colour. Underwater, row 2 controls
        // vertical attenuation and row 3 animates the surface light pattern.
        state.M24 = 0;
        state.M31 = 1;
        state.M32 = -1;
        if (Model.Underwater is { } zone)
        {
            float distance = Math.Clamp(
                (sample.Depth - zone.DepthStart) / Math.Max(1, zone.DepthRange),
                0,
                1
            );
            var fog = Vector3.Lerp(zone.ShallowFog, zone.DeepFog, distance);
            state.M24 = Math.Clamp((sample.Depth - zone.FadeStart) / Math.Max(1, zone.FadeRange), 0, 1);
            state.M31 = fog.X;
            state.M32 = fog.Y;
            state.M33 = fog.Z;
            state.M34 = Math.Clamp(zone.Lighting, 0, 1);
            state.M41 = Math.Max(.01f, Math.Abs(zone.UV.X));
            state.M42 = Math.Max(.01f, Math.Abs(zone.UV.Y));
            state.M43 = zone.Scroll * SceneTime;
            state.M44 = Math.Clamp(zone.Intensity, 0, 1);
        }
        return state;
    }

    internal static Matrix4x4 WaterData(StudioMaterial.WaterSettings water)
    {
        var pass = Vector3.SquareRoot(Vector3.Clamp(water.Transmission, Vector3.Zero, Vector3.One));
        var foam = Vector3.SquareRoot(water.Foam);
        return new(
            pass.X,
            pass.Y,
            pass.Z,
            Math.Clamp(water.Normal, 0, 4),
            foam.X,
            foam.Y,
            foam.Z,
            Math.Clamp(water.FoamAlpha, 0, 1),
            Math.Clamp(water.Speed.X, -4, 4),
            Math.Clamp(water.Speed.Y, -4, 4),
            0,
            0,
            0,
            0,
            0,
            0
        );
    }

    internal Vector4 WorldMotion(StudioMaterial? surface)
    {
        var wind = SkyState?.Wind ?? Vector4.UnitZ;
        return new(
            wind.X,
            wind.Y,
            SceneTime,
            surface?.Flowing == true ? 1
                : surface?.WindAffected == true
                    ? surface.Waving ? 3
                        : 2
                : 0
        );
    }

    internal CutsceneCamera? Lens;
    internal Matrix4x4 ViewRotation
    {
        get
        {
            if (Lens is not { } lens)
                return Pose.Rotation;
            var matrix = lens.View;
            matrix.Translation = Vector3.Zero;
            return matrix;
        }
    }
    internal Vector3? Eye;
    internal bool PerspectiveMap;
    internal Vector3? RenderEye =>
        Lens?.Eye
        ?? Eye
        ?? (
            PerspectiveMap && Model is { IsTerrain: true } map
                ? OrbitPosition(map, Pose, (float)Bounds.Width, (float)Bounds.Height)
                : null
        );

    internal static Vector3 OrbitPosition(Scene map, Camera pose, float w, float h)
    {
        float min = Math.Max(1, Math.Min(w, h));
        float span = map.FrameSize / Math.Max(.1f, pose.Zoom);
        var offset = new Vector3(
            -pose.X * w / min / .88f,
            -pose.Y * h / min / .88f,
            h / min / (1.76f * MathF.Tan(.56f))
        );
        return map.Focus + Vector3.TransformNormal(offset * span, Matrix4x4.Transpose(pose.Rotation));
    }

    // Aerial views can put the eye a kilometre above the map. Limit the air
    // column there while keeping the local weather intact at ground level.
    internal float Altitude =>
        Lens == null && Model is { IsTerrain: true } map && RenderEye is { } eye
            ? Math.Max(0, eye.Y - map.Focus.Y - 80)
            : 0;
    internal float FogScale => 1 / (1 + Altitude / 115);
    internal float NearPlane => Lens?.Near ?? Math.Clamp(.06f + Altitude * .004f, .06f, 4);

    internal Matrix4x4 Perspective(Scene model, int width, int height, Vector3 eye)
    {
        float far = Lens?.Far ?? Math.Max(100, Vector3.Distance(eye, model.Center) + model.Diameter);
        return Matrix4x4.CreatePerspectiveFieldOfView(
            Lens?.VerticalFov ?? 1.12f,
            (float)width / height,
            NearPlane,
            far
        );
    }

    internal Matrix4x4 Projection(Scene model, int w, int h, Matrix4x4 rotation)
    {
        if (RenderEye is { } eye)
        {
            var perspective = Perspective(model, w, h, eye);
            // OpenGL clip depth is in [-w, w].
            perspective.M33 = 2 * perspective.M33 + 1;
            perspective.M43 *= 2;
            return Matrix4x4.CreateTranslation(-eye) * rotation * perspective;
        }
        float distance = Fx == null ? 0 : TargetSpan;
        var center = model.Focus + Vector3.UnitZ * (distance * .5f);
        float frame = Math.Max(model.FrameSize, TargetSize) + distance * Math.Min(1f, (float)h / w);
        float size = 1.76f * Math.Min(w, h) * Pose.Zoom / frame;
        float depth =
            model.Diameter + TargetSize + 2 * Vector3.Distance(model.Focus, model.Center) + distance;
        return Matrix4x4.CreateTranslation(-center)
            * rotation
            * Matrix4x4.CreateScale(size / w, size / h, (Fx == null ? -1.9f : -.24f) / depth)
            * Matrix4x4.CreateTranslation(2 * Pose.X, -2 * Pose.Y, 0);
    }

    public float ActorVisibility = 1;
    public float SceneTime;
    public float FxTime;
    public CutsceneEffects? CutsceneEffects;
    WorldEffect[] localEffects = [];
    ScenePoint[] lamps = [];
    Scene? localScene;
    Scene.LocalEffects? loader;
    internal Vector3? StreamingOrigin { get; set; }
    Vector3? sampledEye;
    Vector3? sampledOrigin;
    bool loadingWorld;

    public void ClearWorld()
    {
        localEffects = [];
        lamps = [];
        localScene = null;
        loader = null;
        sampledEye = null;
        sampledOrigin = null;
    }

    public async void UpdateWorld(CancellationToken token)
    {
        if (Model is not { IsTerrain: true } map || RenderEye is not { } eye || token.IsCancellationRequested)
        {
            ClearWorld();
            return;
        }
        if (localScene != map)
        {
            ClearWorld();
            localScene = map;
            loader = new(map);
        }
        var origin = StreamingOrigin ?? eye;
        if (
            loadingWorld
            || (
                sampledEye is { } previous
                && Vector3.DistanceSquared(eye, previous) < 16
                && sampledOrigin is { } priorOrigin
                && Vector3.DistanceSquared(origin, priorOrigin) < 16
            )
        )
            return;
        sampledEye = eye;
        sampledOrigin = origin;
        var stream = loader!;
        loadingWorld = true;
        try
        {
            var nearby = await Task.Run(
                () =>
                {
                    var lights = map
                        .Points.Where(point =>
                            point.Lamp is { Range: > 0 } lamp
                            && float.IsFinite(lamp.Radiance.LengthSquared())
                            && Vector3.Distance(eye, lamp.Position) < lamp.Range + 45
                        )
                        .OrderBy(point => Vector3.DistanceSquared(eye, point.Position))
                        .ToArray();
                    return (lights, fx: stream.Near(origin, token));
                },
                token
            );
            if (stream != loader || map != Model || token.IsCancellationRequested)
                return;
            lamps = nearby.lights;
            localEffects = nearby.fx;
            RequestNextFrameRendering();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Settings.Log(e.Message);
        }
        finally
        {
            loadingWorld = false;
            if (
                !token.IsCancellationRequested
                && loader != null
                && (
                    stream != loader
                    || RenderEye is { } current
                        && (
                            Vector3.DistanceSquared(current, eye) >= 16
                            || Vector3.DistanceSquared(StreamingOrigin ?? current, origin) >= 16
                        )
                )
            )
                UpdateWorld(token);
        }
    }

    internal (Matrix4x4 Locations, Matrix4x4 Colors, Matrix4x4 BoundsMin, Matrix4x4 BoundsMax) Lights(
        Matrix4x4 rotation
    )
    {
        var sky = SkyState;
        var eye = RenderEye ?? Vector3.Zero;
        float Contribution(SceneLamp lamp)
        {
            float distance = Vector3.Distance(eye, lamp.Position);
            float influence = lamp.Range / (lamp.Range + distance);
            var radiance = Vector3.Max(lamp.Radiance, Vector3.Zero);
            float brightness = Vector3.Dot(radiance, new Vector3(.2126f, .7152f, .0722f));
            return brightness * influence * influence;
        }
        var sources = lamps
            .Select(point =>
            {
                var lamp = point.Lamp!;
                var strength =
                    sky == null ? 1 : point.Behaviour?.Intensity(sky.WeatherId, sky.DaySeconds) ?? 1;
                if (point.Motion == null && strength == 1)
                    return lamp;
                return lamp with
                {
                    Position =
                        point.Motion == null
                            ? lamp.Position
                            : Vector3.Transform(lamp.Position, point.Motion.Delta(SceneTime)),
                    Radiance = lamp.Radiance * strength,
                };
            })
            .Where(lamp => lamp.Radiance.LengthSquared() > 0)
            .DistinctBy(lamp => (lamp.Position, lamp.Range, lamp.Radiance, lamp.Bounds))
            .OrderByDescending(Contribution)
            .Take(4)
            .ToArray();
        Matrix4x4 locations = default,
            colors = default,
            boundsMin = default,
            boundsMax = default;
        for (int i = 0; i < sources.Length; i++)
        {
            var l = sources[i];
            var p = Vector3.Transform(l.Position, rotation);
            for (int j = 0; j < 3; j++)
            {
                locations[i, j] = p[j];
                colors[i, j] = l.Radiance[j] * (SkyState?.LampGain ?? 1);
            }
            locations[i, 3] = l.Range;
            if (l.Bounds is { Min: { } min, Max: { } max } && min.X < max.X && min.Y < max.Y && min.Z < max.Z)
            {
                for (int axis = 0; axis < 3; axis++)
                {
                    boundsMin[i, axis] = min[axis];
                    boundsMax[i, axis] = max[axis];
                }
                boundsMin[i, 3] = 1;
            }
        }
        return (locations, colors, boundsMin, boundsMax);
    }

    (Effect Fx, EffectPose Pose)[] weaponLayers = [];
    float weaponTime;

    public void UpdateWeapons(Motion? animation, float seconds)
    {
        weaponTime = seconds;
        weaponLayers = animation?.WeaponEffects is { Count: > 0 } layers
            ? layers.Select(x => (x.Fx, animation.WeaponPose(x))).ToArray()
            : [];
    }

    readonly Effect rain = SaintCoinach.Graphics.Effect.Effect.Weather(),
        snow = SaintCoinach.Graphics.Effect.Effect.Weather();

    public IEnumerable<(
        Effect Fx,
        float Time,
        EffectPlacement? Placement,
        EffectPose? Pose,
        int Layer
    )> ActiveEffects(Effect? main)
    {
        if (RenderEye is { } eye && SkyState is { } atmosphere)
        {
            if (atmosphere.Rain is { } drops)
            {
                rain.SetWeather(drops, eye, atmosphere.Wind);
                yield return (rain, SceneTime, null, null, -1);
            }
            if (atmosphere.Snow is { } flakes)
            {
                snow.SetWeather(flakes, eye, atmosphere.Wind);
                yield return (snow, SceneTime, null, null, -1);
            }
        }
        int submitted = 0;
        foreach (var layer in localEffects)
        {
            var strength =
                SkyState == null
                    ? 1
                    : layer.Behaviour?.Intensity(SkyState.WeatherId, SkyState.DaySeconds) ?? 1;
            if (strength <= 0)
                continue;
            var placement = layer.Placement;
            if (strength < 1)
            {
                var color = placement.Color;
                color.W *= strength;
                placement = placement with { Color = color };
            }
            yield return (
                layer.Asset,
                SceneTime % layer.Asset.Duration,
                placement,
                layer.Pose(SceneTime),
                -1
            );
            if (++submitted >= 12)
                break;
        }
        if (CutsceneEffects != null)
            foreach (
                var (effect, time, placement, pose) in CutsceneEffects.At(
                    FxTime * CutsceneSequence.FramesPerSecond
                )
            )
                yield return (effect, time, placement, pose, -1);
        if (main != null && FxTime >= 0 && FxTime < main.Duration)
            yield return (main, FxTime, Placement, ActorPose, 0);
        foreach (var (index, (fx, delay, placement)) in ExtraEffects.Index())
        {
            float time = FxTime - delay;
            if (time >= 0 && time < fx.Duration)
                yield return (fx, time, placement, ActorPose, index + 1);
        }
        foreach (var (fx, pose) in weaponLayers)
            if (fx.Duration > 0)
                yield return (fx, weaponTime % fx.Duration, null, pose, -1);
    }

    public EffectPlacement? Placement;
    public EffectPose? ActorPose;
    public (Effect Effect, float Delay, EffectPlacement? Placement)[] ExtraEffects = [];
    Effect? loadedFx;
    readonly TransparentOrder transparency = new();
    int transparentIndices;
    int particleBuffer,
        screenTexture;

    // One triangle across the viewport, with the same stride as the mesh stream.
    internal static readonly float[] Fullscreen =
    [
        -1,
        -1,
        0,
        0,
        0,
        0,
        0,
        0,
        0,
        0,
        3,
        -1,
        0,
        0,
        0,
        0,
        0,
        0,
        0,
        0,
        -1,
        3,
        0,
        0,
        0,
        0,
        0,
        0,
        0,
        0,
    ];

    unsafe void ScreenPass(GlInterface gl, int mode)
    {
        var identity = Matrix4x4.Identity;
        gl.UniformMatrix4fv(gl.GetUniformLocationString(program, "projection"), 1, false, &identity);
        gl.Uniform1f(gl.GetUniformLocationString(program, "particles"), mode);
        gl.Disable(0x0B71);
        gl.DepthMask(0);
        gl.Disable(0x0BE2);
        fixed (float* v = Fullscreen)
            gl.BufferData(ArrayBuffer, Fullscreen.Length * 4, (nint)v, 0x88E0);
        gl.DrawArrays(4, 0, 3);
    }

    unsafe void CopyScene(GlInterface gl, int w, int h)
    {
        var copy = (delegate* unmanaged[Stdcall]<int, int, int, int, int, int, int, int, void>)
            gl.GetProcAddress("glCopyTexImage2D");
        if (copy == null)
            throw new NotSupportedException(UiText.Viewport_FramebufferCopyUnavailable);
        gl.ActiveTexture(0x84C0);
        if (screenTexture == 0)
        {
            screenTexture = gl.GenTexture();
            gl.BindTexture(Texture2D, screenTexture);
            gl.TexParameteri(Texture2D, 0x2801, 0x2601);
            gl.TexParameteri(Texture2D, 0x2800, 0x2601);
            gl.TexParameteri(Texture2D, 0x2802, 0x812F);
            gl.TexParameteri(Texture2D, 0x2803, 0x812F);
        }
        gl.BindTexture(Texture2D, screenTexture);
        copy(Texture2D, 0, Rgba, 0, 0, w, h, 0);
    }

    public int ParticleVertices { get; internal set; }
    public Scene? Model;
    GpuBatch[] batches = [];
    public GpuBatch[] Batches
    {
        get => batches;
        set
        {
            if (ReferenceEquals(batches, value))
                return;
            batches =
                glView != null && value.Any(batch => batch.Instances != null)
                    ? value.SelectMany(batch => batch.Expand()).ToArray()
                    : value;
            residentSource = null;
            residentRuns = [];
            failedResidents.Clear();
        }
    }
    public Camera Pose;
    public float Exposure = 1,
        LightAngle = -.65f,
        Cut;
    public bool Details = true;
    internal bool ClientWater = true;
    public string? HiddenMaterial;
    public Action<string>? Ready,
        Failed;
    public bool Active => dx != null || program != 0 && Failure == null;
    public string? Failure;
    TaskCompletionSource<Pixels>? capture;

    public Task<Pixels> Capture()
    {
        capture ??= new(TaskCreationOptions.RunContinuationsAsynchronously);
        RequestNextFrameRendering();
        return capture.Task;
    }

    void Fail(Exception ex)
    {
        Failure = ex.Message;
        capture?.TrySetException(ex);
        capture = null;
        Dispatcher.UIThread.Post(() => Failed?.Invoke(ex.Message));
    }

    void OnOpenGlInit(GlInterface gl)
    {
        try
        {
            int vs = gl.CreateShader(0x8B31),
                fs = gl.CreateShader(0x8B30);
            try
            {
                void Check(string? error)
                {
                    if (!string.IsNullOrEmpty(error))
                        throw new InvalidOperationException(error);
                }
                Check(gl.CompileShaderAndGetError(vs, Vertex));
                Check(gl.CompileShaderAndGetError(fs, Fragment));
                program = gl.CreateProgram();
                gl.AttachShader(program, vs);
                gl.AttachShader(program, fs);
                string[] names = ["position", "normal", "uv", "edge", "strand", "tint", "windWeights"];
                for (int i = 0; i < names.Length; i++)
                    gl.BindAttribLocationString(program, i, names[i]);
                Check(gl.LinkProgramAndGetError(program));
            }
            finally
            {
                gl.DeleteShader(vs);
                gl.DeleteShader(fs);
            }
            Failure = null;
            Ready?.Invoke(gl.Renderer ?? "OpenGL");
        }
        catch (Exception e)
        {
            Fail(e);
        }
    }

    void Release(GlInterface gl)
    {
        if (screenTexture != 0)
            gl.DeleteTexture(screenTexture);
        if (transparentIndices != 0)
            gl.DeleteBuffer(transparentIndices);
        if (particleBuffer != 0)
            gl.DeleteBuffer(particleBuffer);
        foreach (var d in draws)
            gl.DeleteBuffer(d.Buffer);
        foreach (var t in textures.Values)
            gl.DeleteTexture(t);
        draws.Clear();
        textures.Clear();
        loaded = null;
        loadedFx = null;
        loadedBatches = null;
        transparentIndices = particleBuffer = screenTexture = 0;
    }

    void OnOpenGlDeinit(GlInterface gl)
    {
        Release(gl);
        if (depth != 0)
            gl.DeleteRenderbuffer(depth);
        depth = 0;
        if (program != 0)
            gl.DeleteProgram(program);
        program = 0;
        capture?.TrySetCanceled();
        capture = null;
    }

    void OnOpenGlLost()
    {
        draws.Clear();
        textures.Clear();
        loaded = null;
        loadedFx = null;
        loadedBatches = null;
        transparentIndices = particleBuffer = screenTexture = 0;
        depth = program = 0;
        Fail(new InvalidOperationException(UiText.Viewport_GraphicsContextLost));
    }

    unsafe int Upload(GlInterface gl, Pixels? p)
    {
        if (p == null)
            return 0;
        if (textures.TryGetValue(p, out var id))
            return id;
        textures[p] = id = gl.GenTexture();
        gl.BindTexture(Texture2D, id);
        gl.TexParameteri(Texture2D, 0x2801, 0x2601);
        gl.TexParameteri(Texture2D, 0x2800, 0x2601);
        gl.TexParameteri(Texture2D, 0x2802, 0x2901);
        gl.TexParameteri(Texture2D, 0x2803, 0x2901);
        fixed (byte* b = p.Bgra)
            gl.TexImage2D(Texture2D, 0, Rgba, p.Width, p.Height, 0, Rgba, 0x1401, (nint)b);
        var mip = (delegate* unmanaged[Stdcall]<int, void>)gl.GetProcAddress("glGenerateMipmap");
        if (mip != null && BitOperations.IsPow2(p.Width) && BitOperations.IsPow2(p.Height))
        {
            mip(Texture2D);
            gl.TexParameteri(Texture2D, 0x2801, 0x2703);
        }
        return id;
    }

    unsafe void OnOpenGlRender(GlInterface gl, int fb)
    {
        if (Failure != null || program == 0)
            return;
        try
        {
            double scale = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
            int w = Math.Max(1, (int)Math.Round(Bounds.Width * scale)),
                h = Math.Max(1, (int)Math.Round(Bounds.Height * scale));
            gl.BindFramebuffer(0x8D40, fb);
            EnsureDepth(gl, w, h);
            gl.Viewport(0, 0, w, h);
            gl.Enable(0x0B71);
            gl.DepthMask(1);
            gl.DepthFunc(0x0201);
            gl.Disable(0x0BE2);
            gl.Disable(0x0B44);
            gl.ClearDepth(1);
            var bg = ClearRgb;
            gl.ClearColor(bg.X, bg.Y, bg.Z, 1);
            gl.Clear(0x4100);
            if (Model is not { } model)
                return;
            gl.ActiveTexture(0x84C0);
            if (loaded != model || loadedFx != Fx || loadedBatches != Batches)
            {
                // Match DX11's flight cache. A new near set does not invalidate distant buffers.
                bool reuse = loaded == model && model.IsTerrain && loadedFx == Fx && Lens == null;
                var retained = new Dictionary<GpuBatch, int>(ReferenceEqualityComparer.Instance);
                if (reuse)
                {
                    foreach (var d in draws)
                        retained[d.Batch] = d.Buffer;
                    draws.Clear();
                }
                else
                    Release(gl);
                foreach (var batch in Batches)
                {
                    int texture = Upload(gl, batch.Surface?.Strands ?? batch.Surface?.Color);
                    int detail = Upload(gl, batch.Surface?.Detail);
                    var ranges = batch.BlendRanges();
                    bool existing = retained.Remove(batch, out int buffer);
                    if (!existing)
                        buffer = gl.GenBuffer();
                    var surface = batch.Surface;
                    int[] layers =
                        surface?.Terrain is { } terrain
                            ? [Upload(gl, terrain.Color), Upload(gl, terrain.Detail)]
                        : surface?.Tiles.Length > 0
                            ?
                            [
                                Upload(gl, surface.TileWeights),
                                .. surface.Tiles.Select(t => Upload(gl, t.Detail)),
                            ]
                        : [];
                    draws.Add(
                        (
                            buffer,
                            batch.Vertices.Length / batch.Stride,
                            texture,
                            detail,
                            batch.Surface?.Blend == true,
                            ranges,
                            batch.Surface?.Path,
                            batch.Surface?.Strands == null ? 0 : Math.Max(.01f, batch.Surface.Cutoff),
                            surface,
                            layers,
                            batch.IsTarget,
                            batch,
                            Upload(gl, surface?.Reflectance),
                            Upload(gl, surface?.SecondReflectance ?? surface?.AmbientOcclusion)
                        )
                    );
                    if (existing)
                        continue;
                    gl.BindBuffer(ArrayBuffer, buffer);
                    fixed (float* v = batch.Vertices)
                        gl.BufferData(ArrayBuffer, batch.Vertices.Length * 4, (nint)v, 0x88E4);
                }
                foreach (int buffer in retained.Values)
                    gl.DeleteBuffer(buffer);
                if (reuse)
                {
                    var live = new HashSet<int>();
                    foreach (var d in draws)
                    {
                        live.Add(d.Texture);
                        live.Add(d.Detail);
                        live.Add(d.Spec0);
                        live.Add(d.Spec1);
                        live.UnionWith(d.Layers);
                    }
                    foreach (
                        var extra in new[]
                        {
                            SkyState?.Sky,
                            SkyState?.CloudBand,
                            SkyState?.CloudSheet,
                        }.Concat(
                            draws
                                .Where(d => d.Surface?.Flowing == true)
                                .SelectMany(d => new[] { d.Surface?.Waves, d.Surface?.Whitecaps })
                        )
                    )
                        if (extra != null && textures.TryGetValue(extra, out var texture))
                            live.Add(texture);
                    foreach (var pair in textures.Where(t => !live.Contains(t.Value)).ToArray())
                    {
                        gl.DeleteTexture(pair.Value);
                        textures.Remove(pair.Key);
                    }
                }
                loaded = model;
                loadedFx = Fx;
                loadedBatches = Batches;
                dirty = false;
            }
            if (dirty)
            {
                for (int i = 0; i < draws.Count; i++)
                {
                    if (
                        (Lens != null || HasResidents)
                        && Batches[i].Cast?.Animation == null
                        && Batches[i].Resident == null
                    )
                        continue;
                    gl.BindBuffer(ArrayBuffer, draws[i].Buffer);
                    var data = Batches[i].Vertices;
                    if (draws[i].Blend)
                        draws[i] = draws[i] with { Ranges = Batches[i].BlendRanges() };
                    fixed (float* v = data)
                        gl.BufferData(ArrayBuffer, data.Length * 4, (nint)v, 0x88E0);
                }
                dirty = false;
            }
            gl.UseProgram(program);
            int Loc(string name) => gl.GetUniformLocationString(program, name);
            var rotation = ViewRotation;
            var projection = Projection(model, w, h, rotation);
            gl.UniformMatrix4fv(Loc("projection"), 1, false, &projection);
            gl.UniformMatrix4fv(Loc("rotation"), 1, false, &rotation);
            gl.Uniform1f(Loc("landscape"), model.IsTerrain ? 1 : 0);
            gl.Uniform1f(Loc("wire"), Pose.Wire ? 1 : 0);

            gl.Uniform1f(Loc("exposure"), Exposure);
            gl.Uniform1i(Loc("spec0"), 6);
            gl.Uniform1i(Loc("spec1"), 7);
            gl.Uniform1i(Loc("albedo"), 0);
            gl.Uniform1i(Loc("detail"), 1);
            for (int unit = 0; unit < 4; unit++)
                gl.Uniform1i(Loc("layer" + unit), unit + 2);
            int terrainFlag = Loc("terrain"),
                tileCount = Loc("tileCount"),
                alphaLimit = Loc("alphaLimit"),
                unlit = Loc("unlit");
            gl.Uniform1f(Loc("lightAngle"), LightAngle);
            gl.Uniform1f(Loc("weatherScale"), WeatherLight?.W ?? -1);
            gl.Uniform1f(Loc("weatherR"), WeatherLight?.X ?? 0);
            gl.Uniform1f(Loc("weatherG"), WeatherLight?.Y ?? 0);
            gl.Uniform1f(Loc("weatherB"), WeatherLight?.Z ?? 0);
            gl.Uniform1f(Loc("cut"), Cut);
            int hairCut = Loc("hairCut");
            int use = Loc("textured"),
                normal = Loc("useDetail"),
                alpha = Loc("transparent");
            for (int i = 0; i < 7; i++)
                gl.EnableVertexAttribArray(i);
            var sky = SkyProjection(w, h);
            var sun = SkyState?.Sun ?? default;
            var fog = SkyState?.Fog ?? default;
            fog.W *= FogScale;
            var air = SkyState?.Air ?? default;
            var atmosphere = new Matrix4x4(
                sun.X,
                sun.Y,
                sun.Z,
                sun.W,
                sky.X,
                sky.Y,
                sky.Z,
                sky.W,
                fog.X,
                fog.Y,
                fog.Z,
                fog.W,
                air.X,
                air.Y,
                SkyState?.Depth ?? 0,
                air.W
            );
            gl.UniformMatrix4fv(Loc("atmosphere"), 1, false, &atmosphere);
            var lo = SkyState?.Haze ?? default;
            var hi = SkyState?.Upper ?? default;
            var haze = new Matrix4x4(
                lo.X,
                lo.Y,
                lo.Z,
                lo.W,
                hi.X,
                hi.Y,
                hi.Z,
                RenderEye?.Y ?? 0,
                0,
                0,
                0,
                0,
                0,
                0,
                0,
                0
            );
            var diffuse = SkyState?.CloudDiffuse ?? default;
            var ambient = SkyState?.CloudAmbient ?? default;
            haze.M31 = diffuse.X;
            haze.M32 = diffuse.Y;
            haze.M33 = diffuse.Z;
            haze.M34 = diffuse.W;
            haze.M41 = ambient.X;
            haze.M42 = ambient.Y;
            haze.M43 = ambient.Z;
            haze.M44 = ambient.W;
            gl.Uniform1f(Loc("fogFade"), air.Z);
            gl.UniformMatrix4fv(Loc("haze"), 1, false, &haze);
            var underwater = Underwater();
            gl.UniformMatrix4fv(Loc("underwater"), 1, false, &underwater);
            var harmonics = SkyState?.Harmonics ?? default;
            var quadraticHarmonics = SkyState?.QuadraticHarmonics ?? default;
            var zonal = SkyState?.ZonalHarmonics ?? default;
            gl.UniformMatrix4fv(Loc("quadraticHarmonics"), 1, false, &quadraticHarmonics);
            gl.Uniform1f(Loc("zonalRed"), zonal.X);
            gl.Uniform1f(Loc("zonalGreen"), zonal.Y);
            gl.Uniform1f(Loc("zonalBlue"), zonal.Z);
            gl.UniformMatrix4fv(Loc("harmonics"), 1, false, &harmonics);
            var (locations, colors, boundsMin, boundsMax) = Lights(rotation);
            gl.UniformMatrix4fv(Loc("lampMin"), 1, false, &boundsMin);
            gl.UniformMatrix4fv(Loc("lampMax"), 1, false, &boundsMax);
            gl.UniformMatrix4fv(Loc("lamps"), 1, false, &locations);
            gl.UniformMatrix4fv(Loc("lampColors"), 1, false, &colors);
            gl.Uniform1f(Loc("invWidth"), 1f / w);
            gl.Uniform1f(Loc("invHeight"), 1f / h);
            gl.Uniform1f(Loc("windX"), SkyState?.Wind.X ?? 0);
            gl.Uniform1f(Loc("windY"), SkyState?.Wind.Y ?? 0);
            gl.Uniform1f(Loc("clockTime"), SceneTime);
            int flow = Loc("flow");
            gl.Uniform1f(flow, 0);
            if (sky.X > 0 && SkyState?.Sky is { } volume)
            {
                if (particleBuffer == 0)
                    particleBuffer = gl.GenBuffer();
                gl.BindBuffer(ArrayBuffer, particleBuffer);
                for (int i = 0; i < 7; i++)
                    gl.VertexAttribPointer(i, i == 2 ? 2 : 3, 0x1406, 0, 40, i == 2 ? 24 : 0);
                gl.ActiveTexture(0x84C2);
                gl.BindTexture(Texture2D, Upload(gl, SkyState?.CloudSheet));
                gl.ActiveTexture(0x84C3);
                gl.BindTexture(Texture2D, Upload(gl, SkyState?.CloudBand));
                gl.ActiveTexture(0x84C0);
                gl.BindTexture(Texture2D, Upload(gl, volume));
                ScreenPass(gl, 5);
                gl.Enable(0x0B71);
                gl.DepthMask(1);
                gl.UniformMatrix4fv(Loc("projection"), 1, false, &projection);
            }
            if (GridPlane != 0)
            {
                var plane = GridMatrix(model, projection);
                gl.UniformMatrix4fv(Loc("projection"), 1, false, &plane);
                gl.Uniform1f(Loc("particles"), -1);
                if (particleBuffer == 0)
                    particleBuffer = gl.GenBuffer();
                gl.BindBuffer(ArrayBuffer, particleBuffer);
                fixed (float* v = Guide)
                    gl.BufferData(ArrayBuffer, Guide.Length * 4, (nint)v, 0x88E0);
                for (int i = 0; i < 7; i++)
                    gl.VertexAttribPointer(i, i == 2 ? 2 : 3, 0x1406, 0, 40, i == 2 ? 24 : 0);
                gl.DepthMask(0);
                gl.Enable(0x0BE2);
                var setBlend = (delegate* unmanaged[Stdcall]<int, int, void>)gl.GetProcAddress("glBlendFunc");
                setBlend(0x0302, 0x0303);
                gl.DrawArrays(4, 0, 6);
                gl.Disable(0x0BE2);
                gl.DepthMask(1);
                gl.UniformMatrix4fv(Loc("projection"), 1, false, &projection);
            }
            gl.Uniform1f(Loc("particles"), 0);
            var ordering = rotation;
            bool blending = false;
            var solid = draws
                .Index()
                .Where(entry => !entry.Item.Blend || entry.Item.Surface?.SolidPass == true)
                .Select(entry => (entry.Index, 0, entry.Item.Count, false));
            const int elementArrayBuffer = 0x8893;
            bool changedOrder = transparency.Update(
                draws
                    .Index()
                    .Where(entry => entry.Item.Blend)
                    .Select(entry =>
                        (entry.Index, entry.Item.Ranges, entry.Item.Batch.World(SceneTime) * ordering)
                    )
            );
            if (transparency.Indices.Length > 0)
            {
                bool upload = changedOrder || transparentIndices == 0;
                if (transparentIndices == 0)
                    transparentIndices = gl.GenBuffer();
                gl.BindBuffer(elementArrayBuffer, transparentIndices);
                if (upload)
                {
                    fixed (int* indices = transparency.Indices)
                        gl.BufferData(
                            elementArrayBuffer,
                            transparency.Indices.Length * sizeof(int),
                            (nint)indices,
                            0x88E0
                        );
                }
            }
            var drawIndexed = (delegate* unmanaged[Stdcall]<int, int, int, nint, void>)
                gl.GetProcAddress("glDrawElements");
            var transparent = transparency.Draws.Select(range =>
                (range.Batch, range.First, range.Count, true)
            );
            foreach (var (batchIndex, firstVertex, vertexCount, blendPass) in solid.Concat(transparent))
            {
                var d = draws[batchIndex] with { Blend = blendPass };
                if (HiddenMaterial != null && d.Material == HiddenMaterial)
                    continue;
                if (d.Blend && !blending)
                {
                    if (sky.X > 0 && draws.Any(x => x.Surface?.Flowing == true))
                        CopyScene(gl, w, h);
                    var blend = (delegate* unmanaged[Stdcall]<int, int, void>)
                        gl.GetProcAddress("glBlendFunc");
                    if (blend != null)
                    {
                        blend(0x0302, 0x0303);
                        gl.Enable(0x0BE2);
                        gl.DepthMask(0);
                        blending = true;
                    }
                }
                if (!d.Batch.Visible(SkyState))
                    continue;
                var tint = d.Batch.Cast?.Tint ?? Vector4.One;

                gl.Uniform1f(Loc("actorRed"), tint.X);
                gl.Uniform1f(Loc("actorGreen"), tint.Y);
                gl.Uniform1f(Loc("actorBlue"), tint.Z);
                gl.Uniform1f(flow, WorldMotion(d.Batch.Surface).W);
                if (d.Surface?.Flowing == true)
                {
                    var parameters = WaterData(d.Surface.Water!);
                    gl.UniformMatrix4fv(Loc("waterData"), 1, false, &parameters);
                    gl.Uniform1f(Loc("hasWaves"), d.Surface.Waves == null ? 0 : 1);
                    gl.Uniform1f(Loc("hasFoam"), d.Surface.Whitecaps == null ? 0 : 1);
                    gl.ActiveTexture(0x84C2);
                    gl.BindTexture(Texture2D, Upload(gl, d.Surface.Waves));
                    gl.ActiveTexture(0x84C3);
                    gl.BindTexture(Texture2D, Upload(gl, d.Surface.Whitecaps));
                    gl.ActiveTexture(0x84C4);
                    gl.BindTexture(Texture2D, screenTexture);
                }
                if (Lens != null || model.MovingInstances > 0)
                {
                    var placed = d.Batch.World(SceneTime) * projection;
                    var facing = d.Batch.Facing(SceneTime) * rotation;
                    gl.UniformMatrix4fv(Loc("projection"), 1, false, &placed);
                    gl.UniformMatrix4fv(Loc("rotation"), 1, false, &facing);
                    gl.Uniform1f(Loc("landscape"), d.Batch.Cast == null && model.IsTerrain ? 1 : 0);
                }
                gl.Uniform1f(
                    Loc("actorVisibility"),
                    d.Batch.Cast?.Opacity ?? (d.Target ? 1 : ActorVisibility)
                );
                gl.Uniform1f(
                    Loc("hasSpec"),
                    d.Spec0 == 0 ? 0
                        : d.Surface?.AmbientOcclusion != null ? 2
                        : 1
                );
                gl.ActiveTexture(0x84C6);
                gl.BindTexture(Texture2D, d.Spec0);
                gl.ActiveTexture(0x84C7);
                gl.BindTexture(Texture2D, d.Surface?.Flowing == true ? Upload(gl, SkyState?.Sky) : d.Spec1);
                gl.Uniform1f(alpha, blending ? 1 : 0);
                gl.ActiveTexture(0x84C1);
                gl.BindTexture(Texture2D, d.Detail);
                gl.Uniform1f(normal, Details && d.Detail != 0 ? 1 : 0);
                gl.ActiveTexture(0x84C0);
                gl.BindTexture(Texture2D, d.Texture);
                gl.Uniform1f(use, d.Texture == 0 ? 0 : 1);
                gl.BindBuffer(ArrayBuffer, d.Buffer);
                gl.Uniform1f(hairCut, d.HairCut);
                var material = d.Surface;
                int stride = d.Batch.Stride * sizeof(float);
                gl.Uniform1f(terrainFlag, material?.Terrain == null ? 0 : 1);
                gl.Uniform1f(tileCount, material?.Tiles.Length ?? 0);
                gl.Uniform1f(alphaLimit, material?.DepthCutoff ?? .46f);
                gl.Uniform1f(unlit, material?.Unlit == true ? 1 : 0);
                for (int j = 0; j < d.Layers.Length; j++)
                {
                    gl.ActiveTexture(0x84C2 + j);
                    gl.BindTexture(Texture2D, d.Layers[j]);
                    if (j > 0 && material?.Tiles.Length >= j)
                    {
                        var tileScale = material.Tiles[j - 1].Scale;
                        gl.Uniform1f(Loc("tx" + (j - 1)), tileScale.X);
                        gl.Uniform1f(Loc("ty" + (j - 1)), tileScale.Y);
                    }
                }
                if (d.Layers.Length > 0)
                    gl.ActiveTexture(0x84C0);
                gl.VertexAttribPointer(0, 3, 0x1406, 0, stride, 0);
                gl.VertexAttribPointer(1, 3, 0x1406, 0, stride, 12);
                gl.VertexAttribPointer(2, 2, 0x1406, 0, stride, 24);
                gl.VertexAttribPointer(3, d.Batch.HasSkyOcclusion ? 3 : 2, 0x1406, 0, stride, 32);
                gl.VertexAttribPointer(6, 3, 0x1406, 0, stride, material?.Waving == true ? stride - 12 : 0);
                gl.VertexAttribPointer(
                    4,
                    2,
                    0x1406,
                    0,
                    stride,
                    material?.ExtraUV == true
                        ? d.Batch.HasSkyOcclusion
                            ? 44
                            : 40
                        : 0
                );
                gl.VertexAttribPointer(
                    5,
                    4,
                    0x1406,
                    0,
                    stride,
                    material?.ExtraUV == true
                        ? d.Batch.HasSkyOcclusion
                            ? 52
                            : 48
                        : 0
                );
                if (blendPass)
                    drawIndexed(4, vertexCount, 0x1405, firstVertex * sizeof(int));
                else
                    gl.DrawArrays(4, firstVertex, vertexCount);
            }
            gl.BindBuffer(elementArrayBuffer, 0);
            BeginParticleFrame();
            ParticleVertices = 0;
            gl.Uniform1f(flow, 0);
            if (Lens != null || model.MovingInstances > 0)
            {
                gl.UniformMatrix4fv(Loc("projection"), 1, false, &projection);
                gl.UniformMatrix4fv(Loc("rotation"), 1, false, &rotation);
                gl.Uniform1f(Loc("actorVisibility"), 1);
            }
            foreach (var (fx, time, placement, actor, layerIndex) in ActiveEffects(loadedFx))
            {
                BuildParticles(fx, time, rotation, placement, actor, layerIndex);
                ParticleVertices += fx.Used / 10;
                if (particleBuffer == 0)
                    particleBuffer = gl.GenBuffer();
                gl.BindBuffer(ArrayBuffer, particleBuffer);

                gl.VertexAttribPointer(0, 3, 0x1406, 0, 40, 0);
                gl.VertexAttribPointer(1, 3, 0x1406, 0, 40, 12);
                gl.VertexAttribPointer(2, 2, 0x1406, 0, 40, 24);
                gl.VertexAttribPointer(3, 2, 0x1406, 0, 40, 32);
                gl.VertexAttribPointer(4, 2, 0x1406, 0, 40, 0);
                gl.VertexAttribPointer(5, 4, 0x1406, 0, 40, 0);
                gl.VertexAttribPointer(6, 3, 0x1406, 0, 40, 0);
                gl.Uniform1f(Loc("invWidth"), 1f / w);
                gl.Uniform1f(Loc("invHeight"), 1f / h);
                if (fx.ReferenceGrid && model == fx.Stage)
                {
                    ScreenPass(gl, 4);
                    gl.UniformMatrix4fv(Loc("projection"), 1, false, &projection);
                }
                if (fx.Draws.Any(d => d.Screen))
                    CopyScene(gl, w, h);
                if (fx.Used > 0)
                    fixed (float* v = fx.Stream)
                        gl.BufferData(ArrayBuffer, fx.Used * 4, (nint)v, 0x88E0);
                int pass = Loc("particles"),
                    warp = Loc("warp"),
                    premul = Loc("premultiply");
                gl.ActiveTexture(0x84C0);
                gl.Enable(0x0BE2);
                var blend = (delegate* unmanaged[Stdcall]<int, int, void>)gl.GetProcAddress("glBlendFunc");
                var equation = (delegate* unmanaged[Stdcall]<int, void>)gl.GetProcAddress("glBlendEquation");
                foreach (var d in fx.Draws)
                {
                    if (d.Depth)
                        gl.Enable(0x0B71);
                    else
                        gl.Disable(0x0B71);
                    gl.DepthMask(d.Write ? 1 : 0);
                    gl.Uniform1f(pass, d.Screen ? 2 : 1);
                    gl.Uniform1f(premul, d.Premultiply ? 1 : 0);
                    gl.Uniform1f(Loc("distortPrimary"), d.DistortPrimary ? 1 : 0);
                    gl.Uniform1f(Loc("distortSecondary"), d.DistortSecondary ? 1 : 0);
                    gl.Uniform1f(Loc("distortionAddress"), d.DistortionAddress);
                    gl.Uniform1f(Loc("tx0"), d.WrapU + 4 * d.WrapV);
                    gl.Uniform1f(Loc("ty0"), d.SecondU + 4 * d.SecondV);
                    gl.Uniform1f(Loc("crossU"), d.Cross.X);
                    gl.Uniform1f(Loc("crossV"), d.Cross.Y);
                    gl.Uniform1f(Loc("ignoreRgb"), d.IgnoreRgb ? 1 : 0);
                    gl.Uniform1f(Loc("ignoreAlpha"), d.IgnoreAlpha ? 1 : 0);
                    gl.Uniform1f(Loc("warpCrossU"), d.WarpCross.X);
                    gl.Uniform1f(Loc("warpCrossV"), d.WarpCross.Y);
                    gl.Uniform1f(Loc("tx1"), d.Ratio.X);
                    gl.Uniform1f(Loc("ty1"), d.Ratio.Y);
                    gl.Uniform1f(Loc("tx2"), d.Bias.X);
                    gl.Uniform1f(Loc("ty2"), d.Bias.Y);
                    gl.Uniform1f(tileCount, d.Second == null ? 0 : d.Combine + 1);
                    gl.Uniform1f(terrainFlag, d.AlphaMode);
                    var third = ParticleLayer(d.Third);
                    var fourth = ParticleLayer(d.Fourth);
                    gl.UniformMatrix4fv(Loc("thirdLayer"), 1, false, &third);
                    gl.UniformMatrix4fv(Loc("fourthLayer"), 1, false, &fourth);
                    gl.Uniform1f(Loc("paletteMode"), d.Palette == null ? 0 : 1 + d.PaletteBorder);
                    gl.Uniform1f(Loc("paletteOffset"), d.PaletteOffset);
                    if (d.Third is { } thirdSlot)
                    {
                        gl.ActiveTexture(0x84C3);
                        gl.BindTexture(Texture2D, Upload(gl, thirdSlot.Texture));
                    }
                    if (d.Fourth is { } fourthSlot)
                    {
                        gl.ActiveTexture(0x84C4);
                        gl.BindTexture(Texture2D, Upload(gl, fourthSlot.Texture));
                    }
                    if (d.Palette != null)
                    {
                        gl.ActiveTexture(0x84C5);
                        gl.BindTexture(Texture2D, Upload(gl, d.Palette));
                    }
                    gl.ActiveTexture(0x84C2);
                    gl.BindTexture(Texture2D, Upload(gl, d.Second));
                    gl.Uniform1f(warp, d.Distortion == null ? 0 : d.Power);
                    gl.Uniform1f(Loc("warpX"), d.WarpRatio.X);
                    gl.Uniform1f(Loc("warpY"), d.WarpRatio.Y);
                    gl.Uniform1f(Loc("warpU"), d.WarpBias.X);
                    gl.Uniform1f(Loc("warpV"), d.WarpBias.Y);
                    gl.ActiveTexture(0x84C1);
                    gl.BindTexture(Texture2D, Upload(gl, d.Distortion));
                    gl.ActiveTexture(0x84C0);
                    gl.BindTexture(Texture2D, d.Screen ? screenTexture : Upload(gl, d.Texture));
                    if (!d.Screen)
                    {
                        gl.TexParameteri(Texture2D, 0x2802, d.WrapU == 0 ? 0x2901 : 0x812F);
                        gl.TexParameteri(Texture2D, 0x2803, d.WrapV == 0 ? 0x2901 : 0x812F);
                    }
                    if (blend != null)
                    {
                        if (equation != null)
                            equation(
                                d.Blend switch
                                {
                                    AvfxBlendMode.Subtract => 0x800B,
                                    AvfxBlendMode.Minimum => 0x8007,
                                    AvfxBlendMode.Maximum => 0x8008,
                                    _ => 0x8006,
                                }
                            );
                        var (sourceFactor, destinationFactor) = d.Blend switch
                        {
                            AvfxBlendMode.Opaque => (1, 0),
                            AvfxBlendMode.Multiply => (0x306, 0x303),
                            AvfxBlendMode.Screen => (1, 0x301),
                            AvfxBlendMode.Reverse => (0x307, 0x303),
                            AvfxBlendMode.Add or AvfxBlendMode.Subtract => (0x302, 1),
                            AvfxBlendMode.Minimum or AvfxBlendMode.Maximum => (1, 1),
                            _ => (0x302, 0x303),
                        };
                        blend(sourceFactor, destinationFactor);
                    }
                    gl.DrawArrays(4, d.First, d.Count);
                }
                if (equation != null)
                    equation(0x8006);
                if (fx.HasFilters)
                {
                    var (blur, split) = fx.FilterAt(time);
                    CopyScene(gl, w, h);
                    gl.Uniform1f(Loc("blur"), blur);
                    gl.Uniform1f(Loc("split"), split);
                    ScreenPass(gl, 3);
                }
                gl.Enable(0x0B71);
            }
            gl.DepthMask(1);
            gl.Disable(0x0BE2);
            if (capture != null)
            {
                var pixels = new byte[checked(w * h * 4)];
                fixed (byte* b = pixels)
                    gl.ReadPixels(0, 0, w, h, Rgba, 0x1401, (nint)b);
                var result = new byte[pixels.Length];
                for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    int src = ((h - 1 - y) * w + x) * 4,
                        dst = (y * w + x) * 4;
                    result[dst] = pixels[src + 2];
                    result[dst + 1] = pixels[src + 1];
                    result[dst + 2] = pixels[src];
                    result[dst + 3] = 255;
                }
                capture.TrySetResult(new(w, h, result));
                capture = null;
            }
        }
        catch (Exception ex)
        {
            Fail(ex);
        }
    }
}
