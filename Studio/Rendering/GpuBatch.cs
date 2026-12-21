using System.Numerics;

namespace Godbert.Studio.Rendering;

sealed class CastPose(CutsceneParticipant participant, Motion? motion, int firstBatch)
{
    public uint ActorId => participant.Id;
    public Motion? Animation => motion;
    public int FirstBatch => firstBatch;
    public Matrix4x4 World = Matrix4x4.Identity;
    public Matrix4x4 Rotation = Matrix4x4.Identity;
    public float Opacity = 1;
    public Vector4 Tint { get; private set; } = Vector4.One;
    public bool WeaponVisible { get; private set; } = true;

    public void Sample(CutsceneSequence sequence, float frame)
    {
        var actor = sequence.ActorAt(participant, frame);
        World = actor.World;
        Rotation = World;
        Rotation.Translation = Vector3.Zero;
        Opacity = actor.Opacity;
        Tint = actor.Tint;
        WeaponVisible = actor.WeaponVisible;
        if (Opacity > 0)
            motion?.SampleCutscene(frame);
    }
}

// Group by material so an untextured territory needs only a few draw calls.
sealed record GpuBatch(float[] Vertices, StudioMaterial? Surface)
{
    public uint[]? ShaderAttributes { get; init; }
    public SaintCoinach.Inspection.ObjectBehaviour? Behaviour { get; init; }

    public bool Visible(Atmosphere? sky) =>
        !HiddenByCast && (sky == null || Behaviour?.IsVisible(sky.WeatherId, sky.DaySeconds) != false);

    public bool HasSkyOcclusion { get; init; }
    public float[]? WaterVertices { get; init; }
    public ResidentActor? Resident { get; init; }
    public CastPose? Cast { get; init; }
    public SceneTransform? Movement { get; init; }

    public Matrix4x4 World(float seconds) => Cast?.World ?? Movement?.Delta(seconds) ?? Matrix4x4.Identity;

    public Matrix4x4 Facing(float seconds)
    {
        if (Cast != null)
            return Cast.Rotation;
        var rotation = World(seconds);
        rotation.Translation = Vector3.Zero;
        return rotation;
    }

    public bool IsTarget { get; init; }
    public bool IsWeapon { get; init; }
    public bool HiddenByCast => Cast is { Opacity: <= 0 } || (IsWeapon && Cast is { WeaponVisible: false });
    public int Stride => VertexStride(Surface, HasSkyOcclusion);

    private static int VertexStride(StudioMaterial? surface, bool occlusion) =>
        (surface?.ExtraUV == true ? 16 : 10) + (occlusion ? 1 : 0) + (surface?.Waving == true ? 3 : 0);

    public int VertexCount => Vertices.Length / Stride;

    public TransparentRange[] BlendRanges()
    {
        if (Surface?.Blend != true || VertexCount == 0)
            return [];
        // Store one centroid per triangle. The renderer sorts an index stream, leaving
        // the original vertex buffers intact for depth and native shader passes.
        const int rangeSize = 3;
        var ranges = new TransparentRange[(VertexCount + rangeSize - 1) / rangeSize];
        for (int index = 0; index < ranges.Length; index++)
        {
            int first = index * rangeSize;
            int count = Math.Min(rangeSize, VertexCount - first);
            var sum = Vector3.Zero;
            for (int vertex = first; vertex < first + count; vertex++)
            {
                int offset = vertex * Stride;
                sum += new Vector3(Vertices[offset], Vertices[offset + 1], Vertices[offset + 2]);
            }
            ranges[index] = new(first, count, sum / count);
        }
        return ranges;
    }

    public static GpuBatch[] Prepare(Scene scene, CancellationToken ct) => Prepare(scene.Parts, ct);

    // Both background SHPK families address six float4 rows per instance.
    public const int InstanceLimit = 32;
    public Matrix4x4[]? Instances { get; init; }
    public MeshData[]? InstanceMeshes { get; init; }
    public int Copies => Instances?.Length ?? 1;

    public IEnumerable<GpuBatch> Expand() =>
        InstanceMeshes is { } meshes ? Pack(meshes, CancellationToken.None) : [this];

    private static bool CanInstance(MeshData mesh)
    {
        if (
            mesh.StaticPlacement is not { } matrix
            || mesh.Movement != null
            || mesh.Resident != null
            || mesh.ModelPath == null
            || mesh.Surface
                is not { Blend: false, Shader: "bg.shpk" or "bgprop.shpk", Native.Vertex: { } vertex }
            || mesh.ShaderAttributes == null
            || mesh.Indices.Length is < 96 or > 196608
            || !vertex.Buffers.Any(b => b.Name == "g_InstancingData")
            || vertex.Buffers.Any(b => b.Name == "g_WorldViewMatrix")
        )
            return false;
        // Non-uniform scales require a separate inverse transpose for normals.
        if (
            !Matrix4x4.Decompose(matrix, out var size, out _, out _)
            || size.X <= 0
            || size.Y <= 0
            || size.Z <= 0
        )
            return false;
        return Math.Abs(size.X - size.Y) < 1e-5f
            && Math.Abs(size.X - size.Z) < 1e-5f
            && Matrix4x4.Invert(matrix, out _);
    }

    public static GpuBatch[] Prepare(IEnumerable<MeshData> parts, CancellationToken ct)
    {
        var ordinary = new List<MeshData>();
        var eligible = new List<MeshData>();
        foreach (var mesh in parts)
        {
            ct.ThrowIfCancellationRequested();
            if (CanInstance(mesh))
                eligible.Add(mesh);
            else
                ordinary.Add(mesh);
        }
        if (eligible.Count == 0)
            return Pack(ordinary, ct);
        var batches = new List<GpuBatch>();
        foreach (
            var group in eligible.GroupBy(mesh =>
                (
                    mesh.Surface,
                    mesh.ModelPath,
                    mesh.MeshIndex,
                    mesh.Variant,
                    mesh.Behaviour,
                    mesh.Indices.Length,
                    mesh.Positions.Length
                )
            )
        )
        foreach (var copies in group.Chunk(InstanceLimit))
        {
            ct.ThrowIfCancellationRequested();
            if (copies.Length < 4 || copies.Length * copies[0].Indices.Length < 1200)
            {
                ordinary.AddRange(copies);
                continue;
            }
            var first = copies[0];
            Matrix4x4.Invert(first.StaticPlacement!.Value, out var inverse);
            var poses = new Matrix4x4[copies.Length];
            poses[0] = Matrix4x4.Identity;
            for (int i = 1; i < copies.Length; i++)
                poses[i] = inverse * copies[i].StaticPlacement!.Value;
            var prototype = Pack([first], ct).Single();
            batches.Add(prototype with { Instances = poses, InstanceMeshes = copies });
        }
        batches.AddRange(Pack(ordinary, ct));
        return batches.ToArray();
    }

    private static GpuBatch[] Pack(IEnumerable<MeshData> parts, CancellationToken ct)
    {
        var result = new List<GpuBatch>();
        foreach (var actor in parts.GroupBy(p => p.Resident, ReferenceEqualityComparer.Instance))
        foreach (var moving in actor.GroupBy(p => p.Movement))
        foreach (var timed in moving.GroupBy(p => p.Behaviour))
        foreach (var group in timed.GroupBy(p => p.Surface))
        {
            bool occlusion = group.Any(part => part.SkyVisibility < 1);
            int stride = VertexStride(group.Key, occlusion);
            int remaining = group.Sum(p => p.Indices.Length);
            bool isWeapon = group.All(part => part.IsWeapon);
            float[] data = [];
            float[]? water = null;
            uint[]? attributes = null;
            bool client = group.Key?.Native?.Vertex != null && group.All(m => m.ShaderAttributes != null);
            int cursor = 0;
            foreach (var mesh in group)
            {
                ct.ThrowIfCancellationRequested();
                for (int i = 0; i < mesh.Indices.Length; i += 3)
                {
                    if (cursor == data.Length)
                    {
                        ct.ThrowIfCancellationRequested();
                        data = new float[Math.Min(remaining, 196608) * stride];
                        water =
                            group.Key?.WaterNormals == null
                                ? null
                                : new float[Math.Min(remaining, 196608) * 36];
                        attributes = client
                            ? new uint[Math.Min(remaining, 196608) * TangentFrame.AttributeStride]
                            : null;
                        result.Add(
                            new(data, group.Key)
                            {
                                Resident = (ResidentActor?)actor.Key,
                                Movement = moving.Key,
                                Behaviour = timed.Key,
                                HasSkyOcclusion = occlusion,
                                IsWeapon = isWeapon,
                                WaterVertices = water,
                                ShaderAttributes = attributes,
                            }
                        );
                        cursor = 0;
                    }
                    var a = mesh.Positions[mesh.Indices[i]];
                    var face = Vector3.Cross(
                        mesh.Positions[mesh.Indices[i + 1]] - a,
                        mesh.Positions[mesh.Indices[i + 2]] - a
                    );
                    face = face.LengthSquared() > 1e-18f ? Vector3.Normalize(face) : Vector3.UnitY;
                    for (int j = 0; j < 3; j++)
                    {
                        int k = mesh.Indices[i + j];
                        if (attributes != null)
                            Array.Copy(
                                mesh.ShaderAttributes!,
                                k * TangentFrame.AttributeStride,
                                attributes,
                                cursor / stride * TangentFrame.AttributeStride,
                                TangentFrame.AttributeStride
                            );
                        if (water != null && mesh.WaterVertices is { } stream)
                            Array.Copy(stream, k * 36, water, cursor / stride * 36, 36);
                        var p = mesh.Positions[k];
                        var n = mesh.Normals[k];
                        if (!(n.LengthSquared() > 0))
                            n = face;
                        data[cursor++] = p.X;
                        data[cursor++] = p.Y;
                        data[cursor++] = p.Z;
                        data[cursor++] = n.X;
                        data[cursor++] = n.Y;
                        data[cursor++] = n.Z;
                        var scale = group.Key?.PrimaryScale ?? Vector2.One;
                        data[cursor++] = mesh.UV[k].X * scale.X;
                        data[cursor++] = (1 - mesh.UV[k].Y) * scale.Y;
                        data[cursor++] = j == 0 ? 1 : 0;
                        data[cursor++] = j == 1 ? 1 : 0;
                        if (occlusion)
                            data[cursor++] = 1 - mesh.SkyVisibility;
                        if (group.Key?.ExtraUV == true)
                        {
                            var st = mesh.SecondaryUV![k];
                            var col = mesh.VertexColor![k];
                            var gain = group.Key.HairGain;

                            if (group.Key.Terrain is { } terrain)
                            {
                                st *= terrain.Scale;
                                gain = terrain.Gain;
                                col.X = col.Y = col.Z = 1;
                            }
                            data[cursor++] = st.X;
                            data[cursor++] = st.Y;
                            if (group.Key.VerticalFog != null)
                            {
                                data[cursor++] = col.X;
                                data[cursor++] = col.Y;
                                data[cursor++] = col.Z;
                            }
                            else
                            {
                                data[cursor++] = MathF.Sqrt(col.X) * gain.X;
                                data[cursor++] = MathF.Sqrt(col.Y) * gain.Y;
                                data[cursor++] = MathF.Sqrt(col.Z) * gain.Z;
                            }
                            data[cursor++] =
                                group.Key.Strands != null
                                    ? float.Lerp(col.W, 1, group.Key.VertexAlpha)
                                    : col.W;
                        }
                        if (group.Key?.Waving == true)
                        {
                            var weights = mesh.WindWeights?[k] ?? Vector3.Zero;
                            data[cursor++] = weights.X;
                            data[cursor++] = weights.Y;
                            data[cursor++] = weights.Z;
                        }
                    }
                    remaining -= 3;
                }
            }
        }
        return result.ToArray();
    }
}
