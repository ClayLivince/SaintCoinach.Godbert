using System.Numerics;
using Godbert.Controls;
using Godbert.Studio.Rendering;
using Godbert.Studio.Viewport;
using Godbert.Workspace;

namespace Godbert.Diagnostics;

sealed partial class Checks
{
    async Task CheckMaterialBindings()
    {
        using var game = new Session(
            root,
            Environment.GetCommandLineArgs().Last(),
            Language.ChineseSimplified
        );
        var animations = await game.MonsterAnimations();
        var idle = animations[1].First(clip => clip.Clip.Name == "cbnm_id0");
        var bytes = idle.File.GetData();
        var file = (SaintCoinach.Graphics.ModelFile)
            game.Packs.GetFile("chara/monster/m0001/obj/body/b0001/model/m0001b0001.mdl");
        var model = Scene.FromModel(file, token);
        var references = AssetInspector.DescribeModel(file.GetModelDefinition(), model).RelatedFiles;
        Require(
            references.Any(path => path.EndsWith(".mtrl")) && references.Any(path => path.EndsWith(".tex")),
            "Missing material or texture links"
        );
        Log($"Model Meta {references.Length} related files");
        var motion = Motion.Preview(
            game.Packs,
            bytes,
            idle.Clip.Index,
            Motion.Defaults(bytes).Skeleton,
            file.Path,
            token,
            false
        );
        motion.Sample(0);
        Require(
            model.Parts.Any(part => part.Surface?.Reflectance?.Bgra.Any(channel => channel != 0) == true),
            "Empty reflectance texture"
        );
        var baseline = MaterialReportRows.Create(model, _ => "").ToArray();
        var animated = MaterialReportRows.Create(motion.Scene, _ => "").ToArray();
        File.WriteAllLines(Path.Combine(scratch, "static.tsv"), baseline);
        File.WriteAllLines(Path.Combine(scratch, "animated.tsv"), animated);
        var differences = baseline
            .Except(animated)
            .Select(line => "- " + line)
            .Concat(animated.Except(baseline).Select(line => "+ " + line))
            .ToArray();
        foreach (var row in differences.Take(8))
            Log(row);
        Log(
            $"m0001 static {baseline.Length - 1}, animated {animated.Length - 1}, slot differences {differences.Length}"
        );
        Require(
            model.Parts.Any(part =>
                part.Surface?.BindingInfo?.Slots.Any(slot => slot.ResolvedPath != null) == true
            ),
            "Missing texture bindings"
        );
        Require(baseline.All(line => line.Split('\t').Length == 20), "Material TSV width");
        Require(baseline.SequenceEqual(animated), "Static and animated material binding mismatch");
        motion.Sample(.4f);
        foreach (var mesh in motion.Scene.Parts.Where(mesh => mesh.ShaderAttributes != null))
            for (int vertex = 0; vertex < mesh.Positions.Length; vertex++)
            {
                var frame = TangentFrame.Read(mesh.ShaderAttributes!, vertex);
                Require(
                    Math.Abs(Vector3.Dot(frame.Binormal, mesh.Normals[vertex])) < .012f
                        && Math.Abs(Vector3.Dot(frame.Tangent, mesh.Normals[vertex])) < .012f,
                    "Skinned tangent plane"
                );
            }
        foreach (var (sample, scene) in new[] { ("static", model), ("animated", motion.Scene) })
        {
            string path = Path.Combine(scratch, sample + ".glb");
            scene.ExportGlb(
                path,
                (pixels, stream) =>
                {
                    using var image = pixels.Bitmap();
                    image.Save(stream, new PngBitmapEncoderOptions());
                },
                token
            );
            CheckGlb(path, scene);
        }
        Log("DONE");
    }

    void CheckGlb(string path, Scene scene)
    {
        var bytes = File.ReadAllBytes(path);
        int length = BitConverter.ToInt32(bytes, 12);
        using var document = System.Text.Json.JsonDocument.Parse(bytes.AsMemory(20, length));
        var root = document.RootElement;
        int binary = 28 + length;
        int Offset(int accessor)
        {
            var view = root.GetProperty("accessors")[accessor].GetProperty("bufferView").GetInt32();
            return binary + root.GetProperty("bufferViews")[view].GetProperty("byteOffset").GetInt32();
        }
        var skin = root.GetProperty("skins")[0];
        var nodes = root.GetProperty("nodes");
        var joints = skin.GetProperty("joints");
        var matrices = new Matrix4x4[nodes.GetArrayLength()];
        void Visit(int index, Matrix4x4 parent)
        {
            var node = nodes[index];
            float[] ReadValues(string key) =>
                node.GetProperty(key).EnumerateArray().Select(value => value.GetSingle()).ToArray();
            if (node.TryGetProperty("translation", out _))
            {
                var rotation = ReadValues("rotation");
                var local =
                    Matrix4x4.CreateScale(new Vector3(ReadValues("scale")))
                    * Matrix4x4.CreateFromQuaternion(new(rotation[0], rotation[1], rotation[2], rotation[3]))
                    * Matrix4x4.CreateTranslation(new Vector3(ReadValues("translation")));
                parent = local * parent;
            }
            matrices[index] = parent;
            if (node.TryGetProperty("children", out var children))
                foreach (var child in children.EnumerateArray())
                    Visit(child.GetInt32(), parent);
        }
        Visit(skin.GetProperty("skeleton").GetInt32(), Matrix4x4.Identity);
        int inverse = Offset(skin.GetProperty("inverseBindMatrices").GetInt32());
        var transforms = joints
            .EnumerateArray()
            .Select(
                (node, index) =>
                    System.Runtime.InteropServices.MemoryMarshal.Read<Matrix4x4>(
                        bytes.AsSpan(inverse + index * 64)
                    ) * matrices[node.GetInt32()]
            )
            .ToArray();
        int count = 0;
        float error = 0;
        int extraUvSets = 0,
            secondWeights = 0;
        foreach (var primitive in root.GetProperty("meshes")[0].GetProperty("primitives").EnumerateArray())
        {
            var attributes = primitive.GetProperty("attributes");
            int position = Offset(attributes.GetProperty("POSITION").GetInt32());
            var part = scene.Parts[count++];
            if (attributes.TryGetProperty("WEIGHTS_1", out _))
                secondWeights++;
            for (int channel = 1; attributes.TryGetProperty($"TEXCOORD_{channel}", out var uv); channel++)
            {
                int offset = Offset(uv.GetInt32());
                extraUvSets++;
                for (int vertex = 0; vertex < part.Positions.Length; vertex++)
                {
                    var value = System.Runtime.InteropServices.MemoryMarshal.Read<Vector2>(
                        bytes.AsSpan(offset + vertex * 8)
                    );
                    Require(float.IsFinite(value.X) && float.IsFinite(value.Y), "Invalid GLB UV");
                    if (channel == 1 && part.SecondaryUV != null)
                        Require(value == part.SecondaryUV[vertex], "Secondary UV changed");
                }
            }
            for (int vertex = 0; vertex < part.Positions.Length; vertex++)
            {
                var source = System.Runtime.InteropServices.MemoryMarshal.Read<Vector3>(
                    bytes.AsSpan(position + vertex * 12)
                );
                Vector3 result = default;
                float total = 0;
                for (
                    int set = 0;
                    set < 2 && attributes.TryGetProperty($"JOINTS_{set}", out var indices);
                    set++
                )
                {
                    int start = Offset(indices.GetInt32()) + vertex * 8;
                    int weights = Offset(attributes.GetProperty($"WEIGHTS_{set}").GetInt32()) + vertex * 16;
                    for (int slot = 0; slot < 4; slot++)
                    {
                        float weight = BitConverter.ToSingle(bytes, weights + slot * 4);
                        int joint = BitConverter.ToUInt16(bytes, start + slot * 2);
                        total += weight;
                        result += Vector3.Transform(source, transforms[joint]) * weight;
                    }
                }
                Require(Math.Abs(total - 1) < .0001f, "GLB vertex weights");
                error = Math.Max(error, Vector3.Distance(result, part.Positions[vertex]));
            }
        }
        Log(
            $"GLB {Path.GetFileName(path)} {transforms.Length} joints, {count} primitives, {extraUvSets} extra UV sets, {secondWeights} second weight sets, pose error {error}"
        );
        Require(count == scene.Parts.Count && error < .001f, "GLB skin round trip");
    }

    void CheckTransparentOrder()
    {
        var material = new StudioMaterial("test", "test", new Pixels(1, 1, [0, 0, 0, 128]), null, true);
        var vertices = new float[60];
        for (int vertex = 0; vertex < 6; vertex++)
            vertices[vertex * 10 + 2] = vertex < 3 ? 1 : -1;
        var ranges = new GpuBatch(vertices, material).BlendRanges();
        for (int angle = 0; angle < 360; angle++)
        {
            var rotation = Matrix4x4.CreateRotationY(angle * MathF.PI / 180);
            var sorted = TransparentRange
                .Ordered([(0, ranges, rotation), (1, [new TransparentRange(0, 3, Vector3.Zero)], rotation)])
                .ToArray();
            if (Math.Abs(rotation.M33) < 1e-5f)
                continue;
            Require(
                sorted.Length == 3 && sorted[1].Batch == 1 && sorted[0].First == (rotation.M33 > 0 ? 3 : 0),
                "Interleaved glass order"
            );
        }
        Log("Interleaved glass order OK");
    }

    void CompareFrame(Pixels original, Pixels reversed, string name)
    {
        Require(original.Width == reversed.Width && original.Height == reversed.Height, "Frame dimensions");
        var heatmap = new byte[original.Bgra.Length];
        int changed = 0;
        for (int offset = 0; offset < heatmap.Length; offset += 4)
        {
            int maximum = 0;
            for (int channel = 0; channel < 3; channel++)
            {
                int delta = Math.Abs(original.Bgra[offset + channel] - reversed.Bgra[offset + channel]);
                if (delta > 12)
                    changed++;
                maximum = Math.Max(maximum, delta);
            }
            heatmap[offset + 2] = (byte)Math.Min(255, maximum * 4);
            heatmap[offset + 3] = 255;
        }
        Pictures.SavePng(
            new Pixels(original.Width, original.Height, heatmap),
            Path.Combine(scratch, name + "-delta.png")
        );
        Log($"{name} reversed RGB channel changes {changed}");
        Require(changed < original.Bgra.Length / 300, "Back faces overwrite front faces");
    }
}
