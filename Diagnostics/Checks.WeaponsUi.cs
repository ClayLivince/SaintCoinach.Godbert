using Avalonia.VisualTree;
using Godbert.Desktop;
using Godbert.Studio;

namespace Godbert.Diagnostics;

sealed partial class Checks
{
    async Task CheckWeaponsUi()
    {
        var w = new Shell(null, settings, true)
        {
            Width = 1450,
            Height = 900,
            ShowActivated = false,
            ShowInTaskbar = false,
            Position = new PixelPoint(-30000, -30000),
        };
        w.Show();
        try
        {
            await w.Connect(
                PageId.Studio,
                root,
                Language.ChineseSimplified,
                Environment.GetCommandLineArgs().Last()
            );
            var s = w.Data;
            var t = s.Tables;
            var builder = new CharacterBuilder(s.GameData);
            var original = new CharacterPreset();
            if (!s.Partial)
            {
                var categories = w.GetVisualDescendants()
                    .OfType<ComboBox>()
                    .First(c => c.Items.Contains("Furniture"));
                categories.SelectedIndex = 1;
                Button[] furniture = [];
                for (int attempt = 0; attempt < 300; attempt++)
                {
                    await Task.Delay(100);
                    var wrap = w.GetVisualDescendants()
                        .OfType<WrapPanel>()
                        .FirstOrDefault(p =>
                            p.Children.OfType<Button>()
                                .Any(b => ToolTip.GetTip(b)?.ToString()?.StartsWith("All furniture") == true)
                        );
                    if (wrap == null)
                        continue;
                    furniture = wrap.Children.OfType<Button>().ToArray();
                    break;
                }
                Log($"Furniture {furniture.Length - 1} categories");
                Require(furniture.Length > 2, "furniture categories");
                var button = furniture[1];
                button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                var entries = w.GetVisualDescendants()
                    .OfType<ListBox>()
                    .First(l => l.ItemsSource is Subject[])
                    .Items.Cast<Subject>()
                    .ToArray();
                Require(
                    entries.Length > 0
                        && entries.All(x =>
                            ((Xiv.IHousingItem)x.Model).Item?.ItemUICategory?.RowId == (int)button.Tag!
                        ),
                    "furniture filter"
                );
            }
            foreach (var key in new[] { "sp72", "sp72_uldaha", "sp72_limsa", "sp91", "sp91_loop" })
            {
                var path = $"chara/human/c0101/animation/a0001/bt_common/emote_sp/{key}.pap";
                if (!s.Packs.TryGetFile(path, out var file))
                    continue;
                var bytes = file.GetData();
                var props = AssetInspector.HeldProps(bytes, 0).Distinct().ToArray();
                Require(props.Length > 0, "No prop windows for " + key);
                var model = builder.ForTimeline(original, new(path), bytes, 0, token);
                var motion = new Motion(s.Packs, bytes, 0, model.Skeleton, model.Paths, token, model);
                foreach (var prop in props)
                {
                    string id = $"w{prop.Model & 65535:D4}",
                        body = $"b{(prop.Model >> 16) & 65535:D4}";
                    string expected = $"chara/weapon/{id}/obj/body/{body}/model/{id}{body}.mdl";
                    var item = model.Parts.FirstOrDefault(p =>
                        p.Slot == Xiv.EquipmentSlot.MainHand
                        && p.PropFrames == (prop.Start, prop.End)
                        && p.Path == expected
                    );
                    if (item == null)
                    {
                        Log($"Missing {key} {id} {body}");
                        Require(!s.Packs.FileExists(expected), "available prop skipped");
                        continue;
                    }
                    var meshes = motion.Scene.Parts.Where(part => part.ModelPath == item.Path).ToArray();
                    float sample = (prop.Start + prop.End) / 60f;
                    motion.Sample(sample);
                    Log($"Prop {key} {item.Path} {item.Material?.MaterialId} {prop.Start} {prop.End}");
                    Require(
                        item.Material?.MaterialId == (int)(prop.Model >> 32)
                            && meshes.Any(mesh => mesh.Positions.Any(point => point.LengthSquared() > 0)),
                        "prop"
                    );
                    var sampled = meshes.SelectMany(mesh => mesh.Positions).ToArray();
                    motion.Sample((prop.End + 1) / 30f);
                    motion.Sample(sample);
                    Require(
                        sampled.SequenceEqual(meshes.SelectMany(mesh => mesh.Positions)),
                        "Prop rewind changed pose"
                    );
                }
            }
            var book = s.Partial
                ? null
                : t.Item.FirstOrDefault(i =>
                    i.ModelMain.Value1 == 1701 && i.OpenModel(Xiv.EquipmentSlot.MainHand) != null
                );
            if (book != null)
            {
                var preset = builder.TryOn(original, book);
                var bank = new ActionTimelineResolver(s.GameData);
                foreach (int id in new[] { 6, 7 })
                {
                    var key = t.WeaponTimeline.First(x => x.RowId == id).File.ToString();
                    var path = book.OpenModel(Xiv.EquipmentSlot.MainHand)!.File.Path;
                    var step = bank.Resolve(new("WeaponTimeline", key), id, path, token)
                        .First(x => x.IsMotion);
                    Log($"Weapon {key} {step.Clip}");
                }
                foreach (var mode in new[] { WeaponDisplay.Drawn, WeaponDisplay.Sheathed })
                {
                    var before = mode == WeaponDisplay.Drawn ? WeaponDisplay.Sheathed : WeaponDisplay.Drawn;
                    var transition =
                        builder.Pose(preset, 0, mode, token, before).Animation
                        ?? throw new InvalidDataException("missing weapon animation");
                    var startClip = mode == WeaponDisplay.Drawn ? "cbbw_activ" : "cbbw_deact";
                    var endClip = mode == WeaponDisplay.Drawn ? "cbbw_id0" : "cbnw_id0";
                    Log($"Book {mode} {transition.WeaponClip} idle at {transition.IdleStart:F3}");
                    Require(
                        transition.IdleStart > 0 && transition.WeaponClip == startClip,
                        "weapon transition " + startClip
                    );
                    int anchorCount = Enumerable
                        .Range(0, (int)(transition.IdleStart * 30) + 2)
                        .Select(frame =>
                        {
                            transition.Sample(frame / 30f);
                            return transition.MainHandBoneIndex;
                        })
                        .Distinct()
                        .Count();
                    Log($"Book attachment bones {anchorCount}");
                    Require(anchorCount == 2, "missing ATCH handoff");
                    transition.Sample(.05f);
                    var initial = transition.Scene.Parts.Last().Positions.ToArray();
                    transition.Sample(transition.PreviewTime(transition.Duration * 3 + .3f));
                    Require(
                        transition.CurrentClip == 1 && transition.WeaponClip == endClip,
                        "weapon idle loop"
                    );
                    transition.Sample(.05f);
                    Require(
                        transition.WeaponClip == startClip
                            && initial.SequenceEqual(transition.Scene.Parts.Last().Positions),
                        "weapon transition rewind"
                    );
                    var pose = builder.Pose(preset, 0, mode, token);
                    Log(
                        $"Book {mode} {pose.Label} {pose.Animation?.Summary} {pose.Scene.Parts.Last().Positions[0]}"
                    );
                    Require(
                        pose.Animation?.WeaponClip == (mode == WeaponDisplay.Drawn ? "cbbw_id0" : "cbnw_id0"),
                        "book idle " + pose.Animation?.WeaponClip
                    );
                }
            }
            var glow = original.Copy();
            glow.Equipment[Xiv.EquipmentSlot.MainHand] = new(0, "Test", 101L + (11L << 16) + (2L << 32), []);
            var weapon = builder.Pose(glow, 0, WeaponDisplay.Drawn, token);
            Log($"Glow {weapon.Animation?.WeaponEffects.Count} {weapon.Model.Parts.Last().Material?.VfxId}");
            if (weapon.Animation is { } armed)
                foreach (var fx in armed.WeaponEffects)
                {
                    fx.Fx.Build(.3f, System.Numerics.Matrix4x4.Identity, null, armed.WeaponPose(fx));
                    Log($"Particles {fx.Fx.Used}");
                }
            if (!s.Partial)
            {
                Require(weapon.Animation?.WeaponEffects.Count > 0, "drawn glow");
                Require(
                    builder.Pose(glow, 0, WeaponDisplay.Sheathed, token).Animation?.WeaponEffects.Count == 0,
                    "sheathed glow"
                );
                var resolver = new ActionTimelineResolver(s.GameData);
                var emote = resolver.Resolve(new("Emote", ""), 330, null, token).First(x => x.IsMotion);
                Log($"Resolved {emote.Path} {emote.WeaponKey}");
                Require(emote.WeaponKey == "weapon/normal_idle", "emote weapon timeline");
            }
            Require(original.Equipment.Count == 0, "preset mutated");
            var monsters = Subject.Browse(s, 2, token).ToArray();
            var pets = monsters.Where(x => StudioPage.MatchesMount(s, x, 5, token)).ToArray();
            Log($"Pets {pets.Length} monsters {monsters.Length}");
            Require(!pets.Any(x => StudioPage.MatchesMount(s, x, 6, token)), "pet and other overlap");
            var demi = await s.MonsterAnimations(true);
            Log($"Demi models {demi.Count}");
            foreach (var row in t.ModelChara.Where(x => x.Type == 2 && demi.Contains(x.Model)).Take(10))
            {
                var pieces = Scene.DemiParts(s.Packs, row, null, token).ToArray();
                if (pieces.Length == 0)
                    continue;
                var clip = demi[row.Model].First();
                var data = clip.File.GetData();
                var actor = new CharacterModel(Motion.Defaults(data).Skeleton, pieces, []);
                var motion = new Motion(
                    s.Packs,
                    data,
                    clip.Clip.Index,
                    actor.Skeleton,
                    actor.Paths,
                    token,
                    actor
                );
                motion.Sample(.3f);
                Log($"Demi {row.Model} {clip.Clip.Name} {motion.Summary}");
                break;
            }
        }
        finally
        {
            w.Close();
        }
        Log("DONE");
    }
}
