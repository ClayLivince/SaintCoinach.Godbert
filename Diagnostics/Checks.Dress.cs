using Godbert.Controls;
using Godbert.Studio.Rendering;
using Godbert.Workspace;

namespace Godbert.Diagnostics;

sealed partial class Checks
{
    async Task CheckDress()
    {
        using var s = new Session(root, Environment.GetCommandLineArgs().Last(), Language.ChineseSimplified);
        var maker = new CharacterBuilder(s.GameData);
        var origins = maker.Origins();
        var gear = maker.Wardrobe(token);
        var npcs = maker.Residents(token);
        var dyes = maker.Stains();
        Log($"Stains {dyes.Count} named {dyes.Values.Count(name => name.Length > 0)}");
        var sample = new CharacterPreset();
        var helmets = gear[Xiv.EquipmentSlot.Head]
            .Where(h => maker.Visor(h).Enabled)
            .DistinctBy(h => h.Model & 65535)
            .Where(h => maker.Available(sample, Xiv.EquipmentSlot.Head, h))
            .Take(12)
            .ToArray();
        bool raised = false;
        foreach (var helmet in helmets)
        {
            sample.Equipment[Xiv.EquipmentSlot.Head] = helmet;
            var open = sample.Copy();
            open.Parameters["Visor"] = 1;
            var a = maker.Resolve(sample, token).Preview(s.Packs, token);
            var b = maker.Resolve(open, token).Preview(s.Packs, token);
            int changed = a
                .Parts.Zip(b.Parts)
                .Where(pair => pair.First.ModelPath?.EndsWith("_met.mdl") == true)
                .Sum(pair => pair.First.Positions.Zip(pair.Second.Positions).Count(p => p.First != p.Second));
            Log($"Visor {helmet.Id} set {helmet.Model & 65535} moved {changed} vertices");
            if (changed > 0)
            {
                raised = true;
                break;
            }
        }
        Require(helmets.Length == 0 || raised, "No movable visor");
        Log(
            $"{origins.Length} origins {npcs.Length} NPCs "
                + string.Join(" ", gear.Select(group => $"{group.Key}={group.Count()}"))
        );
        foreach (var o in origins.Where(x => x.Tribe % 2 == 1))
        {
            var c = new CharacterPreset
            {
                Race = o.Race,
                Gender = o.Gender,
                Tribe = o.Tribe,
            };
            var faces = maker.Features(c, 5);
            var hair = maker.Features(c, 6);
            c = c with { Face = faces.FirstOrDefault(), Hair = hair.FirstOrDefault() };
            var model = maker.Resolve(c, token);
            Log(
                $"{o} {faces.Length} faces {hair.Length} hair {model.Parts.Length} parts "
                    + string.Join(",", model.Warnings)
            );
        }
        foreach (var n in npcs.Where(n => n.Name.Length > 0).Take(6))
        {
            var c = maker.Import(n);
            Log($"{n} {c.Body} {c.Equipment.Count} {string.Join(",", c.Equipment.Values)}");
        }
        var baseSheet = s.GameData.GetSheet<Xiv.ENpcBase>();
        Require(npcs.Length < baseSheet.Keys.Count(), "Placeholder rows should be hidden");
        Log($"Filtered {baseSheet.Keys.Count() - npcs.Length} placeholder rows");
        var female = new CharacterPreset
        {
            Race = 3,
            Tribe = 5,
            Gender = 1,
        };
        var lalafell = maker.Resolve(female, token);
        Require(
            lalafell
                .Parts.Where(p => p.Slot is Xiv.EquipmentSlot.Gloves or Xiv.EquipmentSlot.Feet)
                .Count(p => p.Path.Contains("c1101")) == 2,
            "Shared Lalafell hands and feet"
        );
        var tones = maker.SkinColors(female);
        Require(tones.Length == 256 && tones[0] != tones[7], "Missing skin tones");
        female.Parameters["SkinColor"] = 7;
        // The picker uses the CMP interface palette. Meshes use the distinct model palette.
        var cmp = SaintCoinach.Inspection.CmpFile.Read(
            s.Packs.GetFile("chara/xls/charamake/human.cmp").GetData()
        );
        var clan = cmp.Clan(female.Tribe, female.Gender)!;
        var ui = clan.InterfaceSkin[7];
        Require((tones[7].R, tones[7].G, tones[7].B) == (ui.R, ui.G, ui.B), "Skin picker palette");
        var expected = clan.Skin[7];
        var character = maker.Resolve(female, token);
        Require(
            character.Skin is { Index: 7 } selected
                && (selected.R, selected.G, selected.B) == (expected.R, expected.G, expected.B),
            "Skin model palette"
        );
        var shaded = character.Preview(s.Packs, token);
        var skins = shaded
            .Parts.Select(p => p.Surface)
            .Where(p => p?.Shader == "skin.shpk")
            .Distinct()
            .ToArray();
        Require(skins.Length > 0, "Missing skin material");
        foreach (var surface in skins)
        {
            var pixels = surface!.Color.Bgra;
            double Channel(int i) => pixels.Where((_, n) => n % 4 == i).Average(x => (double)x);
            Require(
                Math.Abs(Channel(2) - expected.R) < 12
                    && Math.Abs(Channel(1) - expected.G) < 12
                    && Math.Abs(Channel(0) - expected.B) < 12,
                "Skin tint"
            );
        }
        Log($"Lalafell equipment and colors OK {expected}");
        var outfit = maker.Import(npcs.First(n => n.Id == (root.Contains("bench") ? 1003010 : 1000101)));
        Require(
            outfit.Equipment.ContainsKey(Xiv.EquipmentSlot.Body) && outfit.Equipment.Count >= 4,
            "NpcEquip outfit"
        );
        var resolved = maker.Resolve(outfit, token);
        Log("NPC " + outfit.Npc + " " + resolved.Paths);
        if (root.Contains("bench"))
        {
            var top = outfit.Equipment[Xiv.EquipmentSlot.Body];
            var models = Enumerable
                .Range(1, 18)
                .Select(i =>
                    s.Tables.GetModelResource(Xiv.EquipmentSlot.Body, new Xiv.Quad(top.Model), 100 * i + 1)
                );
            Log(
                "Body resources "
                    + string.Join(
                        " ",
                        models
                            .Where(m => m != null && s.Packs.FileExists(m.ModelPath))
                            .Select(m => m!.ModelPath)
                    )
            );
            var modelId = top.Model & 65535;
            Require(
                resolved.Warnings.Contains($"Body unavailable (model {modelId})")
                    || resolved.Paths.Contains($"e{modelId:D4}_top"),
                "Missing outfit feedback"
            );
        }
        var item = gear[Xiv.EquipmentSlot.Body].First(x => maker.Available(new(), Xiv.EquipmentSlot.Body, x));
        var preset = new CharacterPreset();
        CharacterBuilder.Equip(preset, Xiv.EquipmentSlot.Body, item);
        var weapon = gear[Xiv.EquipmentSlot.MainHand]
            .FirstOrDefault(x => maker.Available(preset, Xiv.EquipmentSlot.MainHand, x));
        CharacterBuilder.Equip(preset, Xiv.EquipmentSlot.MainHand, weapon);
        var npc =
            npcs.FirstOrDefault(x => x.Id == 1000100)
            ?? npcs.First(n => maker.Import(n).Race is > 0 and <= 8);
        Log($"Testing {npc}, weapon {weapon}, body {item}");
        var bytes = s
            .Packs.GetFile("chara/human/c0101/animation/a0001/bt_common/normal/item_end.pap")
            .GetData();
        foreach (
            var c in new[]
            {
                preset,
                maker.Import(npc),
                new CharacterPreset
                {
                    Race = 4,
                    Tribe = 7,
                    Gender = 1,
                },
                new CharacterPreset { Race = 3, Tribe = 5 },
                female,
            }
        )
        {
            var actor = maker.Resolve(c, token);
            Log($"{c.Body} {actor.Paths}");
            var scene = actor.Preview(s.Packs, token);
            Log(scene.Summary + " " + string.Join(" ", scene.Missing));
            Log(
                "Actor materials "
                    + string.Join(
                        " ",
                        scene
                            .Parts.Select(p => p.Surface)
                            .OfType<StudioMaterial>()
                            .Distinct()
                            .Select(m => m.Shader + ":" + m.Native?.Kind)
                    )
            );
            if (c == preset)
            {
                var gpu = new GpuView
                {
                    Model = scene,
                    Batches = GpuBatch.Prepare(scene, token),
                    Pose = scene.Home,
                };
                var window = new Window
                {
                    Content = gpu,
                    Width = 540,
                    Height = 600,
                    ShowActivated = false,
                    ShowInTaskbar = false,
                    Position = new PixelPoint(-30000, -30000),
                };
                window.Show();
                try
                {
                    Pictures.SavePng(
                        await gpu.Capture().WaitAsync(TimeSpan.FromSeconds(30)),
                        Path.Combine(scratch, "actor-native.png")
                    );
                    Log($"Actor {gpu.Backend} {gpu.MaterialDraws} {gpu.DirectError}");
                }
                finally
                {
                    window.Close();
                }
            }
            if (c == preset && weapon != null)
                Require(scene.ModelPaths.Any(p => p.Contains("/weapon/")), "Weapon attachment");
            Pictures.SavePng(
                scene.Render(Camera.Default, 460, 590, token),
                Path.Combine(scratch, $"actor{c.Body}.png")
            );
            try
            {
                var motion = Motion.Preview(
                    s.Packs,
                    bytes,
                    0,
                    actor.Skeleton,
                    actor.Paths,
                    token,
                    false,
                    actor
                );
                Log(motion.Summary);
                Pictures.SavePng(
                    motion.Scene.Render(Camera.Default, 460, 590, token),
                    Path.Combine(scratch, $"actorMotion{c.Body}.png")
                );
            }
            catch (Exception ex)
            {
                Log(ex.Message);
                throw;
            }
        }
        Log("DONE");
    }
}
