using Avalonia.VisualTree;
using Godbert.Controls;
using Godbert.Data;
using Godbert.Definitions;
using Godbert.Desktop;
using Godbert.Explorer;
using Godbert.Icons;
using Godbert.Reviews;
using Godbert.Studio;
using Godbert.Studio.Animation;
using Godbert.Studio.Rendering;
using Godbert.Workspace;

namespace Godbert.Diagnostics;

sealed partial class Checks
{
    async Task CheckClient(string database)
    {
        bool assetsOnly = database == "--assets-only";
        bool explorerOnly = assetsOnly || database == "--explorer-only";
        if (explorerOnly)
            database = "";
        var bundled = database == "" ? settings.Paths?.Feed() : null;
        if (bundled != null)
            await bundled.Update(token);
        var audioCases = new List<byte[]>();
        var samples = new List<Scene>();
        int[] mixedIds = [];
        foreach (
            var format in new[]
            {
                ImageFormat.Dxt1,
                ImageFormat.Dxt3,
                ImageFormat.Dxt5,
                ImageFormat.BC5,
                ImageFormat.BC7,
            }
        )
        {
            var bytes = new byte[64 * 48 * (format == ImageFormat.Dxt1 ? 8 : 16)];
            new Random(42).NextBytes(bytes);
            var expected = new Pixels(256, 192, ImageConverter.GetA8R8G8B8(bytes, format, 256, 192)).Fit(41);
            var actual = TextureDecoder.SampleBlocks(bytes, format, 256, 192, 41, token);
            Require(expected.Bgra.SequenceEqual(actual.Bgra), format + " sampling mismatch");
        }
        Log("5 compressed formats match full decode");
        using var session = await Task.Run(() => new Session(root, "", Language.None));
        Log("Session " + session.Language);
        if (bundled != null)
        {
            await Task.Run(() =>
            {
                var library = new StudioLibrary(session, settings);
                foreach (int c in new[] { 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15 })
                {
                    var subjects = library.Browse(c, token).ToArray();
                    var sample = c switch
                    {
                        5 => subjects.First(x => x.Id == 9),
                        6 => subjects.First(x => x.Id == 1),
                        7 => subjects.First(x => x.Name.EndsWith("emote/cry")),
                        8 => subjects.First(x => x.Name.EndsWith("cbna_add_dmg_f")),
                        _ => subjects.First(x => x.Id > 0 || c >= 14),
                    };
                    var refs = library.Resolve(sample, null, token);
                    Log(
                        $"Studio {StudioLibrary.Categories[c]} {subjects.Length}   {sample.Name} => {string.Join(" | ", refs.Take(4).Select(x => x.ToString()))}"
                    );
                    Require(refs.Length > 0, "Studio unresolved " + sample.Name);
                    if (c == 13)
                    {
                        var weapon = refs[0];
                        var bytes = session.Packs.GetFile(weapon.Path).GetData();
                        var (skeleton, model) = Motion.Defaults(bytes);
                        var selected = PapFile.ReadClips(bytes).First(c => c.Name == weapon.Clip);
                        var animation = new Motion(
                            session.Packs,
                            bytes,
                            selected.Index,
                            skeleton,
                            model,
                            token
                        );
                        animation.Sample(animation.Duration / 2);
                        Log("Weapon preview " + animation.Summary);
                    }
                    if (c == 5)
                        Require(
                            refs.Any(x => x.Path.EndsWith(".avfx")) && refs.Any(x => x.Clip != null),
                            "Action timeline references"
                        );
                }
            });
        }
        if (session.Packs.TryGetFile("vfx/benchmark/eff/de0.avfx", out var avfx))
        {
            const string facial = "chara/human/c0201/animation/f0209/resident/face.pap";
            if (session.Packs.TryGetFile(facial, out var faceFile))
            {
                var bytes = faceFile.GetData();
                var rig = Motion.SelectRig(session.Packs, bytes, facial);
                int fallback = 0;
                var faceClips = PapFile.ReadClips(bytes);
                foreach (var face in faceClips)
                {
                    int index = face.Index;
                    if (index < 0)
                        continue;
                    var clip = Motion.Preview(
                        session.Packs,
                        bytes,
                        index,
                        rig.Skeleton,
                        rig.Model,
                        token,
                        true
                    );
                    clip.Sample(clip.Duration * .5f);
                    if (clip.PreviewFace != null)
                        fallback++;
                }
                Log($"Face clips {faceClips.Length} · alternate rigs {fallback}");
            }
            await CheckEffects(session, avfx.GetData());
            var preview = new Playback(
                session.Packs,
                "vfx/benchmark/eff/de0.avfx",
                avfx.GetData(),
                () => null
            )
            {
                ShowActivated = false,
                ShowInTaskbar = false,
                Position = new PixelPoint(-30000, -30000),
            };
            preview.Show();
            try
            {
                var seek = preview
                    .GetVisualDescendants()
                    .OfType<Slider>()
                    .Single(slider => slider.Name == "PlaybackSeek");
                for (int wait = 0; wait < 100 && seek.Value == 0; wait++)
                    await Task.Delay(50);
                Require(
                    seek.Value > 0 && preview.GetVisualDescendants().OfType<GpuView>().Any(x => x.Fx != null),
                    "Effect playback window"
                );
            }
            finally
            {
                preview.Close();
            }
            Log("Effect playback window OK");
        }
        foreach (
            var path in new[]
            {
                "chara/monster/m0001/animation/a0001/bt_common/event/event_excited.pap",
                "chara/human/c0101/animation/a0001/bt_common/resident/idle.pap",
            }
        )
        {
            if (!session.Packs.TryGetFile(path, out var asset))
                continue;
            var pap = asset.GetData();
            var (sk, models) = Motion.Defaults(pap);
            var preview = new Playback(session.Packs, path, pap, () => null)
            {
                ShowActivated = false,
                ShowInTaskbar = false,
                Position = new PixelPoint(-30000, -30000),
            };
            preview.Show();
            try
            {
                var seek = preview
                    .GetVisualDescendants()
                    .OfType<Slider>()
                    .Single(slider => slider.Name == "PlaybackSeek");
                for (int wait = 0; wait < 150 && seek.Value == 0; wait++)
                    await Task.Delay(50);
                Require(
                    seek.Value > 0
                        && preview.GetVisualDescendants().OfType<GpuView>().Any(x => x.Model != null),
                    "PAP playback window"
                );
            }
            finally
            {
                preview.Close();
            }
            Log("PAP playback window OK");
            foreach (var model in models.Split('+', StringSplitOptions.TrimEntries))
            {
                var def = (
                    (SaintCoinach.Graphics.ModelFile)session.Packs.GetFile(model)
                ).GetModelDefinition();
                void Visit(AssetNode p)
                {
                    if (p.Children != null)
                        foreach (var child in p.Children())
                            Visit(child);
                }
                foreach (var part in AssetInspector.Model(def))
                    Visit(part);
            }
            var animations = PapFile.ReadClips(pap);
            for (int i = 0; i < animations.Length; i++)
            {
                var player = await Task.Run(() =>
                    new Motion(session.Packs, pap, animations[i].Index, sk, models, token)
                );
                var initialBatches = i == 0 ? GpuBatch.Prepare(player.Scene, token) : [];
                var initial = player.Scene.Parts.SelectMany(m => m.Positions).ToArray();
                for (int frame = 1; frame <= 12; frame++)
                    player.Sample(player.Duration * frame / 12);
                player.Sample(player.Duration * .43f);
                var current = player.Scene.Parts.SelectMany(m => m.Positions).ToArray();
                Require(
                    current.All(p => float.IsFinite(p.LengthSquared())) && !initial.SequenceEqual(current),
                    "PAP skinning"
                );
                if (i == 0)
                {
                    var gpu = new GpuView
                    {
                        Model = player.Scene,
                        Batches = initialBatches,
                        Pose = Camera.Default,
                    };
                    var window = new Window
                    {
                        Content = gpu,
                        Width = 560,
                        Height = 480,
                        ShowActivated = false,
                        ShowInTaskbar = false,
                        Position = new PixelPoint(-30000, -30000),
                    };
                    window.Show();
                    try
                    {
                        var before = await gpu.Capture().WaitAsync(TimeSpan.FromSeconds(10));
                        gpu.RefreshVertices();
                        var after = await gpu.Capture().WaitAsync(TimeSpan.FromSeconds(10));
                        Require(!before.Bgra.SequenceEqual(after.Bgra), "Animation GPU redraw");
                        Pictures.SavePng(
                            after,
                            Path.Combine(scratch, $"motion{PapFile.ReadHeader(pap).ModelType}.png")
                        );
                        if (
                            session.Packs.TryGetFile(
                                "vfx/monster/gimmick6/eff/xbm_act_g05_t1x.avfx",
                                out var post
                            )
                        )
                        {
                            gpu.Fx = new Effect(session.Packs, post.GetData(), token);
                            gpu.FxTime = 3f / 60;
                            var filtered = await gpu.Capture().WaitAsync(TimeSpan.FromSeconds(10));
                            Require(!after.Bgra.SequenceEqual(filtered.Bgra), "Model screen effect");
                        }
                    }
                    finally
                    {
                        window.Close();
                    }
                }
                Log($"Motion {path} #{i} {player.Summary}");
            }
        }
        await Task.Run(() =>
        {
            foreach (
                var path in new[]
                {
                    "bgcommon/hou/common/vfx_hou_ind1/texture/glow011_b1.atex",
                    "bg/ex4/09_ocn_o5/common/vfx/texture/mask179_o.atex",
                }
            )
            {
                if (!session.Packs.TryGetFile(path, out var entry))
                    continue;
                var tex = TextureDecoder.Open(entry, path) ?? throw new Exception("ATEX texture");
                var pixels = TextureDecoder.Decode(tex, 256, token);
                Require(pixels.Width > 0 && pixels.Height > 0, "ATEX preview");
                Log($"ATEX {path} {tex.Width} x {tex.Height} {tex.Format}");
                break;
            }
            foreach (
                string path in new[]
                {
                    "ui/uld/dtr.uld",
                    "chara/action/facial/pose/cry.tmb",
                    "chara/monster/m0403/obj/body/b0009/vfx/eff/vm0001.avfx",
                    "chara/human/c0101/animation/f0002/resident/face.pap",
                    "bgcommon/nature/earth/material/earth01a.mtrl",
                    "shader/sm5/shpk/3dui.shpk",
                    "shader/sm5/shcd/copyps.shcd",
                    "chara/xls/bonedeformer/human.pbd",
                    "chara/human/c0101/skeleton/base/b0001/eid_c0101b0001.eid",
                    "chara/xls/attachoffset/c0101.atch",
                    "chara/human/c0101/skeleton/top/t0778/kdi_c0101t0778.kdb",
                    "chara/base_material/stainingtemplate.stm",
                    "chara/human/c0101/skeleton/base/b0001/skl_c0101b0001.skp",
                    "chara/common/animation/skl_material.sklb",
                    "chara/human/c0101/skeleton/base/b0001/phy_c0101b0001.phyb",
                    "chara/human/c0101/skeleton/met/m0002/phy_c0101m0002.phyb",
                    "bgcommon/hou/craft/0000/air_setup.sgb",
                }
            )
            {
                if (!session.Packs.TryGetFile(path, out var entry))
                    continue;
                var roots = AssetInspector.Inspect(path, entry.GetData(), token);
                Require(roots is { Length: > 0 } && !roots[0].Title.StartsWith("Incomplete"), path);
                int visited = 0;
                void Walk(IEnumerable<AssetNode> parts)
                {
                    foreach (var part in parts)
                    {
                        if (++visited > 20000)
                            return;
                        if (part.Children != null)
                            Walk(part.Children());
                    }
                }
                Walk(roots!);
                Log($"Inspected {path} ({visited} rows)");
            }
        });
        if (!explorerOnly || assetsOnly)
        {
            await Task.Run(() =>
            {
                var item = new Sheet(session, "Item", token);
                var name = item.Fields.First(f => f.Name == "Name");
                var key = new RowKey(3601, null);
                var text = item.Read(key, name, false).Text;
                Log($"Item 3601 {text}   {item.Fields.Length} fields");
                Require(!string.IsNullOrEmpty(text) && !text.Contains('⚠'), "Item name");
                var found = item.Search("#3601", [name], false, token);
                Require(found.Length == 1, "Search");
                item.Export(Path.Combine(scratch, "Item.csv"), found, item.Fields, false, token);
                var sub = new Sheet(session, "GilShopItem", token);
                Require(sub.Keys.First().Sub != null, "subrows");
                Require(
                    sub.Search("#" + sub.Keys[0], sub.Fields, false, token).SequenceEqual(sub.Keys.Take(1)),
                    "subrow search"
                );
                Log("Subrows " + sub.Keys.Length);
                var layouts = session.Game.CheckLayouts(session.Language);
                Log($"Layouts {layouts.Count(l => l.Compatible)} / {layouts.Count}");
                var pack = PackInfo.Find(session).First(p => p.Id == 0x0a0000);
                var assets = Asset.List(session, pack, database, token, bundled);
                Log(
                    $"EXD index {assets.Length} entries, {assets.Count(a => !a.Path.StartsWith('~'))} resolved"
                );
                Require(assets.Length > 0, "archive");
                if (database != "" || bundled != null)
                {
                    var exh = assets.First(a =>
                        a.Path.Equals("exd/item.exh", StringComparison.OrdinalIgnoreCase)
                    );
                    var matches = Asset.SearchContents([exh], "EXHF"u8.ToArray(), token);
                    Require(matches.Hits.Length == 1 && matches.Skipped == 0, "EXHF content search");
                    Require(
                        Asset.SearchContents([exh], "EXDF"u8.ToArray(), token).Hits.Length == 0,
                        "EXDF negative search"
                    );
                    Require(Asset.HeaderPreview(exh.Open(), exh.Path).Contains("EXH variant"), "EXH preview");
                    Require(exh.Open().GetData().AsSpan().StartsWith("EXHF"u8), "hash DB -> header");
                }
                if (session.TablesOnly)
                {
                    Log("EXD-only client. No UI or 3D archives.");
                    return;
                }
                var ui = session.Archives.Single(p => p.Id == 0x060000);
                var uiAssets = Asset.List(session, ui, database, token, bundled);
                Log(
                    $"060000 {uiAssets.Length} files, {uiAssets.Count(a => !a.Path.StartsWith('~'))} resolved"
                );
                Require(uiAssets.Length > 100000, "UI index");
                foreach (var packId in new[] { 0x0c0000, 0x070000 })
                {
                    var soundPack = session.Archives.FirstOrDefault(p => p.Id == packId);
                    if (soundPack == null)
                        continue;
                    var files = Asset.List(session, soundPack, database, token, bundled);
                    foreach (var asset in files.Where(a => a.Path.EndsWith(".scd")).Take(100))
                    {
                        var file = asset.Open();
                        if (file.CommonHeader.Length > 12000000)
                            continue;
                        var sound = new SaintCoinach.Sound.ScdFile(file);
                        var entry = sound.Entries.FirstOrDefault(e => e != null);
                        if (entry == null)
                            continue;
                        Require(sound.EntryHeaders.Length == sound.Entries.Length, "SCD header count");
                        audioCases.Add(entry.GetDecoded());
                        Log($"Audio {asset.Path} {entry.Header.Codec} {audioCases.Last().Length} bytes");
                        break;
                    }
                }
                if (Settings.Load().Paths is { } shared)
                {
                    var fromFeed = Asset.List(session, ui, "", token, shared.Feed());
                    var named = fromFeed.Count(a => !a.Path.StartsWith('~'));
                    Log($"Signed feed 06: {named} / {fromFeed.Length}");
                    Require(named > 100000 && fromFeed.Length == uiAssets.Length, "shared paths");
                }
                var known = uiAssets.First(a => a.Path.StartsWith("ui/icon/") && a.Path.EndsWith(".tex"));
                var proposal = PathProposal.Verify(known, known.Path);
                Log("Proposal " + proposal.Path + " verified " + proposal.Evidence);
                try
                {
                    PathProposal.Verify(known, known.Path + "x");
                    throw new Exception("Path mismatch accepted");
                }
                catch (InvalidDataException) { }
                var icons = Pictures.Scan(session, token);
                var history = History.Read(session, icons, false);
                Log("Legacy icon history " + history.Count);
                Log("Icons " + icons.Length);
                Require(icons.Length > 10000, "Icon directory scan");
                foreach (int id in new[] { icons[10], icons[icons.Length / 2], icons[^5] })
                {
                    var p = Pictures.LoadIcon(session, id, true, false, 108, token);
                    Log(p.Info);
                    Require(p.Width <= 108 && p.Height <= 108, "tile size");
                    Pictures.SavePng(p, Path.Combine(scratch, id + ".png"));
                }
                var sizes = new List<(int Id, int W, int H)>();
                for (int i = 0; i < icons.Length; i += 61)
                {
                    foreach (var path in IconHelper.Paths(icons[i], session.Language, true, false))
                        if (session.Packs.TryGetFile(path, out var asset) && asset is ImageFile image)
                        {
                            sizes.Add((icons[i], image.Width, image.Height));
                            break;
                        }
                }
                var sorted = sizes.OrderBy(x => (long)x.W * x.H).ToArray();
                Require(sorted.Length > 20, "mixed size sample");
                var mixed = sorted
                    .Take(8)
                    .Zip(sorted.Reverse().Take(8))
                    .SelectMany(pair => new[] { pair.First, pair.Second })
                    .ToArray();
                mixedIds = mixed.Select(x => x.Id).ToArray();
                Parallel.ForEach(
                    mixed,
                    new ParallelOptions { MaxDegreeOfParallelism = 4 },
                    x =>
                    {
                        var tile = Pictures.LoadIcon(session, x.Id, true, false, 108, token);
                        Require(
                            tile.Width <= 108
                                && tile.Height <= 108
                                && tile.Bgra.Length == tile.Width * tile.Height * 4,
                            "mixed icon dimensions"
                        );
                    }
                );
                Log(
                    $"Mixed {mixed.Length} icons from {sorted.Length} sampled: {mixed[0].W}x{mixed[0].H} to {mixed[1].W}x{mixed[1].H}"
                );
                var map = session.Tables.Map.First(m => m.MediumImage != null).MediumImage!.Decode();
                Log($"Map {map.Width} x {map.Height}");
                foreach (bool demi in new[] { false, true })
                {
                    var files = Subject.Probe(session, demi, 1, token).ToArray();
                    Require(
                        files.Length > 0 && files.All(f => session.Packs.FileExists((string)f.Model)),
                        "Model path scan"
                    );
                    Log($"Model 1 demi={demi}: {files.Length} files");
                }
                for (int mode = 0; mode < 5; mode++)
                {
                    string reason = "";
                    bool ok = false;
                    foreach (var entry in Subject.Browse(session, mode, token).Take(mode == 4 ? 5 : 45))
                    {
                        try
                        {
                            var scene = entry.Load(session, null, false, null, token);
                            var pixels = scene.Render(Camera.Default, 520, 400, token);
                            Require(pixels.Bgra.Where((_, i) => i % 4 == 0).Any(c => c > 55), "empty render");
                            Pictures.SavePng(pixels, Path.Combine(scratch, $"model{mode}.png"));
                            if (mode == 2)
                            {
                                var f = (SaintCoinach.Graphics.ModelFile)
                                    session.Packs.GetFile(((Xiv.ModelChara)entry.Model).Resource!.ModelPath);
                                var model = Asset.Data(f);
                                Require(model.Length > 0, "MDL layout");
                                scene.Export(Path.Combine(scratch, "monster.obj"), token);
                                scene.Export(Path.Combine(scratch, "monster.fbx"), token);
                            }
                            samples.Add(scene);
                            Log($"Category {mode} {entry}  {scene.Summary}");
                            ok = true;
                            break;
                        }
                        catch (Exception e)
                        {
                            if (e.Message == "MDL layout")
                                throw;
                            reason = ErrorMessage(e);
                        }
                    }
                    Require(ok, $"Category {mode} {reason}");
                }
            });
            foreach (var bytes in audioCases)
            {
                using var player = new AudioPreview();
                var wav = await AudioPreview.Decode(bytes, token);
                var pcm = WaveAudio.ReadPcm(File.ReadAllBytes(wav));
                Log($"PCM {pcm.Channels}ch {pcm.SampleRate} Hz");
                Log("Audio open " + player.Open(wav));
                player.Play(paused: true);
            }
            if (samples.Count > 0)
            {
                var viewport = new GpuView
                {
                    Pose = Camera.Default,
                    Ready = s => Log("GL " + s),
                    Failed = s => Log("GL error " + s),
                };
                var window = new Window
                {
                    Content = viewport,
                    Width = 760,
                    Height = 600,
                    ShowActivated = false,
                    ShowInTaskbar = false,
                    Position = new PixelPoint(-30000, -30000),
                };
                window.Show();
                try
                {
                    for (int n = 0; !viewport.Active && viewport.Failure == null && n < 100; n++)
                        await Task.Delay(50);
                    Require(viewport.Active, viewport.Failure ?? "GL unavailable");
                    foreach (var (i, sample) in samples.Index())
                    {
                        viewport.Batches = await Task.Run(() => GpuBatch.Prepare(sample, token));
                        viewport.Model = sample;
                        viewport.Pose = sample.Home;
                        var shot = await viewport.Capture().WaitAsync(TimeSpan.FromSeconds(10));
                        Pictures.SavePng(shot, Path.Combine(scratch, $"gpu{i}.png"));
                        Require(
                            shot.Bgra.Where((v, k) => k % 4 == 0).Any(v => v > 50),
                            "Empty GL scene " + i
                        );
                        if (i == 2)
                        {
                            viewport.Cut = .5f;
                            var slice = await viewport.Capture().WaitAsync(TimeSpan.FromSeconds(10));
                            Require(!shot.Bgra.SequenceEqual(slice.Bgra), "GPU cutaway");
                            viewport.Cut = 0;
                            viewport.LightAngle = 1.85f;
                            var lit = await viewport.Capture().WaitAsync(TimeSpan.FromSeconds(10));
                            Require(!shot.Bgra.SequenceEqual(lit.Bgra), "Light angle");
                            viewport.LightAngle = -.65f;
                        }
                        viewport.Pose = Camera.Default with { Yaw = 1.4f, Wire = true };
                        var rotated = await viewport.Capture().WaitAsync(TimeSpan.FromSeconds(10));
                        Require(!shot.Bgra.SequenceEqual(rotated.Bgra), "GPU redraw");
                        viewport.Pose = Camera.Default;
                        Log(
                            $"GL scene {i} OK, depth {viewport.DepthBits} bits, {viewport.Batches.Length} batches"
                        );
                    }
                }
                finally
                {
                    window.Close();
                }
            }
        }
        var pref = new Settings
        {
            FolderView = false,
            Root = root,
            Database = database,
            Clients = [root],
            Paths = Settings.Load().Paths,
        };
        if (!explorerOnly)
        {
            var config = await SchemaHost.SettingsFor(session, pref);
            using (var vm = new Godbert.Definitions.Editor.MainViewModel(config))
            {
                var editor = new Window
                {
                    Content = new Godbert.Definitions.Editor.DefinitionEditor { DataContext = vm },
                    ShowInTaskbar = false,
                    ShowActivated = false,
                    Position = new PixelPoint(-30000, -30000),
                };
                editor.Show();
                await vm.LoadCommand.ExecuteAsync(null);
                vm.SelectedSheetItem = vm.Sheets.FirstOrDefault(sheet => sheet.Name == "Item");
                for (int j = 0; j < 80 && vm.Sheet == null; j++)
                    await Task.Delay(100);
                Log($"Schema {vm.Sheets.Count} sheets, {vm.Sheet?.Title}, {vm.Status}");
                Require(vm.Sheet?.Title == "Item", "Embedded editor");
                editor.Close();
            }
        }
        var shell = new Shell(root, pref, true)
        {
            ShowInTaskbar = false,
            ShowActivated = false,
            Position = new PixelPoint(-30000, -30000),
        };
        shell.Show();
        await shell.Connect(PageId.Data);
        Require(shell.Data != null, "UI connection");
        for (int i = 0; i < 9; i++)
        {
            if (explorerOnly && i != 4 && i != 3)
                continue;
            if (session.TablesOnly && i is 1 or 2 or 3)
                continue;
            if (i != 0)
                shell.Navigate((PageId)i);
            await Task.Delay(i is 1 or 3 or 4 ? 1250 : 700);
            Require(shell.Host.Content != null, "page " + i);
            var controls = shell.GetVisualDescendants().OfType<Control>().ToArray();
            Log($"Page {i}: {controls.Length} controls");
            if (i == 3 && bundled != null)
            {
                var category = controls
                    .OfType<ComboBox>()
                    .Single(b => b.SelectedItem as string == UiText.Studio_Equipment);
                var list = controls.OfType<ListBox>().First(x => x.ItemsSource is Subject[]);
                category.SelectedIndex = 5;
                for (int j = 0; j < 200 && list.ItemCount < 20; j++)
                    await Task.Delay(50);
                list.SelectedItem = list.Items.OfType<Subject>().First(x => x.Id == 9);
                controls
                    .OfType<Button>()
                    .First(x => x.Content as string == UiText.Common_Play)
                    .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                for (
                    int j = 0;
                    j < 400 && !shell.Host.GetVisualDescendants().OfType<PlaybackPanel>().Any();
                    j++
                )
                    await Task.Delay(50);
                var inline = shell.Host.GetVisualDescendants().OfType<PlaybackPanel>().Single();
                var viewport = inline.GetVisualDescendants().OfType<GpuView>().Single();
                for (int j = 0; j < 200 && viewport.Model == null; j++)
                    await Task.Delay(50);
                Require(viewport.Model != null, "Studio inline PAP");
                var overlay = inline
                    .GetVisualDescendants()
                    .OfType<ComboBox>()
                    .Single(b => b.SelectedItem is Named<StudioClip?>);
                Require(overlay.ItemCount > 1, "Same timeline effects");
                overlay.SelectedIndex = 1;
                for (
                    int j = 0;
                    j < 150 && !inline.GetVisualDescendants().OfType<GpuView>().Any(im => im.Fx != null);
                    j++
                )
                    await Task.Delay(50);
                Require(
                    inline.GetVisualDescendants().OfType<GpuView>().Any(im => im.Fx != null),
                    "Studio overlay"
                );
                Log("TMB overlay rendered");
                var choices = shell
                    .Host.GetVisualDescendants()
                    .OfType<ComboBox>()
                    .Single(b => b.SelectedItem is StudioClip);
                choices.SelectedItem = choices
                    .Items.OfType<StudioClip>()
                    .First(x => x.Path.EndsWith(".avfx"));
                for (
                    int j = 0;
                    j < 200
                        && !shell
                            .Host.GetVisualDescendants()
                            .OfType<PlaybackPanel>()
                            .Any(p => p.GetVisualDescendants().OfType<GpuView>().Any(im => im.Fx != null));
                    j++
                )
                    await Task.Delay(50);
                Require(
                    shell
                        .Host.GetVisualDescendants()
                        .OfType<PlaybackPanel>()
                        .Any(p => p.GetVisualDescendants().OfType<GpuView>().Any(im => im.Fx != null)),
                    "Studio inline AVFX"
                );
                Log("Studio Action 9 inline PAP + AVFX OK");
            }
            if (i == 8)
            {
                var hub = pref.Catalog.CreateReview(root);
                for (
                    int attempt = 0;
                    attempt < 600 && !File.Exists(Path.Combine(DefinitionCatalog.Home, "review", "HEAD"));
                    attempt++
                )
                    await Task.Delay(100);
                var errors = Path.Combine(Settings.Folder, "godbert.log");
                if (File.Exists(errors))
                    Log(File.ReadAllText(errors));
                Require(Directory.Exists(hub.Current), "Definition review initialization");
                Log("Review Center " + hub.Head);
                await Task.Run(async () =>
                {
                    var cat = pref.Catalog;
                    var key = cat.CreateLocalKey();
                    var feed = cat.Feed(root);
                    var release = hub.Publish(feed, File.ReadAllText(key));
                    await feed.Update();
                    cat.UseRelease = true;
                    var active = await cat.Resolve(pref, token);
                    Require(active == feed.Folder(release), "Signed definition activation");
                    using var activated = new Session(root, active, session.Language);
                    var results = activated.Game.CheckLayouts(activated.Language);
                    Require(results.All(x => x.Compatible), "Installed layouts");
                    Log($"Signed definitions v{release.Sequence}: {results.Count} sheets");
                });
            }
            if (
                i == 7
                && pref.Paths is { } paths
                && File.Exists(Path.Combine(paths.ReviewRoot, "review.tsv"))
            )
            {
                controls.OfType<TabControl>().First().SelectedIndex = 1;
                await Task.Delay(180);
                controls = shell.GetVisualDescendants().OfType<Control>().ToArray();
                var query = controls
                    .OfType<TextBox>()
                    .Single(b => b.PlaceholderText?.StartsWith("Pack, source") == true);
                var batches = controls.OfType<ListBox>().Single(l => l.ItemsSource is Named<string>[]);
                var entries = (Named<string>[])batches.ItemsSource!;
                Log($"Path queue {entries.Length}");
                query.Text = "ActionTimeline.Key";
                await Task.Delay(200);
                Require(
                    batches.ItemCount
                        == entries.Count(n =>
                            n.ToString().Contains(query.Text!, StringComparison.OrdinalIgnoreCase)
                            || n.Value.Contains(query.Text!, StringComparison.OrdinalIgnoreCase)
                        ),
                    "Path source search"
                );
                query.Text = "";
                await Task.Delay(200);
                Require(batches.ItemCount == entries.Length, "Restore path queue");
                if (entries.Length > 0)
                {
                    batches.SelectedIndex = 0;
                    var fileName = Path.GetFileName(entries[0].Value);
                    bool HasDetails() =>
                        controls.OfType<TextBox>().Any(b => b.Text?.Contains(fileName) == true);
                    for (int j = 0; j < 50 && !HasDetails(); j++)
                        await Task.Delay(100);
                    Require(HasDetails(), "Queue details");
                }
            }
            if (i == 4 && !session.TablesOnly)
            {
                var choice = controls.OfType<ComboBox>().Single(b => b.SelectedItem is PackInfo);
                var fileList = controls
                    .OfType<ListBox>()
                    .First(l => l.ItemsSource is Asset[] || l.SelectionMode == SelectionMode.Multiple);
                var pathFilter = controls
                    .OfType<TextBox>()
                    .First(c => c.PlaceholderText?.StartsWith("Search path") == true);
                pathFilter.Text = "exd/item.exh";
                choice.SelectedItem = choice.Items.OfType<PackInfo>().Single(p => p.Id == 0x060000);
                for (int j = 0; j < 150 && fileList.ItemCount < 100000; j++)
                    await Task.Delay(100);
                Log($"06 UI {fileList.ItemCount} files, filter {pathFilter.Text}");
                Require(fileList.ItemCount > 100000 && pathFilter.Text == "", "06 selection");
                var grouping = controls.OfType<CheckBox>().Single(b => b.Content?.ToString() == "Folders");
                var browser = controls.OfType<Outline>().Single();
                grouping.IsChecked = true;
                for (
                    int j = 0;
                    j < 100 && !browser.Items.OfType<object>().Any(r => r.ToString()!.StartsWith("ui "));
                    j++
                )
                    await Task.Delay(100);
                int rootIndex = Array.FindIndex(
                    browser.Items.Cast<object>().ToArray(),
                    o => o.ToString()!.StartsWith("ui ")
                );
                Log(
                    $"Folders {browser.ItemCount} / {browser.IsVisible} / {fileList.Items.OfType<Asset>().FirstOrDefault()?.Path} / {browser.Items.Cast<object>().FirstOrDefault()}"
                );
                if (File.Exists(Path.Combine(Settings.Folder, "godbert.log")))
                    Log(File.ReadAllText(Path.Combine(Settings.Folder, "godbert.log")));
                Require(rootIndex >= 0, "UI folder root");
                int roots = browser.ItemCount;
                await Task.Delay(250);
                Require(browser.GetVisualDescendants().OfType<ListBoxItem>().Any(), "Rendered folder rows");
                browser.ToggleRow(rootIndex);
                int icon = Array.FindIndex(
                    browser.Items.Cast<object>().ToArray(),
                    o => o.ToString()!.StartsWith("icon ")
                );
                Require(icon >= 0, "UI icon folder");
                browser.ToggleRow(icon);
                Require(browser.ItemCount > roots + 5 && browser.ItemCount < 5000, "Paged icon folders");
                browser.ToggleRow(rootIndex);
                Require(browser.ItemCount == roots, "Collapse tree");
                Log($"Explorer folders: {roots} roots, nested expand / collapse OK");
                grouping.IsChecked = false;
                if (audioCases.Count != 0)
                {
                    choice.SelectedItem = choice.Items.OfType<PackInfo>().Single(p => p.Id == 0x0c0000);
                    for (
                        int j = 0;
                        j < 150 && fileList.Items.OfType<Asset>().All(a => !a.Path.EndsWith(".scd"));
                        j++
                    )
                        await Task.Delay(100);
                    fileList.SelectedItem = fileList
                        .Items.OfType<Asset>()
                        .First(a => a.Path.EndsWith(".scd"));
                    for (
                        int j = 0;
                        j < 100
                            && !shell
                                .Host.GetVisualDescendants()
                                .OfType<Button>()
                                .Any(b => ToolTip.GetTip(b) as string == UiText.Common_Play);
                        j++
                    )
                        await Task.Delay(50);
                    Require(
                        shell
                            .Host.GetVisualDescendants()
                            .OfType<Button>()
                            .Any(b =>
                                ToolTip.GetTip(b) as string == UiText.Common_Play && b.IsEffectivelyVisible
                            ),
                        "SCD playback controls"
                    );
                    Log("SCD controls visible");
                }
                if (session.Packs.FileExists("ui/uld/dtr.uld"))
                {
                    pathFilter.Text = "ui/uld/dtr.uld";
                    controls
                        .OfType<Button>()
                        .Single(b => ToolTip.GetTip(b) as string == UiText.Explorer_OpenPath)
                        .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                    UldCanvas? canvas = null;
                    for (int j = 0; j < 150 && canvas == null; j++)
                    {
                        await Task.Delay(50);
                        var tabs = shell
                            .Host.GetVisualDescendants()
                            .OfType<TabControl>()
                            .FirstOrDefault(tab =>
                                tab.Items.OfType<TabItem>()
                                    .Any(item => item.Header as string == UiText.Explorer_Atlas)
                            );
                        if (tabs != null)
                            tabs.SelectedItem = tabs
                                .Items.OfType<TabItem>()
                                .First(item => item.Header as string == UiText.Explorer_Atlas);
                        canvas = shell.Host.GetVisualDescendants().OfType<UldCanvas>().FirstOrDefault();
                    }
                    if (canvas == null || canvas.Slices.Length == 0)
                        throw new Exception("ULD atlas missing");
                    canvas.ScaleTo(4);
                    var s = canvas.Slices[0];
                    Require(
                        canvas.FindSliceAt(new Point(4 * s.X + 1, 4 * s.Y + 1)) == s
                            && canvas.FindSliceAt(new Point(-1, -1)) == null,
                        "ULD scaled hit testing"
                    );
                    var crop = s.Crop(canvas.Source);
                    for (int y = 0; y < s.H; y++)
                        Require(
                            crop.Bgra.AsSpan(y * s.W * 4, s.W * 4)
                                .SequenceEqual(
                                    canvas.Source.Bgra.AsSpan(
                                        ((s.Y + y) * canvas.Source.Width + s.X) * 4,
                                        s.W * 4
                                    )
                                ),
                            "ULD crop pixels"
                        );
                    Pictures.SavePng(crop, Path.Combine(scratch, "uld-slice.png"));
                    Log($"ULD {canvas.Slices.Length} slices · {s} OK");
                }
                if (session.Packs.FileExists("bg/ffxiv/air_a1/evt/a1e1/level/bg.lgb"))
                {
                    string layoutPath = "bg/ffxiv/air_a1/evt/a1e1/level/bg.lgb";
                    var packId = session.Packs.GetFile(layoutPath).Pack.Id;
                    choice.SelectedItem = choice
                        .Items.OfType<PackInfo>()
                        .Single(p => p.Identifier.Equals(packId));
                    grouping.IsChecked = true;
                    for (
                        int j = 0;
                        j < 180 && !browser.Items.Cast<object>().Any(r => r.ToString()!.StartsWith("bg "));
                        j++
                    )
                        await Task.Delay(100);
                    foreach (var segment in layoutPath.Split('/').SkipLast(1))
                    {
                        int index = Array.FindIndex(
                            browser.Items.Cast<object>().ToArray(),
                            o => o.ToString()!.StartsWith(segment + " ")
                        );
                        if (index < 0)
                            break;
                        browser.ToggleRow(index);
                    }
                    pathFilter.Text = layoutPath;
                    var open = controls
                        .OfType<Button>()
                        .Single(b => ToolTip.GetTip(b) as string == UiText.Explorer_OpenPath);
                    open.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                    Outline? layout = null;
                    for (int j = 0; j < 100 && layout == null; j++)
                    {
                        await Task.Delay(50);
                        layout = shell
                            .GetVisualDescendants()
                            .OfType<Outline>()
                            .FirstOrDefault(x => x.IsVisible && x != browser);
                    }
                    Require(layout != null, "LGB preview");
                    layout!.ToggleRow(1);
                    layout.ToggleRow(2);
                    layout.ToggleRow(4);
                    Require(
                        layout.Items.Cast<object>().Any(r => r.ToString()!.StartsWith("Position")),
                        "LGB object details"
                    );
                    Log($"LGB detail tree: {layout.ItemCount} visible rows");
                    await Task.Delay(500);
                    Log(
                        $"Layout bounds {layout.Bounds} rendered {layout.GetVisualDescendants().OfType<ListBoxItem>().Count()}"
                    );
                    Require(
                        layout
                            .GetVisualDescendants()
                            .OfType<TextBlock>()
                            .Any(t => t.Text?.Contains("Position") == true && t.Bounds.Width > 0),
                        "Rendered LGB position"
                    );
                }
            }
            if (i == 1)
            {
                var list = controls.OfType<ListBox>().OrderByDescending(l => l.ItemCount).First();
                Require(list.ItemCount > 100, "Icon grid population");
                for (int j = 0; j < 40; j++)
                {
                    list.ScrollIntoView(j * 137 % list.ItemCount);
                    await Task.Delay(14);
                }
                for (int attempt = 0; attempt < 40; attempt++)
                {
                    await Task.Delay(100);
                    var images = list.GetVisualDescendants().OfType<Image>().ToArray();
                    if (images.Length > 0 && images.All(c => c.Source != null))
                        break;
                }
                var live = list.GetVisualDescendants().OfType<Image>().ToArray();
                Log(
                    $"Visible icon cells {live.Length}, loaded {live.Count(c => c.Source != null)}, managed {GC.GetTotalMemory(false) / 1048576} MiB"
                );
                Require(live.Any(c => c.Source != null) && live.Length < 220, "virtualization");
                var input = controls
                    .OfType<TextBox>()
                    .First(b => b.PlaceholderText?.StartsWith("ID,") == true);
                input.Text = string.Join(',', mixedIds);
                var hr = controls.OfType<CheckBox>().Single(c => c.Content?.ToString() == "HR1");
                for (int j = 0; j < 12; j++)
                {
                    shell.Width = j % 2 == 0 ? 1110 : 1450;
                    hr.IsChecked = j % 2 != 0;
                    await Task.Delay(65);
                }
                for (int attempt = 0; attempt < 100; attempt++)
                {
                    await Task.Delay(100);
                    live = list.GetVisualDescendants().OfType<Image>().ToArray();
                    if (live.Length == mixedIds.Length && live.All(c => c.Source != null))
                        break;
                }
                Log(
                    $"Mixed UI {live.Count(c => c.Source != null)} / {live.Length} after resize and HR toggles"
                );
                Require(
                    live.Length == mixedIds.Length
                        && live.All(c => c.Source != null && c.Bounds.Width <= 74 && c.Bounds.Height <= 74),
                    "mixed grid"
                );
            }
            using var shot = new RenderTargetBitmap(
                new PixelSize((int)shell.Bounds.Width, (int)shell.Bounds.Height)
            );
            shot.Render((Control)shell.Content!);
            shot.Save(Path.Combine(scratch, $"page{i}.png"), new PngBitmapEncoderOptions());
        }
        shell.Close();
        Log("DONE");
    }
}
