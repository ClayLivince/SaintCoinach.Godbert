using Godbert.Workspace;

namespace Godbert.Diagnostics;

sealed partial class Checks
{
    void CheckPbd()
    {
        using var s = new Session(root, Environment.GetCommandLineArgs().Last(), Language.ChineseSimplified);
        var maker = new CharacterBuilder(s.GameData);
        var pap = s
            .Packs.GetFile("chara/human/c0101/animation/a0001/bt_common/normal/item_end.pap")
            .GetData();
        int tested = 0;
        var chest = maker.Wardrobe(token)[Xiv.EquipmentSlot.Body].First(item => item.Id == 3222);
        int inherited = 0;
        foreach (var origin in maker.Origins().Where(x => x.Tribe % 2 == 1 || x.Tribe == 2))
        {
            var c = new CharacterPreset
            {
                Race = origin.Race,
                Gender = origin.Gender,
                Tribe = origin.Tribe,
            };
            c = c with { Face = maker.Features(c, 5).First(), Hair = 0, Tail = 0 };
            var actor = maker.Resolve(c, token);
            void CheckSeams(Scene scene, string stage)
            {
                var surfaces = scene.Parts.Where(p => p.Surface?.Shader == "skin.shpk").ToArray();
                var face = surfaces.First(p => p.Surface!.Path.Contains("/face/"));
                var parts = surfaces.Where(p => p.Surface!.Path.Contains("/body/")).ToArray();
                Require(parts.Length >= 4, $"{c.Body} missing skin mesh");
                static float Gap(MeshData a, MeshData b)
                {
                    float min = float.MaxValue;
                    foreach (var p in a.Positions)
                    foreach (var q in b.Positions)
                    {
                        float dx = p.X - q.X;
                        if (dx * dx < min)
                            min = Math.Min(min, System.Numerics.Vector3.DistanceSquared(p, q));
                        if (min < 1e-9f)
                            return 0;
                    }
                    return MathF.Sqrt(min);
                }
                float neck = Gap(face, parts[0]),
                    wrist = Gap(parts[0], parts[1]),
                    ankle = Gap(parts[^2], parts[^1]);
                Log($"{c.Body} {stage} neck {neck:F5} wrist {wrist:F5} ankle {ankle:F5}");
                Require(
                    Math.Max(neck, Math.Max(wrist, ankle)) < .002f,
                    $"Separated meshes on {c.Body} {stage}"
                );
            }
            CheckSeams(actor.Preview(s.Packs, token), "rest");
            var motion = Motion.Preview(s.Packs, pap, 0, actor.Skeleton, actor.Paths, token, false, actor);
            motion.Sample(motion.Duration * .45f);
            CheckSeams(motion.Scene, "motion");
            CharacterBuilder.Equip(c, Xiv.EquipmentSlot.Body, chest);
            var equipped = maker.Resolve(c, token);
            var part = equipped.Parts.Single(p => p.Slot == Xiv.EquipmentSlot.Body);
            if (part.SourceBody != equipped.Body)
                inherited++;
            var dressed = equipped.Preview(s.Packs, token);
            var clothing = dressed.Parts.Where(p => p.ModelPath == part.Path).ToArray();
            Require(
                clothing.Length > 0
                    && clothing.All(p => p.Positions.All(pos => float.IsFinite(pos.LengthSquared()))),
                "invalid fitted garment"
            );
            foreach (var mesh in clothing)
            {
                if (mesh.ShaderAttributes is not { } stream)
                    continue;
                for (int vertex = 0; vertex < mesh.Normals.Length; vertex++)
                {
                    var frame = TangentFrame.Read(stream, vertex);
                    Require(
                        Math.Abs(System.Numerics.Vector3.Dot(frame.Binormal, mesh.Normals[vertex])) < .02f,
                        "fitted binormal"
                    );
                }
            }
            Log(
                $"Garment {equipped.Body} from {part.SourceBody} {part.Path} {string.Join(" ", clothing.Select(mesh => mesh.Surface?.Shader + "/" + mesh.Surface?.Native?.Inputs.Length).Distinct())}"
            );
            tested++;
        }
        Log($"Inherited {inherited}/{tested}");
        Require(tested == 18 && inherited > 0, "Body count");
        Log("DONE");
    }
}
