using System.Diagnostics;
using Godbert.Controls;
using Godbert.Explorer;
using Godbert.Studio.Rendering;
using Godbert.Workspace;

namespace Godbert.Studio.Animation;

sealed partial class CutscenePlayback : UserControl, IDisposable
{
    readonly GpuView gpu = new() { Pose = Camera.Default, IsVisible = false };
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(16) };
    readonly Stopwatch watch = new();
    readonly CancellationTokenSource lifetime;
    readonly TextBlock status = CreateLabel(),
        frameInfo = CreateLabel();
    readonly TextBlock subtitle = CreateLabel();
    readonly CheckBox captions = new() { Content = UiText.Cutscene_Subtitles, IsChecked = true };
    readonly Language language;
    readonly PreviewVolume audio = new();
    readonly Grid metadata;
    public bool ShowingMetadata => metadata.IsVisible;

    public void ToggleMetadata()
    {
        metadata.IsVisible = !metadata.IsVisible;
        if (ShowingMetadata)
            Play(false);
    }

    CancellationTokenSource? audioStream;
    volatile CutsceneAudio[] sounds = [];
    bool normalSpeed = true;
    volatile CutsceneAudio? music;
    int musicRequest;
    bool hasMusicOptions;

    bool ticking;
    Dictionary<string, string> dialogue = [];
    readonly Slider seek = new() { Name = "PlaybackSeek", Minimum = 0 };
    readonly Button play;
    readonly CutsceneSequence sequence;
    CastPose[] cast = [];
    bool started;
    readonly string source;

    internal void CopyPositionFrom(CutscenePlayback current)
    {
        seek.Value = current.seek.Value;
        captions.IsChecked = current.captions.IsChecked;
        audio.CopyFrom(current.audio);
        metadata.IsVisible = current.ShowingMetadata;
    }

    readonly LoadingLayer backgroundLoading = new();

    public CutscenePlayback(
        Session session,
        CutsceneSequence sequence,
        CancellationToken token,
        CharacterPreset? player = null,
        string sourcePath = "",
        Action<string, int>? openRow = null,
        Action<string>? reportStatus = null
    )
    {
        this.sequence = sequence;
        status.PropertyChanged += (_, change) =>
        {
            if (change.Property == TextBlock.TextProperty && IsEffectivelyVisible)
                reportStatus?.Invoke(status.Text ?? "");
        };
        source = sourcePath;

        language = session.Language;
        captions.IsVisible = sequence.Tracks.Lines.Length > 0;
        captions.IsCheckedChanged += (_, _) => RenderFrame();
        lifetime = CancellationTokenSource.CreateLinkedTokenSource(token);
        var rate = CreateComboBox(new[] { "0.25×", "0.5×", "1×", "2×" }, 2);
        play = Glyph.Button("\uF04B", UiText.Common_Play, () => Play(!timer.IsEnabled && !waitingToPlay));
        PlaybackShortcut.Register(play);
        seek.Maximum = Math.Max(1, sequence.Duration);
        seek.ValueChanged += (_, _) =>
        {
            if (!ticking && timer.IsEnabled)
                Play(false);
            RenderFrame();
        };
        rate.SelectionChanged += (_, _) =>
        {
            normalSpeed = rate.SelectedIndex == 2;
            SyncAudio();
        };
        audio.Changed += SyncAudio;
        seek.PointerPressed += (_, _) => Play(false);
        timer.Tick += (_, _) =>
        {
            if (lifetime.IsCancellationRequested || !IsEffectivelyVisible)
            {
                Play(false);
                return;
            }
            double dt = watch.Elapsed.TotalSeconds;
            watch.Restart();
            ticking = true;
            try
            {
                seek.Value = Math.Min(
                    sequence.Duration,
                    seek.Value + dt * CutsceneSequence.FramesPerSecond * Math.Pow(2, rate.SelectedIndex - 2)
                );
            }
            finally
            {
                ticking = false;
            }
            if (seek.Value >= sequence.Duration)
                Play(false);
        };
        var shots = new ComboBox
        {
            PlaceholderText = UiText.Cutscene_Shots,
            MinWidth = 110,
            ItemsSource = sequence
                .Shots.Select(s =>
                    string.Format(
                        UiText.Cutscene_ShotFrame,
                        s.Start,
                        (s.Command.Instruction as TimelineCommand.Camera)?.Name
                    )
                )
                .ToArray(),
        };
        shots.SelectionChanged += (_, _) =>
        {
            if (shots.SelectedIndex < 0)
                return;
            Play(false);
            seek.Value = sequence.Shots[shots.SelectedIndex].Start;
        };
        var stage = new Grid
        {
            ClipToBounds = true,
            Background = Brushes.Black,
            Children = { gpu },
        };
        subtitle.HorizontalAlignment = HorizontalAlignment.Center;
        subtitle.VerticalAlignment = VerticalAlignment.Bottom;
        subtitle.TextWrapping = TextWrapping.Wrap;
        subtitle.Background = new SolidColorBrush(Color.FromArgb(190, 0, 0, 0));
        subtitle.Foreground = Brushes.White;
        subtitle.Margin = new Thickness(14);
        stage.Children.Add(subtitle);
        stage.Children.Add(backgroundLoading);
        gpu.HorizontalAlignment = HorizontalAlignment.Center;
        gpu.VerticalAlignment = VerticalAlignment.Center;
        stage.SizeChanged += (_, e) =>
        {
            gpu.Width = Math.Min(e.NewSize.Width, e.NewSize.Height * 16 / 9);
            gpu.Height = gpu.Width * 9 / 16;
            gpu.RequestNextFrameRendering();
        };
        gpu.Failed = reason => status.Text = reason;
        static string StatusLabel(CutsceneCommandKind status) =>
            status switch
            {
                CutsceneCommandKind.MissingActor => UiText.Cutscene_MissingActor,
                CutsceneCommandKind.UnknownLayout => UiText.Cutscene_UnknownLayout,
                CutsceneCommandKind.Unreachable => UiText.Cutscene_Unreachable,
                CutsceneCommandKind.Unhandled => UiText.Cutscene_NoPlaybackHandler,
                CutsceneCommandKind.UnresolvedCondition => UiText.Cutscene_ConditionPending,
                CutsceneCommandKind.Scene => UiText.Cutscene_SceneTrack,
                CutsceneCommandKind.Placement => UiText.Cutscene_PlacementTrack,
                CutsceneCommandKind.Resource => UiText.Cutscene_ResourceTrack,
                _ => status.ToString(),
            };
        var details = CreateOutputBox();
        details.Text =
            string.Format(UiText.Cutscene_Origin, sequence.LevelPath, sequence.Scene?.Origin, sequence.Sheet)
            + string.Join(
                "\n",
                sequence
                    .Segments.Select(s =>
                        string.Format(UiText.Cutscene_NodeTiming, s.Node, s.Start, s.Duration)
                        + (s.ConditionalPreview ? UiText.Cutscene_ConditionalPreview : "")
                    )
                    .Concat(
                        sequence.TimelineErrors.Select(error =>
                            string.Format(
                                UiText.Cutscene_InvalidTimeline,
                                error.Node,
                                error.Offset,
                                error.Reason
                            )
                        )
                    )
                    .Concat(
                        sequence
                            .Commands.GroupBy(c => c.Status)
                            .Select(g => $"{StatusLabel(g.Key)}   {g.Count()}")
                    )
                    .Concat(
                        sequence
                            .Commands.Where(c =>
                                c.Conditional > 0
                                || c.Status
                                    is CutsceneCommandKind.MissingActor
                                        or CutsceneCommandKind.UnknownLayout
                                        or CutsceneCommandKind.Unreachable
                                        or CutsceneCommandKind.Unhandled
                            )
                            .Select(c =>
                                string.Format(
                                    UiText.Cutscene_CommandDetails,
                                    c.Node,
                                    c.Offset,
                                    c.Tag,
                                    StatusLabel(c.Status),
                                    c.Conditional,
                                    c.References
                                )
                            )
                    )
                    .Concat(sequence.Participants.Select(a => $"#{a.Id}   {a.Name}   {a.Position}"))
                    .Concat(sequence.Resources.Select(r => r.Path))
            );
        var quests = new StackPanel { Spacing = 4 };
        var related = new Expander
        {
            IsVisible = false,
            IsExpanded = true,
            Content = new ScrollViewer { MaxHeight = 180, Content = quests },
        };
        var summary = string.Format(
            UiText.Cutscene_SegmentsShotsParticipantsResources,
            sequence.Segments.Length,
            sequence.Shots.Length,
            sequence.Participants.Length,
            sequence.Resources.Length
        );
        metadata = GridWithRows("Auto,Auto,*", related, CreateLabel(summary), details);
        metadata.IsVisible = false;
        rate.VerticalAlignment =
            shots.VerticalAlignment =
            captions.VerticalAlignment =
                VerticalAlignment.Center;
        var replay = Glyph.Button(
            "\uF2F9",
            UiText.Cutscene_Replay,
            () =>
            {
                Play(false);
                seek.Value = 0;
                Play(true);
            }
        );
        var transport = GridWithColumns(
            "Auto,Auto,Auto,*,Auto,Auto,Auto",
            play,
            replay,
            rate,
            seek,
            shots,
            captions,
            audio
        );
        var preview = GridWithRows("*,Auto,Auto", stage, frameInfo, transport);
        metadata.PropertyChanged += (_, change) =>
        {
            if (change.Property == IsVisibleProperty)
                preview.IsVisible = !ShowingMetadata;
        };
        var pages = new Grid { Children = { preview, metadata } };
        Content = reportStatus == null ? GridWithRows("*,Auto", pages, status) : pages;
        RenderFrame();
        Loaded += async (_, _) =>
        {
            if (started || lifetime.IsCancellationRequested)
                return;
            started = true;
            if (openRow != null && sourcePath.Length > 0)
                _ = ShowRelatedRows(session, quests, related, openRow, lifetime.Token);
            await LoadScene(
                session,
                lifetime.Token,
                player?.Copy() ?? new CharacterPreset(),
                details,
                sourcePath
            );
        };
        Unloaded += (_, _) => Play(false);
    }

    async Task ShowRelatedRows(
        Session session,
        StackPanel quests,
        Expander related,
        Action<string, int> navigate,
        CancellationToken token
    )
    {
        try
        {
            var index = await session.QuestCutscenes(token);
            token.ThrowIfCancellationRequested();
            foreach (var link in index.ByPath[source].DistinctBy(item => item.QuestId))
                quests.Children.Add(
                    CreateButton(
                        $"#{link.QuestId}   {link.QuestName}",
                        () => navigate(nameof(Xiv.Quest), link.QuestId)
                    )
                );
            int count = quests.Children.Count;
            var characters = await Task.Run(
                () => CutsceneCast.Characters(sequence, session.GameData).ToArray(),
                token
            );
            token.ThrowIfCancellationRequested();
            foreach (var actor in characters)
            {
                string title = $"#{actor.ActorId}   {actor.Name}";
                if (actor.ResidentId is int npc)
                    quests.Children.Add(
                        CreateButton($"{title}   ENpcBase/{npc}", () => navigate(nameof(Xiv.ENpcBase), npc))
                    );
                else if (actor.BattleNpcId is int enemy)
                    quests.Children.Add(
                        CreateButton(
                            $"{title}   BNpcBase/{enemy}",
                            () => navigate(nameof(Xiv.BNpcBase), enemy)
                        )
                    );
                else
                    quests.Children.Add(
                        CreateLabel(
                            title
                                + "   "
                                + (
                                    actor.Player ? UiText.Cutscene_Player
                                    : actor.StandIn ? UiText.Cutscene_StandIn
                                    : ""
                                )
                        )
                    );
            }
            related.Header = string.Format(UiText.Cutscene_RelatedQuests, count, characters.Length);
            if (index.SkippedRows > 0)
                quests.Children.Add(
                    CreateLabel(string.Format(UiText.Cutscene_LookupPartial, index.SkippedRows))
                );
            related.IsVisible = quests.Children.Count > 0;
            var tracks = await Task.Run(() => index.MusicFor(session.GameData, source).ToArray(), token);
            token.ThrowIfCancellationRequested();
            if (tracks.Length > 0)
            {
                hasMusicOptions = true;
                audio.IsVisible = audio.IsEnabled = true;
                var selector = CreateComboBox(
                    new[] { UiText.Cutscene_MusicOff }
                        .Concat(
                            tracks.Select(track => $"#{track.QuestId}   {track.Instruction}   {track.Path}")
                        )
                        .ToArray(),
                    0
                );
                selector.SelectionChanged += async (_, _) =>
                    await SelectMusic(session, tracks.ElementAtOrDefault(selector.SelectedIndex - 1), token);
                quests.Children.Insert(
                    0,
                    GridWithColumns("Auto,*", CreateLabel(UiText.Cutscene_QuestMusic), selector)
                );
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Settings.Log(error.Message);
            related.Header = UiText.Cutscene_LookupFailed;
            related.IsVisible = true;
        }
    }

    async Task LoadScene(
        Session session,
        CancellationToken token,
        CharacterPreset? player,
        TextBox details,
        string sourcePath
    )
    {
        var path = sequence.LevelPath ?? UiText.Cutscene_NoLevel;
        status.Text = string.Format(UiText.Common_LoadingItem, path);
        try
        {
            var report = new List<string>();
            var actorLog = new List<string>();
            var effectLog = new List<string>();
            var soundLog = new List<string>();
            var soundBank = LoadSounds(session, sourcePath, player, soundLog, token);
            var background = LoadBackground(session, path, report, token);
            var performers = Task.Run(
                () =>
                {
                    var all = new List<GpuBatch>();
                    var actors = new List<CastPose>();
                    var animations = new CutsceneAnimations(session.Packs, sequence, token, actorLog.Add);
                    var prepared = new Dictionary<Scene, GpuBatch[]>();
                    int remaining = 1_500_000;
                    foreach (var instance in CutsceneCast.Resolve(sequence, session.GameData, player, token))
                    {
                        string label = $"#{instance.Participant.Id}   {instance.Source}";
                        if (instance.Model is not { } template)
                        {
                            actorLog.Add(label + "   " + instance.Warning);
                            continue;
                        }
                        if (instance.IsAnchorOnly)
                        {
                            actorLog.Add(label);
                            continue;
                        }
                        if (template.Triangles > remaining)
                        {
                            actorLog.Add(string.Format(UiText.Cutscene_OverSceneBudget, label));
                            continue;
                        }
                        Motion? motion = null;
                        try
                        {
                            motion = animations.Bind(instance, token, actorLog.Add);
                        }
                        catch (Exception e)
                            when (e is not (OperationCanceledException or OutOfMemoryException))
                        {
                            actorLog.Add(label + "   " + e.Message);
                        }
                        if (motion != null)
                            template = motion.Scene;
                        remaining -= template.Triangles;
                        if (!prepared.TryGetValue(template, out var meshes))
                            prepared[template] = meshes = GpuBatch.Prepare(template, token);
                        var pose = new CastPose(instance.Participant, motion, all.Count);
                        actors.Add(pose);
                        all.AddRange(meshes.Select(m => m with { Cast = pose }));
                        actorLog.Add(label);
                    }

                    return (Actors: actors.ToArray(), Batches: all.ToArray());
                },
                token
            );
            var effectsTask = Task.Run(
                () => new CutsceneEffects(session.Packs, sequence, token, effectLog.Add),
                token
            );
            var captionsTask = Task.Run(
                () => sequence.Tracks.Dialogue(session.GameData.In(language), token),
                token
            );
            try
            {
                dialogue = await captionsTask;
            }
            catch (Exception error) when (error is not (OperationCanceledException or OutOfMemoryException))
            {
                details.Text = error.Message + "\n" + details.Text;
            }
            await Task.WhenAll(background, performers, effectsTask);
            token.ThrowIfCancellationRequested();
            var effects = await effectsTask;
            (cast, actorBatches) = await performers;
            report.AddRange(actorLog);
            report.AddRange(effectLog);
            audio.IsEnabled = hasMusicOptions || sounds.Length != 0;
            details.Text = string.Join("\n", report) + "\n" + details.Text;
            foreach (var actor in cast)
                if (actor.Animation != null)
                    effects.BindActor(actor.ActorId, actor.Animation);
            gpu.CutsceneEffects = effects;
            gpu.Model ??= new Scene();
            RefreshBatches();
            status.Text = path + string.Format(UiText.Cutscene_CastModels, cast.Length) + gpu.Model.Summary;
            if (!HasStage)
                status.Text = path + UiText.Cutscene_NoDrawableMapOrCast + string.Join(" / ", report.Take(3));
            Ready = HasStage;
            RenderFrame();
            if (waitingToPlay)
                Play(Ready);
            play.IsEnabled = Ready;
            await soundBank;
            token.ThrowIfCancellationRequested();
            if (soundLog.Count > 0)
                details.Text += "\n" + string.Join("\n", soundLog) + "\n";
            audio.IsVisible = hasMusicOptions || sounds.Length != 0;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (!token.IsCancellationRequested)
                status.Text = path + "   ·   " + ex.Message;
        }
    }

    bool HasStage =>
        gpu.Batches.Length > 0
        || gpu.SkyState != null
        || gpu.Model is { IsTerrain: true } stage && stage.Points.Any(point => point.AutoPlay)
        || gpu.CutsceneEffects != null && sequence.Tracks.Effects.Length > 0;

    void RenderFrame()
    {
        if (lifetime.IsCancellationRequested)
            return;
        float frame = (float)seek.Value;
        subtitle.Text =
            captions.IsChecked == true && sequence.Tracks.LineAt(frame, language) is { } line
                ? $"{line.Speaker}   {dialogue.GetValueOrDefault(line.Key) ?? line.Key}"
                : "";
        foreach (var pose in cast)
        {
            pose.Sample(sequence, frame);
            gpu.UpdateActor(pose);
        }
        gpu.SceneTime = gpu.FxTime = frame / CutsceneSequence.FramesPerSecond;
        gpu.Lens = sequence.PreviewCamera(
            frame,
            out var cameraSource,
            (actor, point, time) =>
                cast.FirstOrDefault(pose => pose.ActorId == actor)?.Animation?.CameraAnchor(point, time)
        );
        gpu.StreamingOrigin = sequence.Tracks.StreamingOriginAt(frame);
        gpu.UpdateWorld(lifetime.Token);
        StreamBackground(lifetime.Token);
        gpu.IsVisible = gpu.Model != null && HasStage;
        frameInfo.Text =
            string.Format(UiText.Cutscene_PlaybackFrame, frame, sequence.Duration)
            + (
                gpu.Lens is { } lens
                    ? string.Format(
                        UiText.Cutscene_CameraFieldOfView,
                        cameraSource,
                        lens.VerticalFov * 180 / Math.PI,
                        lens.Eye
                    )
                    : UiText.Cutscene_NoActiveCamera
            );
        if (gpu.IsVisible)
            gpu.RequestNextFrameRendering();
        SyncAudio();
    }

    async Task SelectMusic(Session session, Xiv.QuestMusic? choice, CancellationToken token)
    {
        int request = ++musicRequest;
        music = null;
        SyncAudio();
        if (choice == null || token.IsCancellationRequested)
            return;
        try
        {
            var clip = await Task.Run(
                () => CutsceneAudio.Decode(session.Packs, new CutsceneSound(0, choice.Path, 0), token),
                token
            );
            if (request != musicRequest || token.IsCancellationRequested)
                return;
            music = clip;
            SyncAudio();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            if (request == musicRequest && !token.IsCancellationRequested)
                status.Text = error.Message;
        }
    }

    async Task LoadSounds(
        Session session,
        string sourcePath,
        CharacterPreset? player,
        List<string> report,
        CancellationToken token
    )
    {
        // Do not hold the first image behind the sound bank. Reuse decodes across repeated cues.
        var cues = await Task.Run(
            () =>
                sequence
                    .Tracks.Audio(session.Packs, sourcePath, language, player?.Gender == 1)
                    .Distinct()
                    .OrderBy(c => c.Start)
                    .ToArray(),
            token
        );
        var decoded = new Dictionary<(string, int), CutsceneAudio>();
        long bytes = 0;
        foreach (var cue in cues)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var key = (cue.Path, cue.Entry);
                if (!decoded.TryGetValue(key, out var clip))
                {
                    clip = await Task.Run(() => CutsceneAudio.Decode(session.Packs, cue, token), token);
                    token.ThrowIfCancellationRequested();
                    bytes += clip.Pcm.Length;
                    if (bytes > 128L << 20)
                    {
                        report.Add(UiText.Cutscene_AudioPreviewLimitReached);
                        break;
                    }
                    decoded.Add(key, clip);
                }
                var instance = clip with { Cue = cue, End = cue.Start + (clip.End - clip.Cue.Start) };
                sounds = [.. sounds, instance];
                audio.IsEnabled = true;
                if (timer.IsEnabled)
                    SyncAudio();
            }
            catch (Exception e) when (e is not (OperationCanceledException or OutOfMemoryException))
            {
                report.Add(cue.Path + "   " + e.Message);
            }
        }
    }

    void SyncAudio()
    {
        if (
            !timer.IsEnabled
            || !normalSpeed
            || !audio.Audible
            || lifetime.IsCancellationRequested
            || (music == null && sounds.Length == 0)
        )
        {
            audioStream?.Cancel();
            audioStream = null;
            return;
        }
        if (audioStream != null)
            return;
        audioStream = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        _ = PlayAudio(audioStream, seek.Value);
    }

    async Task PlayAudio(CancellationTokenSource stream, double startFrame)
    {
        using (stream)
        {
            try
            {
                var mixer = new CutsceneMixer(startFrame);
                await Task.Run(
                    () =>
                        AudioPreview.StreamStereo(
                            CutsceneMixer.SampleRate,
                            960,
                            block =>
                            {
                                mixer.Render(sounds, music, block);
                                audio.Apply(block);
                            },
                            stream.Token
                        ),
                    stream.Token
                );
            }
            catch (OperationCanceledException) when (stream.IsCancellationRequested) { }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                if (audioStream == stream && !stream.IsCancellationRequested)
                {
                    audio.SetMuted(true);
                    status.Text = error.Message;
                }
            }
            finally
            {
                if (audioStream == stream)
                    audioStream = null;
            }
        }
    }

    internal void Play(bool run)
    {
        waitingToPlay = run && !Ready && !lifetime.IsCancellationRequested;
        if (waitingToPlay)
        {
            Glyph.Set(play, "\uF04C", UiText.Common_Pause);
            return;
        }
        if (run && sequence.Duration > 0 && !lifetime.IsCancellationRequested)
        {
            if (seek.Value >= sequence.Duration)
                seek.Value = 0;
            Glyph.Set(play, "\uF04C", UiText.Common_Pause);
            watch.Restart();
            timer.Start();
        }
        else
        {
            timer.Stop();
            watch.Stop();
            Glyph.Set(play, "\uF04B", UiText.Common_Play);
        }
        SyncAudio();
    }

    public void Dispose()
    {
        Play(false);
        sounds = [];
        music = null;
        lifetime.Cancel();
        lifetime.Dispose();
        gpu.ClearWorld();
        gpu.Model = null;
        gpu.Batches = [];
        gpu.CutsceneEffects = null;
        cast = [];
        actorBatches = backgroundBatches = [];
        detail = null;
    }
}
