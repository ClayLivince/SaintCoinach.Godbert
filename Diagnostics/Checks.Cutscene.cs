using Avalonia.VisualTree;
using Godbert.Controls;
using Godbert.Explorer;
using Godbert.Studio;
using Godbert.Studio.Animation;
using Godbert.Studio.Rendering;
using Godbert.Workspace;

namespace Godbert.Diagnostics;

sealed partial class Checks
{
    async Task CheckCutscene()
    {
        using var local = new Session(root, "", Language.ChineseSimplified);
        var library = new StudioLibrary(local, settings);
        var entries = library.Browse(Array.IndexOf(StudioLibrary.Categories, "Cutscene"), token).ToArray();
        Log($"Cutscene paths {entries.Length}");
        var path = entries.Select(e => (string)e.Model).First(p => local.Packs.FileExists(p));
        var file = local.Packs.GetFile(path);
        var direct = CutscenePanel.Read(file, token);
        var magic = new CutsceneSequence(CutbFile.Read(Asset.Data(file)));
        Require(
            direct.Duration == magic.Duration && direct.Segments.SequenceEqual(magic.Segments),
            "CUTB entry points"
        );
        Log($"{path}   {direct.Segments.Length} segments   {direct.Duration} frames");
        var input = Environment.GetCommandLineArgs().Last();
        bool fromClient = input.EndsWith(".cutb", StringComparison.OrdinalIgnoreCase);
        var sample = fromClient
            ? CutscenePanel.Read(local.Packs.GetFile(input), token)
            : new CutsceneSequence(CutbFile.Read(File.ReadAllBytes(input)));
        Log($"Playing {input}, background {sample.LevelPath}");
        var secondary = Path.Combine(
            Path.GetDirectoryName(Environment.GetCommandLineArgs().Last())!,
            "1.bin"
        );
        if (!fromClient && File.Exists(secondary))
        {
            var lines = new CutsceneSequence(CutbFile.Read(File.ReadAllBytes(secondary))).Tracks;
            var texts = lines.Dialogue(local.GameData, token);
            Log(
                $"{lines.Sheet}   {texts.Count} rows   {lines.Lines.Count(x => texts.ContainsKey(x.Key))} matched captions"
            );
            Require(
                lines.Lines.Length > 0 && lines.Lines.All(x => texts.ContainsKey(x.Key)),
                "Dialogue keys"
            );
            var audio = await CutsceneAudio.Decode(local.Packs, lines.Sounds.First(), token);
            Require(audio.End > audio.Cue.Start && audio.Pcm.Length > 44, "SCD");
            Log($"SCD {audio.Cue.Start}–{audio.End:F1}");
        }
        var watch = System.Diagnostics.Stopwatch.StartNew();
        using var panel = new CutscenePanel(
            local,
            sample,
            token,
            new CharacterPreset(),
            fromClient ? input : ""
        );
        var host = new Window
        {
            Content = panel,
            Width = 960,
            Height = 720,
            ShowActivated = false,
            ShowInTaskbar = false,
            Position = new PixelPoint(-30000, -30000),
        };
        host.Show();
        Log($"Window {watch.ElapsedMilliseconds} ms");
        try
        {
            var view = panel.GetVisualDescendants().OfType<GpuView>().Single();
            var seek = panel
                .GetVisualDescendants()
                .OfType<Slider>()
                .Single(slider => slider.Name == "PlaybackSeek");
            Require(view.Lens != null, "No preview camera before the first shot");
            seek.Value = sample.Shots.First().Start;
            var playback = panel.GetVisualDescendants().OfType<CutscenePlayback>().Single();
            var volume = playback.GetVisualDescendants().OfType<PreviewVolume>().Single();
            Require(!volume.Audible, "Cutscene must start muted");
            var testVolume = new PreviewVolume();
            short[] samples = [1000, -1000];
            testVolume.SetMuted(false);
            testVolume.Apply(samples);
            Require(samples[0] == 200 && samples[1] == -200, "Stereo volume scaling");
            testVolume.SetMuted(true);
            testVolume.Apply(samples);
            Require(samples.All(value => value == 0), "Mute leaked audio");
            panel.ToggleMetadata();
            Require(playback.ShowingMetadata && !seek.IsEffectivelyVisible, "Metadata page");
            panel.ToggleMetadata();
            Require(!playback.ShowingMetadata && seek.IsEffectivelyVisible, "Playback page");
            Log("Metadata and muted preview OK");
            bool backgroundSeen = false;
            for (int j = 0; j < 900 && !playback.Ready; j++)
            {
                await Task.Delay(100);
                if (view.Model != null && !backgroundSeen)
                {
                    backgroundSeen = true;
                    Log($"First background {watch.ElapsedMilliseconds} ms, {view.Batches.Length} batches");
                }
            }
            Log($"Ready {watch.ElapsedMilliseconds} ms. {view.Model?.Summary}");

            Require(
                view.Model != null && playback.Ready,
                string.Join(" ", panel.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text))
            );
            var cast = view.Batches.Select(b => b.Cast).OfType<CastPose>().Distinct().ToArray();
            Log(
                $"Cast {cast.Length}   clips {cast.Sum(x => x.Animation?.ClipCount ?? 0)}   expressions {cast.Sum(x => x.Animation?.ExpressionCount ?? 0)}"
            );
            Require(cast.Length > 0, "Empty cast");
            foreach (var actor in cast.Where(item => item.Animation != null))
            {
                var motion = actor.Animation!;
                Log(
                    $"Actor {actor.ActorId} body {motion.BodyCueCount}, gestures {motion.GestureCount}, blink {motion.BlinkCount}, face {motion.ExpressionCount}"
                );
            }
            Log(
                $"CTCB {sample.UsesControlGraph}   {sample.Duration} frames   {sample.Segments.Length} active segments"
            );
            if (input.EndsWith("/clslnc00420.cutb", StringComparison.OrdinalIgnoreCase))
            {
                var charge = sample.Tracks.Motions.First(m => m.Name == "b_clslnc00420_04b");
                var performer = cast.Single(item => item.ActorId == charge.Participant);
                Require(
                    sample.UsesControlGraph
                        && sample.Tracks.Motions.First(m => m.Name == "cbfm_kneel_up").Start < charge.Start,
                    "Out-of-order entrance"
                );
                Require(performer.Animation?.BodyCueCount >= 5, "Missing boar PAP");
                seek.Value = charge.Start + 10;
                var initial = performer.World;
                var batches = view.Batches.Where(b => b.Cast == performer).ToArray();
                var reference = batches.Select(b => b.Vertices.ToArray()).ToArray();
                seek.Value = charge.Start + 60;
                Require(initial.Translation != performer.World.Translation, "Stationary charge");
                Require(
                    batches.Where((batch, index) => !reference[index].SequenceEqual(batch.Vertices)).Any(),
                    "Charge only translated the model"
                );
                seek.Value = charge.Start + 10;
                Require(
                    batches
                        .Select((batch, index) => reference[index].SequenceEqual(batch.Vertices))
                        .All(equal => equal),
                    "Charge seek changed pose"
                );
                var player = cast.Single(item =>
                    item.ActorId == sample.Tracks.Motions.First(m => m.Name == "cbfm_kneel_up").Participant
                );
                Require(
                    player.Animation?.CameraAnchor(0x4c, charge.Start)?.Y > 0,
                    "Missing eye-level attachment"
                );
                Log("Charge moves and deforms, seek reproduces local pose");
                var clock = System.Diagnostics.Stopwatch.StartNew();
                double before = seek.Value;
                int ticks = 0;
                void CountFrame(object? sender, EventArgs args) => ticks++;
                seek.ValueChanged += CountFrame;
                playback.Play(true);
                await Task.Delay(1200, token);
                playback.Play(false);
                seek.ValueChanged -= CountFrame;
                double advanced = seek.Value - before;
                Log(
                    $"Playback advanced {advanced:F1} frames in {clock.Elapsed.TotalSeconds:F2}s, {ticks} updates"
                );
                Require(
                    ticks >= 2
                        && advanced > 5
                        && Math.Abs(advanced - clock.Elapsed.TotalSeconds * CutsceneSequence.FramesPerSecond)
                            < 12,
                    "Playback clock stalled"
                );
                Require(
                    view.Batches.Where(b => b.Cast == performer)
                        .Where((batch, index) => !reference[index].SequenceEqual(batch.Vertices))
                        .Any(),
                    "Playback did not animate"
                );
                await Task.Delay(100, token);
                Require(Math.Abs(seek.Value - before - advanced) < 1e-6, "Pause did not hold");
                var sound = await CutsceneAudio.Decode(local.Packs, sample.Tracks.Sounds.First(), token);
                var mixer = new CutsceneMixer(sound.Cue.Start - 1);
                var output = new short[CutsceneMixer.SampleRate];
                mixer.Render([sound], null, output);
                int lead = 2 * CutsceneMixer.SampleRate / CutsceneSequence.FramesPerSecond;
                Require(
                    output.Take(lead).All(value => value == 0) && output.Skip(lead).Any(value => value != 0),
                    "Audio onset"
                );
                var replay = new short[output.Length - lead];
                new CutsceneMixer(sound.Cue.Start).Render([sound], null, replay);
                Require(replay.SequenceEqual(output.Skip(lead)), "Audio seek changed samples");
                Log("SCD onset and seek match");
            }
            if (input.EndsWith("/manfst00000.cutb", StringComparison.OrdinalIgnoreCase))
            {
                Require(
                    sample.UsesControlGraph
                        && sample.Shots.First().Start
                            == sample.Segments.First(segment => segment.Duration == 1345).Start,
                    "Opening camera and motion detached"
                );
                Require(sample.Tracks.Sounds.First().Start < sample.Shots[8].Start, "Detached sound bank");
                var authored = sample.Tracks.Motions.First(m => m.Name == "b_manfst00000_16a");
                var performer = cast.Single(item => item.ActorId == authored.Participant);
                Require(performer.Animation?.BodyCueCount > 1, "Dedicated cutscene PAP missing");
                seek.Value = authored.Start + 62;
                var vertices = view.Batches[performer.FirstBatch].Vertices;
                var reference = vertices.ToArray();
                seek.Value = authored.Start + 80;
                Require(!reference.SequenceEqual(vertices), "Stationary cutscene PAP");
                seek.Value = authored.Start + 62;
                Require(reference.SequenceEqual(vertices), "Dedicated PAP seek");
                Require(
                    view.Model!.Points.Count(point => point.AutoPlay) >= 2 && view.SkyState != null,
                    "VFX-only stage discarded"
                );
                Log("Dedicated body pose changes and re-seeks");
                Pictures.SavePng(
                    await view.Capture().WaitAsync(TimeSpan.FromSeconds(15)),
                    Path.Combine(scratch, "story-actor.png")
                );
            }
            if (!fromClient && sample.LevelPath?.EndsWith("/f1f3.lvb") == true && sample.Duration == 1080)
            {
                var profiles = view.Model!.WeatherData!.Weather;
                var skyPaths = profiles.Select(w => w.SkyPath()).OfType<string>().Distinct().ToArray();
                Require(profiles.Length == 7 && skyPaths.Length == 6, "Weather and skies");
                foreach (string sky in skyPaths)
                {
                    var texture = TextureDecoder.Open(local.Packs.GetFile(sky), sky);
                    Require(texture != null, "Missing " + sky);
                    _ = TextureDecoder.Decode(texture!, 128, token);
                    if (texture!.Depth > 1)
                    {
                        Require(texture.Layers(0) == texture.Depth, "Sky volume depth");
                        _ = TextureDecoder.Subresource(texture, 0, texture.Depth - 1, 128, token);
                    }
                }
                Log($"Weather {profiles.Length}, decoded skies {skyPaths.Length}");
                // The resident idle and neutral face live outside this cut's resource list.
                // Require every authored cue in this fixture to bind, including those banks.
                int bodyCues = sample.Tracks.Motions.Count(motion => !motion.Face);
                int facialCues = sample.Tracks.Motions.Count(motion => motion.Face);
                // The other two participants use m9994. Keep their transforms for
                // effect placement without drawing either unit cube.
                Require(
                    sample.Participants.Count(participant =>
                        participant.Instance?.Data is LayerData.HelperObject { Kind: 4, BaseId: 1003223 }
                    ) == 2
                        && cast is [{ ActorId: 4278190082u }],
                    "Unexpected visible cast or missing anchors"
                );
                Require(bodyCues == 6 && facialCues == 6, "Fixture cues");
                Require(cast.Sum(actor => actor.Animation?.ClipCount ?? 0) == bodyCues, "Body binding");
                Require(
                    cast.Sum(actor => actor.Animation?.ExpressionCount ?? 0) == facialCues,
                    "Face binding"
                );
                var empty = sample.Tracks.Sounds.Single();
                var scd = new SaintCoinach.Sound.ScdFile(local.Packs.GetFile(empty.Path));
                Log($"SCD slot {empty.Entry}   {scd.EntryHeaders[empty.Entry].DataSize} bytes");
                if (scd.Entries[empty.Entry] == null)
                {
                    try
                    {
                        await CutsceneAudio.Decode(local.Packs, empty, token);
                        throw new Exception("Empty entry accepted");
                    }
                    catch (InvalidDataException) { }
                }
                seek.Value = 250;
                Log($"VFX active {view.CutsceneEffects!.At(250).Count()}");
                Require(view.CutsceneEffects.At(250).Any(), "Missing effect");
                Require(
                    !view.CutsceneEffects.At(150).Any() && !view.CutsceneEffects.At(sample.Duration).Any(),
                    "Effect lifetime"
                );
                seek.Value = 380;
                var actor = cast.Single(a => a.Animation != null);
                Require(actor.Animation!.ExpressionCount > 0, "No face track");
                var vertices = view.Batches[actor.FirstBatch].Vertices;
                var reference = vertices.ToArray();
                seek.Value = 420;
                Require(!vertices.SequenceEqual(reference), "Static motion");
                seek.Value = 380;
                Require(vertices.SequenceEqual(reference), "Motion seek");
            }
            seek.Value = 0;
            var intro = await view.Capture().WaitAsync(TimeSpan.FromSeconds(12));
            Pictures.SavePng(intro, Path.Combine(scratch, "cut-intro.png"));
            Require(intro.Bgra.Distinct().Count() > 8, "Empty lead-in");
            foreach (
                var shot in fromClient
                    ? sample.Shots.Where((_, index) => index % Math.Max(1, sample.Shots.Length / 6) == 0)
                    : sample.Shots
            )
            {
                foreach (int delta in new[] { -1, 0, 1 })
                {
                    seek.Value = shot.Start + delta;
                    if (view.Lens == null)
                    {
                        Require(shot == sample.Shots[0] && delta == -1, "Inactive shot");
                        continue;
                    }
                    var image = await view.Capture().WaitAsync(TimeSpan.FromSeconds(10));
                    if (delta == 0 && fromClient)
                    {
                        Pictures.SavePng(image, Path.Combine(scratch, $"shot-{shot.Start}.png"));
                        if (Environment.GetCommandLineArgs().Contains("--check-depth"))
                            await CheckShotStability(view, shot.Start);
                    }
                    Log(
                        $"Frame {seek.Value}   {image.Width} x {image.Height}   {image.Bgra.Distinct().Count()} values"
                    );
                    Require(image.Bgra.Distinct().Count() > 8, "Empty camera image");
                }
            }
        }
        finally
        {
            host.Close();
        }
        Log("Cutscene OK");
    }

    async Task CheckShotStability(GpuView view, double shot)
    {
        var lens = view.Lens ?? throw new InvalidOperationException("Missing shot camera");
        try
        {
            for (int step = 1; step <= 4; step++)
            {
                // A streaming texture upgrade is a real image change. Compare
                // only frames drawn with the same set of background batches.
                var previous = view.Lens;
                for (int attempt = 0; ; attempt++)
                {
                    Require(attempt < 20, "Background is still changing");
                    view.Lens = previous;
                    var batches = view.Batches;
                    var before = await view.Capture().WaitAsync(TimeSpan.FromSeconds(10));
                    view.Lens = lens with
                    {
                        Forward = System.Numerics.Vector3.Normalize(
                            lens.Forward + lens.Up * (step * .00001f)
                        ),
                    };
                    var next = await view.Capture().WaitAsync(TimeSpan.FromSeconds(10));
                    if (view.Batches != batches)
                    {
                        Log($"Shot {shot} background refreshed, resampling");
                        continue;
                    }
                    int changes = 0;
                    for (int index = 1; index < next.Bgra.Length; index += 4)
                        if (Math.Abs(next.Bgra[index] - before.Bgra[index]) > 24)
                            changes++;
                    Log($"Depth shot {shot} step {step} changed {changes}");
                    Require(
                        changes < next.Width * next.Height * .005,
                        "Large material change on a subpixel camera turn"
                    );
                    break;
                }
            }
        }
        finally
        {
            view.Lens = lens;
        }
    }
}
