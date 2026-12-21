using Godbert.Controls;
using Godbert.Workspace;

namespace Godbert.Diagnostics;

sealed partial class Checks
{
    void CheckLook()
    {
        using var s = new Session(root, Environment.GetCommandLineArgs().Last(), Language.ChineseSimplified);
        var maker = new CharacterBuilder(s.GameData);
        var gear = maker.Wardrobe(token);
        var ns = maker.Residents(token);
        var rows = ns.Select(n => maker.Import(n)).ToArray();
        Log($"Human residents: {rows.Length}");
        Require(
            ns.Zip(rows)
                .All(x =>
                    x.First.Race == x.Second.Race && x.First.HasEquipment == (x.Second.Equipment.Count > 0)
                ),
            "Resident metadata"
        );
        Require(
            rows.All(c =>
                c.Race is > 0 and <= 8
                && (
                    c.Parameters["ModelChara"] == 0
                    || s.Tables.ModelChara.TryGetRow(c.Parameters["ModelChara"], out var m) && m.Type == 1
                )
            ),
            "Nonhuman"
        );
        if (!root.Contains("bench"))
        {
            var npc = maker.Import(ns.First(n => n.Id == 1000102), gear);
            Require(npc.Equipment[Xiv.EquipmentSlot.Body].Model == 0x60022, "NpcEquip override");
            Log("Outfit " + string.Join(" / ", npc.Equipment.Values));
        }
        int missing = 0,
            substituted = 0;
        foreach (var c in rows.DistinctBy(c => (maker.BodyFor(c), c.Face)))
        {
            var actor = maker.Resolve(c with { Equipment = [], Hair = 0, Tail = 0 }, token);
            if (!actor.Paths.Contains("/obj/face/"))
                missing++;
            if (actor.Warnings.Any(x => x.Contains("missing · previewing")))
            {
                substituted++;
                Log($"sub {c.Npc} {c.Body} {c.Face} {c.Parameters["BodyType"]}");
            }
        }
        Log($"Missing {missing}, substitutes {substituted}");
        Require(missing == 0, "No head");
        foreach (var npc in rows.Where(c => maker.BodyFor(c) != c.Body).DistinctBy(maker.BodyFor))
        {
            var actor = maker.Resolve(npc, token);
            var scene = actor.Preview(s.Packs, token);
            Log($"Special {npc.Npc} {actor.Body} {scene.Summary} " + string.Join(",", actor.Warnings));
        }
        var defaults = new CharacterPreset
        {
            Race = 4,
            Tribe = 7,
            Gender = 1,
        };
        var styled = defaults.Copy();
        var p = styled.Parameters;
        p["HairColor"] = 41;
        p["HairHighlight"] = 128;
        p["HairHighlightColor"] = 0;
        p["EyeColor"] = 88;
        p["EyeHeterochromia"] = 170;
        p["Mouth"] = 129;
        p["LipColor"] = 47;
        p["FacialFeature"] = 97;
        p["FacePaint"] = 3;
        p["FacePaintColor"] = 47;
        p["Height"] = 100;
        p["BustOrTone1"] = 100;
        p["EyeShape"] = 132;
        p["Nose"] = 4;
        var body = maker.Resolve(styled, token);
        Log(body.Paths);
        var a = body.Preview(s.Packs, token);
        var b = maker.Resolve(defaults, token).Preview(s.Packs, token);
        Log(string.Join(" ", a.Missing) + " " + string.Join(" ", body.Warnings));
        foreach (string key in new[] { "_hir_", "_iri_", "_fac_" })
        {
            var left = a.Parts.First(x => x.Surface?.Path.Contains(key) == true);
            var right = b.Parts.First(x => x.Surface?.Path.Contains(key) == true);
            Require(!left.Surface!.Color.Bgra.SequenceEqual(right.Surface!.Color.Bgra), key + " tint");
            Require(!left.Positions.SequenceEqual(right.Positions), key + " height");
            Log(key + " colors and height OK");
        }
        void Face(CharacterPreset c, string key)
        {
            var actor = maker.Resolve(c, token);
            var preview = (
                actor with
                {
                    Parts = actor.Parts.Where(x => x.Slot == null && !x.Path.Contains("/tail/")).ToArray(),
                }
            ).Preview(s.Packs, token);
            Log(key + " " + string.Join(" ", preview.Missing));
            Pictures.SavePng(
                preview.Render(new Camera(0, 0, 1.25f, 0, 0, false), 320, 320, token),
                Path.Combine(scratch, $"face-{key}.png")
            );
        }
        Face(styled, "style");
        Face(defaults, "basic");
        foreach (int id in new[] { 1000100, 1000102, 1000815 })
            if (ns.FirstOrDefault(n => n.Id == id) is { } entry)
                Face(maker.Import(entry), id.ToString());
        var shortTail = styled.Copy();
        shortTail.Parameters["BustOrTone1"] = 0;
        var t = maker.Resolve(shortTail, token).Preview(s.Packs, token);
        Require(
            !a
                .Parts.First(p => p.Surface?.Path.Contains("/tail/") == true)
                .Positions.SequenceEqual(
                    t.Parts.First(p => p.Surface?.Path.Contains("/tail/") == true).Positions
                ),
            "Tail length"
        );
        var plain = styled.Copy();
        plain.Parameters["HairHighlight"] = 0;
        var solo = maker.Resolve(plain, token).Preview(s.Packs, token);
        byte[] Hair(Scene s) =>
            s
                .Parts.First(p => p.Surface?.Shader == "hair.shpk" && p.Surface.Path.Contains("/hair/"))
                .Surface!.Color.Bgra;
        Require(!Hair(a).SequenceEqual(Hair(solo)), "Highlight");
        var bare = styled.Copy();
        bare.Parameters["FacePaint"] = 0;
        bare.Parameters["Nose"] = 0;
        var clean = maker.Resolve(bare, token).Preview(s.Packs, token);
        MeshData Skin(Scene scene) => scene.Parts.First(p => p.Surface?.Path.Contains("_fac_") == true);
        Require(!Skin(a).Surface!.Color.Bgra.SequenceEqual(Skin(clean).Surface!.Color.Bgra), "Face paint");
        Require(!Skin(a).Positions.SequenceEqual(Skin(clean).Positions), "Nose");
        var pap = s
            .Packs.GetFile("chara/human/c0101/animation/a0001/bt_common/normal/item_end.pap")
            .GetData();
        var motion = Motion.Preview(s.Packs, pap, 0, body.Skeleton, body.Paths, token, false, body);
        motion.Sample(motion.Duration * .5f);
        Require(
            Hair(a).SequenceEqual(Hair(motion.Scene))
                && Skin(a).Surface!.Color.Bgra.SequenceEqual(Skin(motion.Scene).Surface!.Color.Bgra),
            "Animated colors"
        );
        Log("Highlights, tail, paint, nose, PAP OK");
        Log("DONE");
    }
}
