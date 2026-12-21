using System.Diagnostics;
using Godbert.Controls;
using Godbert.Explorer;
using Godbert.Studio.Rendering;
using Godbert.Studio.Viewport;
using Godbert.Workspace;

namespace Godbert.Studio.Animation;

sealed partial class PlaybackPanel : UserControl, IDisposable
{
    readonly GpuView gpu = new() { Pose = Camera.Default };
    readonly TextBlock status = CreateLabel(),
        clock = CreateLabel();
    readonly Slider seek = new()
    {
        Name = "PlaybackSeek",
        Minimum = 0,
        Maximum = 1,
    };
    readonly ComboBox rate = CreateComboBox(new[] { "0.25×", "0.5×", "1×", "2×" }, 2);
    readonly CheckBox repeat = new() { Content = UiText.Playback_Loop, IsChecked = true };
    readonly Button toggle;
    readonly LoadingLayer loading = new();

    enum PlaybackAction
    {
        Play,
        Pause,
        Restart,
    }

    static void SetPlaybackIcon(Button button, PlaybackAction action)
    {
        var (label, shape) = action switch
        {
            PlaybackAction.Play => (UiText.Common_Play, "M3 1 L15 8 L3 15 Z"),
            PlaybackAction.Pause => (UiText.Common_Pause, "M2 1 H6 V15 H2 Z M10 1 H14 V15 H10 Z"),
            PlaybackAction.Restart => (
                UiText.Common_Restart,
                "M1 1 L3.2 3.2 A7 7 0 1 1 1 10 L3.2 10 A5 5 0 1 0 4.6 4.6 L7 7 H1 Z"
            ),
            _ => throw new ArgumentOutOfRangeException(nameof(action)),
        };
        button.Content = new PathIcon
        {
            Data = Geometry.Parse(shape),
            Width = 14,
            Height = 14,
        };
        ToolTip.SetTip(button, label);
        Avalonia.Automation.AutomationProperties.SetName(button, label);
    }

    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(33) };
    readonly Stopwatch watch = new();
    readonly CancellationTokenSource lifetime = new();
    readonly TextBox mdl = CreateTextBox(UiText.Playback_MDLGamePathsSeparatedBy),
        sklb = CreateTextBox(UiText.Playback_SkeletonPath);
    readonly ComboBox rider = new() { IsVisible = false, MaxWidth = 210 };
    readonly Session? riderGame;
    readonly int? monsterRow;
    readonly ComboBox seats = new() { IsVisible = false, MinWidth = 96 };
    readonly Dictionary<int, CharacterPreset> passengers = [];
    bool changingSeat;
    readonly ComboBox clips = new() { MinWidth = 120, MaxWidth = 220 };
    readonly SC.PackCollection packs;
    readonly byte[] data;
    readonly bool pap;
    readonly (string Skeleton, string Model) defaults;
    EffectTimeline schedule = new([], 0, 30);
    float targetDistance = 5;
    readonly StudioClip[]? sequence;
    int linkedClip;
    float fps = 30;
    readonly MotionTiming? firstTiming;
    readonly VisibilityCue[] visibility;
    readonly int timelineOrigin;

    internal void SeekFrame(float frame)
    {
        Play(false);
        seek.Value = Math.Clamp(
            seek.Value + (frame - schedule.LocalFrame((float)seek.Value)) / fps,
            0,
            seek.Maximum
        );
        Draw();
    }

    internal int MotionCount => motion?.ClipCount ?? 0;
    internal int MotionIndex => motion?.CurrentClip ?? 0;

    internal float EndTime() => schedule.EndTime(motion?.Duration ?? 0, ReactionDuration, gpu.TargetSpan > 0);

    int layerVersion;
    readonly CharacterModel? character;
    Motion? motion;
    Effect? effect;
    CameraTools? cameraTools;
    float zoom = 1;
    bool busy;
    GpuBatch[] actorBatches = [];
    EffectPose? targetPose;
    Motion? targetMotion;
    internal IReadOnlyList<int> Impacts => schedule.Impacts;
    internal Motion? TargetMotion => targetMotion;
    internal float ReactionDuration => targetMotion?.ReactionDuration ?? 0;
    Scene? targetScene;
    GpuBatch[] targetBatches = [];
    float placedAt;

    void PositionTarget()
    {
        float z = gpu.TargetSpan;
        if (motion == null)
            return;
        if (z == 0 || targetScene == null)
        {
            gpu.Batches = actorBatches;
            gpu.TargetSize = 0;
            return;
        }
        if (z != placedAt)
        {
            foreach (var b in targetBatches)
                for (int i = 2; i < b.Vertices.Length; i += b.Stride)
                    b.Vertices[i] += z - placedAt;
            placedAt = z;
        }
        gpu.TargetSize = targetScene.Diameter;
        gpu.Batches = [.. actorBatches, .. targetBatches];
    }

    internal async Task SetTarget(Session game, object? choice)
    {
        var ct = lifetime.Token;
        if (choice == null)
        {
            targetMotion = null;
            targetPose = null;
            targetScene = null;
            targetBatches = [];
        }
        else
        {
            // Enumerated on the loader thread only when resident clips are incomplete.
            IEnumerable<PapFile.MonsterAnimation> Fallback(Xiv.ModelChara m)
            {
                IEnumerable<PapFile.MonsterAnimation> clips = [];
                try
                {
                    clips = game.MonsterAnimations()
                        .WaitAsync(ct)
                        .GetAwaiter()
                        .GetResult()[m.Model]
                        .OrderByDescending(x => x.Variant == m.Base);
                }
                catch (Exception e) when (e is not (OperationCanceledException or OutOfMemoryException))
                {
                    Settings.Log(e.Message);
                }
                foreach (var clip in clips)
                    yield return clip;
            }
            var loaded = await Task.Run(
                () =>
                {
                    Scene scene;
                    string skeleton;
                    Motion? idle = null;
                    if (choice is CharacterPreset preset)
                    {
                        var model = new CharacterBuilder(game.GameData).Resolve(preset, ct);
                        skeleton = model.Skeleton;
                        idle = Motion.TargetIdle(packs, skeleton, model.Paths, ct, model, null, []);
                        scene = idle?.Scene ?? model.Preview(packs, ct);
                    }
                    else if (choice is Xiv.ModelChara monster)
                    {
                        skeleton = Motion.MonsterSkeleton(monster.Model);
                        if (monster.OpenModel() is { } resolved)
                            idle = Motion.TargetIdle(
                                packs,
                                skeleton,
                                resolved.File.Path,
                                ct,
                                null,
                                resolved.Variant,
                                Fallback(monster)
                            );
                        scene = idle?.Scene ?? Scene.FromCharacter(packs, monster, null, ct);
                    }
                    else
                        throw new ArgumentException(UiText.Playback_UnknownTarget);
                    if (scene.Parts.Count == 0)
                        throw new InvalidDataException(UiText.Playback_TargetModelUnavailable);
                    var pose = EffectPose.Target(packs, skeleton, scene);
                    var batches = GpuBatch
                        .Prepare(scene, ct)
                        .Select(b => b with { IsTarget = true })
                        .ToArray();
                    foreach (var b in batches)
                        for (int i = 0; i < b.Vertices.Length; i += b.Stride)
                        {
                            b.Vertices[i] *= -1;
                            b.Vertices[i + 2] *= -1;
                            b.Vertices[i + 3] *= -1;
                            b.Vertices[i + 5] *= -1;
                        }
                    return (scene, pose, batches, idle);
                },
                ct
            );
            ct.ThrowIfCancellationRequested();
            (targetScene, targetPose, targetBatches, targetMotion) = loaded;
            placedAt = 0;
        }
        PositionTarget();
        seek.Maximum = EndTime();
        Draw();
    }

    Button TargetPicker(Session game, Settings settings)
    {
        var button = new Button { Content = UiText.Playback_TargetModel, MaxWidth = 175 };
        var search = CreateTextBox(UiText.Playback_PresetModelCharaIDOrMonsterModel);
        var list = new ListBox { Height = 300 };
        var content = GridWithRows("Auto,*", search, list);
        content.Width = 330;
        var popup = new Avalonia.Controls.Flyout { Content = content };
        button.Flyout = popup;
        var items = new List<Named<object?>> { new(UiText.Playback_PointOnly, null) };
        foreach (var (name, preset) in settings.Characters.OrderBy(x => x.Key))
            items.Add(new(string.Format(UiText.Playback_Preset, name), preset));
        void Filter() =>
            list.ItemsSource = items
                .Where(x => x.ToString().Contains(search.Text ?? "", StringComparison.OrdinalIgnoreCase))
                .ToArray();
        search.TextChanged += (_, _) => Filter();
        bool started = false;
        popup.Opened += async (_, _) =>
        {
            list.SelectedIndex = -1;
            Filter();
            search.Focus();
            if (started)
                return;
            started = true;
            var ct = lifetime.Token;
            try
            {
                var monsters = await Task.Run(
                    () =>
                        Subject
                            .Browse(game, 2, ct)
                            .Where(x =>
                                x.Model is Xiv.ModelChara m
                                && m.Resource?.ModelPath is { } path
                                && packs.FileExists(path)
                            )
                            .Select(x => new Named<object?>(
                                string.Format(UiText.Playback_Monster, x.Name),
                                x.Model
                            ))
                            .ToArray(),
                    ct
                );
                if (!ct.IsCancellationRequested)
                {
                    items.AddRange(monsters);
                    Filter();
                }
            }
            catch (Exception e)
            {
                started = false;
                if (!ct.IsCancellationRequested)
                    status.Text = ErrorMessage(e);
            }
        };
        list.SelectionChanged += async (_, _) =>
        {
            if (list.SelectedItem is not Named<object?> choice || !popup.IsOpen)
                return;
            popup.Hide();
            button.IsEnabled = false;
            try
            {
                await SetTarget(game, choice.Value);
                button.Content =
                    choice.Value is Xiv.ModelChara m ? string.Format(UiText.Playback_MonsterNumber, m.RowId)
                    : choice.Value == null ? UiText.Playback_TargetModel
                    : choice.ToString();
                ToolTip.SetTip(button, choice.ToString());
            }
            catch (Exception e)
            {
                if (!lifetime.IsCancellationRequested)
                    status.Text = ErrorMessage(e);
            }
            finally
            {
                button.IsEnabled = true;
            }
        };
        return button;
    }

    public PlaybackPanel(
        SC.PackCollection source,
        byte[] bytes,
        Func<string?> selected,
        string? clip = null,
        bool studio = false,
        StudioClip[]? overlays = null,
        int startFrame = 0,
        string path = "",
        bool inline = false,
        int? clipIndex = null,
        bool autoEffects = false,
        CharacterModel? actor = null,
        Action<bool>? rememberFx = null,
        StudioClip[]? sequence = null,
        bool self = false,
        MotionTiming? timing = null,
        Session? game = null,
        Settings? settings = null,
        int? monsterRow = null,
        string? timelineKey = null
    )
    {
        this.monsterRow = monsterRow;
        visibility = sequence?.FirstOrDefault(s => s.IsMotion)?.Visibility ?? [];
        sourcePath = path;
        timelineOrigin = startFrame;
        this.sequence = sequence;
        firstTiming = timing ?? sequence?.FirstOrDefault(s => s.IsMotion)?.Timing;
        packs = source;
        data = bytes;
        pap = AssetData.Identify(bytes) == AssetKind.Pap;
        if (!pap && AssetData.Identify(bytes) != AssetKind.Avfx)
            throw new InvalidDataException(UiText.Playback_ExpectedPAPOrAVFX);
        Background = CanvasBg;
        if (pap)
        {
            defaults = Motion.SelectRig(source, data, path);
            sklb.Text = defaults.Skeleton;
            mdl.Text = defaults.Model;
            if (
                actor != null
                && PapFile.ReadHeader(bytes).ModelType is 0 or 1 or 2 or 3
                && !defaults.Skeleton.Contains("/skeleton/face/")
            )
            {
                character = actor;
                mdl.Text = actor.Paths;
                sklb.Text = actor.Skeleton;
            }
            var options = PapFile.ReadClips(bytes).Select(c => new Named<int>(c.Name, c.Index)).ToArray();
            if (options.Length == 0)
                throw new InvalidDataException(UiText.Playback_EmptyPAPClipList);
            clips.ItemsSource = options;
            clips.SelectedIndex = Math.Max(
                0,
                Array.FindIndex(
                    options,
                    x =>
                        clipIndex.HasValue ? x.Value == clipIndex
                        : clip == null ? x.Value >= 0
                        : string.Equals(x.Name, clip, StringComparison.OrdinalIgnoreCase)
                )
            );
            if (
                character == null
                && studio
                && selected() is { } paths
                && paths.Contains("/model/")
                && paths.Contains(defaults.Skeleton.Split('/')[2])
            )
                mdl.Text = paths;
            clips.SelectionChanged += (_, _) => LoadPreview();
        }
        void Pick()
        {
            var path = selected();
            if (path?.EndsWith(".mdl", StringComparison.OrdinalIgnoreCase) == true)
                mdl.Text = path;
            else if (path?.EndsWith(".sklb", StringComparison.OrdinalIgnoreCase) == true)
                sklb.Text = path;
            else
                status.Text = studio
                    ? UiText.Playback_LoadAModelInStudioFirst
                    : UiText.Playback_SelectAnMDLOrSKLBInExplorer;
        }
        if (studio && game != null && settings != null && pap && Motion.IsMonsterRig(defaults.Skeleton))
        {
            riderGame = game;
            var presets = settings.Characters.OrderBy(x => x.Key).ToArray();
            rider.ItemsSource = new[] { new Named<CharacterPreset?>(UiText.Playback_NoRider, null) }
                .Concat(
                    presets.Select(x => new Named<CharacterPreset?>(
                        string.Format(UiText.Playback_Rider, x.Key),
                        x.Value
                    ))
                )
                .ToArray();
            foreach (var (slot, key) in settings.Passengers)
                if (slot is >= 1 and < 8 && settings.Characters.TryGetValue(key, out var passenger))
                    passengers[slot] = passenger;
            void SelectSeat()
            {
                changingSeat = true;
                int slot = Math.Max(0, seats.SelectedIndex);
                var key = slot == 0 ? settings.SelectedRider : settings.Passengers.GetValueOrDefault(slot);
                rider.SelectedIndex = 1 + Array.FindIndex(presets, x => x.Key == key);
                changingSeat = false;
            }
            seats.SelectionChanged += (_, _) => SelectSeat();
            seats.ItemsSource = new[] { UiText.Playback_Driver };
            seats.SelectedIndex = 0;
            SelectSeat();
            if (rider.SelectedItem is Named<CharacterPreset?> { Value: { } driver })
                passengers[0] = driver;
            rider.SelectionChanged += (_, _) =>
            {
                if (changingSeat || busy || lifetime.IsCancellationRequested || rider.SelectedIndex < 0)
                    return;
                int slot = Math.Max(0, seats.SelectedIndex);
                var key = rider.SelectedIndex == 0 ? "" : presets[rider.SelectedIndex - 1].Key;
                if (slot == 0)
                    settings.SelectedRider = key;
                else if (key == "")
                    settings.Passengers.Remove(slot);
                else
                    settings.Passengers[slot] = key;
                if (key == "")
                    passengers.Remove(slot);
                else
                    passengers[slot] = settings.Characters[key];
                settings.Save();
                LoadPreview();
            };
        }
        if (studio)
            OnEnterPressed(sklb, LoadPreview);
        var models =
            studio ? GridWithColumns("Auto,*,Auto,Auto,Auto", CreateLabel("SKLB"), sklb, clips, seats, rider)
            : inline
                ? GridWithRows(
                    "Auto,Auto",
                    GridWithColumns("Auto,*,Auto", CreateLabel("MDL"), mdl, clips),
                    GridWithColumns(
                        "Auto,*,Auto",
                        CreateLabel("SKLB"),
                        sklb,
                        CreateButton(UiText.Playback_Load, LoadPreview, true)
                    )
                )
            : GridWithRows(
                "Auto,Auto",
                GridWithColumns(
                    "Auto,*,Auto",
                    CreateLabel("MDL"),
                    mdl,
                    CreateButton(UiText.Playback_UseSelection, Pick)
                ),
                GridWithColumns(
                    "Auto,*,Auto,Auto,Auto,Auto",
                    CreateLabel("SKLB"),
                    sklb,
                    clips,
                    seats,
                    rider,
                    CreateButton(UiText.Playback_Load, LoadPreview, true)
                )
            );
        models.IsVisible = pap;
        toggle = CreateButton(UiText.Common_Play, () => Play(!watch.IsRunning), true);
        PlaybackShortcut.Register(toggle);
        var restart = CreateButton(
            "",
            () =>
            {
                seek.Value = 0;
                Play(true);
            }
        );
        SetPlaybackIcon(toggle, PlaybackAction.Play);
        SetPlaybackIcon(restart, PlaybackAction.Restart);
        var bar = GridWithColumns(
            "Auto,Auto,*,Auto,Auto,Auto,Auto,Auto",
            toggle,
            restart,
            seek,
            clock,
            rate,
            repeat,
            audio,
            CreateParticleInspector()
        );
        audio.Changed += SyncAudio;
        rate.SelectionChanged += (_, _) => SyncAudio();
        linkedClip = clips.SelectedIndex;
        var enable = new CheckBox { Content = UiText.Playback_PlayFX, IsChecked = autoEffects };
        var external = overlays;
        var layer = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        (Effect Fx, StudioClip Event)[] loaded = [];
        var speed = CreateComboBox(new[] { UiText.Playback_FrameRate30, UiText.Playback_FrameRate60 });
        if (self)
            targetDistance = 0;
        var distance = CreateComboBox(
            new[]
            {
                UiText.Playback_Self,
                UiText.Playback_Target2Meters,
                UiText.Playback_Target5Meters,
                UiText.Playback_Target10Meters,
            },
            self ? 0 : 2
        );
        distance.IsVisible = overlays is { Length: > 0 };
        bool ranged = false;
        void FrameTarget()
        {
            bool wasRanged = gpu.TargetSpan > 0;
            gpu.TargetSpan = ranged ? targetDistance : 0;
            PositionTarget();
            if (wasRanged != (gpu.TargetSpan > 0))
                gpu.Pose =
                    gpu.TargetSpan > 0
                        ? Camera.Default with
                        {
                            Yaw = 1.16f,
                            Pitch = .16f,
                            Zoom = zoom,
                        }
                        : Camera.Default with
                        {
                            Zoom = zoom,
                        };
            cameraTools?.Sync(gpu.Pose);
        }
        ToolTip.SetTip(distance, UiText.Playback_TargetDistanceInFrontOfTheActor);
        distance.SelectionChanged += (_, _) =>
        {
            targetDistance = distance.SelectedIndex switch
            {
                1 => 2,
                2 => 5,
                3 => 10,
                _ => 0,
            };
            FrameTarget();
            seek.Maximum = EndTime();
            Draw();
        };
        var picker = game != null && settings != null ? TargetPicker(game, settings) : new Button();
        void UpdatePicker() => picker.IsVisible = game != null && settings != null && gpu.TargetSpan > 0;
        distance.SelectionChanged += (_, _) => UpdatePicker();
        UpdatePicker();
        var fxBar = GridWithColumns("Auto,*,Auto,Auto,Auto", enable, layer, picker, distance, speed);
        fxBar.IsVisible = pap && overlays is { Length: > 0 };
        ToolTip.SetTip(fxBar, UiText.Playback_SceneSpacePreviewHint);
        void RefreshOffset()
        {
            fps = speed.SelectedIndex == 0 ? 30f : 60f;
            if (motion != null)
                motion.FrameRate = fps;
            schedule = new(loaded, startFrame, fps);
            gpu.Placement = schedule.Placement;
            gpu.ExtraEffects = schedule.Layers;
            if (motion != null)
            {
                seek.Maximum = EndTime();
                seek.Value = Math.Min(seek.Value, seek.Maximum);
            }
        }
        speed.SelectionChanged += (_, _) =>
        {
            RefreshOffset();
            Draw();
        };
        async void UpdateFx()
        {
            enable.IsEnabled = overlays is { Length: > 0 };
            layer.IsEnabled =
                distance.IsEnabled =
                speed.IsEnabled =
                    enable.IsEnabled && enable.IsChecked == true;
            gpu.ParticleSelection = null;
            int request = ++layerVersion;
            loaded = [];
            effect = null;
            gpu.Fx = null;
            gpu.RequestNextFrameRendering();
            RefreshOffset();
            if (motion != null)
                status.Text = motion.Summary;
            if (!layer.IsEnabled || layer.SelectedIndex < 0)
            {
                ranged = false;
                FrameTarget();
                UpdatePicker();
                if (motion != null)
                {
                    seek.Value = 0;
                    Draw();
                }
                return;
            }
            StudioClip[] selectedFx = layer.SelectedItem is Named<StudioClip?> { Value: { } selectedFxClip }
                ? [selectedFxClip]
                : overlays ?? [];
            try
            {
                var token = lifetime.Token;
                var next = await Task.Run(
                    () =>
                        SaintCoinach.Graphics.Effect.Effect.LoadTimeline(
                            packs,
                            selectedFx,
                            token,
                            Settings.Log
                        ),
                    token
                );
                if (token.IsCancellationRequested || request != layerVersion)
                    return;
                if (next.Length == 0)
                {
                    ranged = false;
                    FrameTarget();
                    UpdatePicker();
                    status.Text = UiText.Playback_NoReadableEffects;
                    return;
                }
                ranged = next.Any(x => x.Fx.UsesTarget(x.Event.Placement));
                FrameTarget();
                UpdatePicker();
                loaded = next;
                effect = gpu.Fx = next[0].Fx;
                RefreshOffset();
                status.Text =
                    string.Format(UiText.Playback_Effects, next.Length, selectedFx.Length) + effect.Summary;
                if (motion != null)
                {
                    seek.Value = 0;
                    if (watch.IsRunning)
                        Play(true);
                }
                Draw();
            }
            catch (Exception ex)
            {
                if (request == layerVersion)
                    status.Text = ErrorMessage(ex);
            }
        }
        bool switching = false;
        void SelectEvents()
        {
            if (!pap || clips.SelectedItem is not Named<int> item)
                return;
            switching = true;
            bool linked = clips.SelectedIndex == linkedClip;
            var events = MotionEvents.Read(
                packs,
                bytes,
                item.Value,
                startFrame,
                linked ? timelineKey : null,
                linked ? external : null,
                Settings.Log
            );
            overlays = events.Effects;
            fxBar.IsVisible = distance.IsVisible = overlays.Length > 0;
            layer.ItemsSource = new[] { new Named<StudioClip?>(UiText.Playback_AllTimelineEffects, null) }
                .Concat(
                    overlays.Select(x => new Named<StudioClip?>(
                        string.Format(UiText.Playback_EffectFrame, x.Frame - startFrame, x.Path),
                        x
                    ))
                )
                .ToArray();
            layer.SelectedIndex = 0;
            switching = false;
            LoadAudio(events.Sounds);
            UpdateFx();
        }
        if (pap)
        {
            layer.SelectionChanged += (_, _) =>
            {
                if (!switching)
                    UpdateFx();
            };
            enable.IsCheckedChanged += (_, _) =>
            {
                rememberFx?.Invoke(enable.IsChecked == true);
                UpdateFx();
            };
            clips.SelectionChanged += (_, _) => SelectEvents();
            SelectEvents();
        }
        bool pan = false;
        var surface = new Border
        {
            Background = CanvasBg,
            ClipToBounds = true,
            Child = new Grid { Children = { gpu, loading } },
        };
        cameraTools = new(
            surface,
            gpu.DisplayOptions(settings, () => gpu.RequestNextFrameRendering()),
            () => gpu.Pose,
            c =>
            {
                gpu.Pose = c;
                zoom = c.Zoom;
                cameraTools?.Sync(c);
                gpu.RequestNextFrameRendering();
            },
            () => gpu.TargetSpan > 0 ? Camera.Default with { Yaw = 1.16f, Pitch = .16f } : Camera.Default
        );
        cameraTools.AddPlaybackSettings(gpu);
        Content = CreateCard(GridWithRows("Auto,Auto,*,Auto,Auto", models, fxBar, cameraTools, status, bar));
        Point? drag = null;
        surface.PointerPressed += (_, e) =>
        {
            pan = e.GetCurrentPoint(surface).Properties.IsRightButtonPressed;
            drag = e.GetPosition(surface);
            e.Pointer.Capture(surface);
        };
        surface.PointerReleased += (_, e) =>
        {
            drag = null;
            e.Pointer.Capture(null);
        };
        surface.PointerCaptureLost += (_, _) => drag = null;
        surface.PointerMoved += (_, e) =>
        {
            if (drag is not { } p)
                return;
            var next = e.GetPosition(surface);
            float dx = (float)(next.X - p.X),
                dy = (float)(next.Y - p.Y);
            var pose = gpu.Pose;
            gpu.Pose = pan
                ? pose with
                {
                    X = pose.X + dx / (float)Math.Max(1, surface.Bounds.Width),
                    Y = pose.Y + dy / (float)Math.Max(1, surface.Bounds.Height),
                }
                : pose.Rotate(dx, dy, e.KeyModifiers.HasFlag(KeyModifiers.Shift));
            drag = next;
            cameraTools.Sync(gpu.Pose);
            gpu.RequestNextFrameRendering();
        };
        surface.PointerWheelChanged += (_, e) =>
        {
            zoom = Math.Clamp(zoom * (float)Math.Pow(1.15, e.Delta.Y), .05f, 25);
            gpu.Pose = gpu.Pose with { Zoom = zoom };
            cameraTools.Sync(gpu.Pose);
            Draw();
            e.Handled = true;
        };
        gpu.Failed = message =>
        {
            Play(false);
            status.Text = message;
        };
        seek.ValueChanged += (_, _) => Draw();
        timer.Tick += (_, _) =>
        {
            double next = seek.Value + watch.Elapsed.TotalSeconds * Math.Pow(2, rate.SelectedIndex - 2);
            watch.Restart();
            if (next >= seek.Maximum)
            {
                if (repeat.IsChecked == true)
                    next %= seek.Maximum;
                else
                {
                    next = seek.Maximum;
                    Play(false);
                }
            }
            seek.Value = next;
        };
        Loaded += (_, _) =>
        {
            if (motion == null && (pap || effect == null))
                LoadPreview();
        };
        Unloaded += (_, _) => Play(false);
    }

    public void Dispose()
    {
        timer.Stop();
        lifetime.Cancel();
        SyncAudio();
        sounds = [];
        gpu.Fx = null;
        motion = null;
        gpu.UpdateWeapons(null, 0);
        gpu.Model = null;
        gpu.Batches = [];
        actorBatches = [];
        targetBatches = [];
        targetScene = null;
        targetPose = null;
        targetMotion = null;
    }

    readonly PreviewVolume audio = new() { IsVisible = false };
    CancellationTokenSource? effectStream;
    CutsceneAudio[] sounds = [];
    int soundVersion;
    double lastSoundFrame = -1;

    async void LoadAudio(CutsceneSound[] cues)
    {
        int version = ++soundVersion;
        sounds = [];
        SyncAudio();
        audio.IsVisible = false;
        if (cues.Length == 0)
            return;
        ToolTip.SetTip(
            audio,
            string.Join(
                "\n",
                cues.Select(c => string.Format(UiText.Playback_AudioFrame, c.Start, c.Path, c.Entry))
            )
        );
        var token = lifetime.Token;
        var decoded = await Task.Run(async () =>
        {
            var result = new List<CutsceneAudio>();
            long bytes = 0;
            foreach (var cue in cues.Take(32))
            {
                if (token.IsCancellationRequested || version != soundVersion)
                    break;
                try
                {
                    var clip = await CutsceneAudio.Decode(packs, cue, token);
                    bytes += clip.Pcm.Length;
                    if (bytes > 64L << 20)
                        break;
                    result.Add(clip);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception e) when (e is not OutOfMemoryException)
                {
                    Settings.Log(e.Message);
                }
            }
            return result.ToArray();
        });
        if (version != soundVersion || token.IsCancellationRequested)
            return;
        sounds = decoded;
        audio.IsVisible = sounds.Length != 0;
        SyncAudio();
    }

    void SyncAudio()
    {
        double frame = schedule.LocalFrame((float)seek.Value);
        bool active =
            sounds.Length > 0
            && timer.IsEnabled
            && rate.SelectedIndex == 2
            && fps == 30
            && audio.Audible
            && !lifetime.IsCancellationRequested;
        bool jump = frame < lastSoundFrame || frame - lastSoundFrame > 6;
        lastSoundFrame = frame;
        if (!active || jump)
        {
            effectStream?.Cancel();
            effectStream = null;
        }
        if (!active || effectStream != null)
            return;
        effectStream = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        _ = StreamEffects(effectStream, sounds, frame);
    }

    async Task StreamEffects(CancellationTokenSource stream, CutsceneAudio[] clips, double frame)
    {
        using (stream)
        {
            try
            {
                var mixer = new CutsceneMixer(frame);
                await Task.Run(
                    () =>
                        AudioPreview.StreamStereo(
                            CutsceneMixer.SampleRate,
                            960,
                            block =>
                            {
                                mixer.Render(clips, null, block);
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
                if (effectStream == stream)
                    audio.SetMuted(true);
                Settings.Log(error.Message);
            }
            finally
            {
                if (effectStream == stream)
                    effectStream = null;
            }
        }
    }

    void Play(bool play)
    {
        if (play && (motion != null || effect != null))
        {
            if (seek.Value >= seek.Maximum)
                seek.Value = 0;
            watch.Restart();
            timer.Start();
            SetPlaybackIcon(toggle, PlaybackAction.Pause);
        }
        else
        {
            watch.Stop();
            timer.Stop();
            SetPlaybackIcon(toggle, PlaybackAction.Play);
        }
        SyncAudio();
    }

    async void LoadPreview()
    {
        if (busy || lifetime.IsCancellationRequested)
            return;
        using var progress = loading.BeginLoad();
        busy = true;
        clips.IsEnabled = seats.IsEnabled = rider.IsEnabled = false;
        Play(false);
        status.Text = pap
            ? UiText.Playback_SkeletonTracksAndMeshes
            : UiText.Playback_EmitterCurvesAndTextures;
        var token = lifetime.Token;
        try
        {
            var model = mdl.Text ?? "";
            var skeleton = sklb.Text ?? "";
            if (pap)
            {
                motion = null;
                gpu.UpdateWeapons(null, 0);
                gpu.Model = null;
                gpu.Batches = [];
                gpu.RequestNextFrameRendering();
                var choice = (Named<int>)clips.SelectedItem!;
                int index = choice.Value;
                string movement = choice.Name;
                var occupants = passengers.OrderBy(x => x.Key).ToArray();
                string? riderError = null;
                if (index < 0)
                    throw new InvalidDataException(UiText.Playback_NoAnimationBoundToThisClip);
                var steps = clips.SelectedIndex == linkedClip ? sequence : null;
                var timing = clips.SelectedIndex == linkedClip ? firstTiming : null;
                int skipped = 0;
                var (next, batches) = await Task.Run(
                    () =>
                    {
                        var animation = Motion.Preview(
                            packs,
                            data,
                            index,
                            skeleton.Trim(),
                            model,
                            token,
                            (skeleton, model) == defaults,
                            character?.Skeleton == skeleton && character.Paths == model ? character : null
                        );
                        animation.FirstTiming = timing;
                        if (steps != null)
                            skipped = animation.AppendSequence(packs, data, steps, token, Settings.Log);
                        if (riderGame != null && animation.HasSeat)
                        {
                            animation.ConfigureSeats(packs, riderGame.Tables, model.Trim(), monsterRow);
                            foreach (var (slot, preset) in occupants.Where(p => p.Key < animation.SeatCount))
                                try
                                {
                                    var modelRider = new CharacterBuilder(riderGame.GameData).Resolve(
                                        preset,
                                        token
                                    );
                                    animation.AttachRider(
                                        packs,
                                        modelRider,
                                        movement,
                                        token,
                                        riderGame.Tables,
                                        model.Trim(),
                                        slot
                                    );
                                }
                                catch (Exception ex)
                                    when (ex is not (OperationCanceledException or OutOfMemoryException))
                                {
                                    riderError = string.Format(UiText.Playback_Seat, slot + 1, ex.Message);
                                }
                        }
                        return (animation, GpuBatch.Prepare(animation.Scene, token));
                    },
                    token
                );
                token.ThrowIfCancellationRequested();
                rider.IsVisible = riderGame != null && next.HasSeat && rider.ItemCount > 1;
                seats.IsVisible = rider.IsVisible && next.SeatCount > 1;
                if (seats.ItemCount != Math.Max(1, next.SeatCount))
                {
                    seats.ItemsSource = Enumerable
                        .Range(0, Math.Max(1, next.SeatCount))
                        .Select(i =>
                            i == 0 ? UiText.Playback_Driver : string.Format(UiText.Playback_SeatNumber, i + 1)
                        )
                        .ToArray();
                    seats.SelectedIndex = 0;
                }
                ToolTip.SetTip(rider, riderError);
                motion = next;
                motion.FrameRate = fps;
                gpu.Model = next.Scene;
                actorBatches = batches;
                PositionTarget();
                status.Text =
                    next.Summary
                    + (
                        riderError != null ? " · " + riderError
                        : next.RiderClip != null ? " · " + next.RiderClip
                        : ""
                    )
                    + (skipped > 0 ? string.Format(UiText.Playback_Skipped, skipped) : "");
                seek.Maximum = EndTime();
            }
            else
            {
                effect = await Task.Run(
                    () => new Effect(packs, data, token) { SourcePath = sourcePath },
                    token
                );
                token.ThrowIfCancellationRequested();
                gpu.Model = effect.Stage;
                gpu.Fx = effect;
                status.Text = effect.Summary;
                seek.Maximum = effect.Duration;
            }
            seek.Value = 0;
            Draw();
            Play(true);
        }
        catch (Exception ex)
        {
            status.Text = ErrorMessage(ex);
        }
        finally
        {
            busy = false;
            clips.IsEnabled = seats.IsEnabled = rider.IsEnabled = true;
        }
    }

    void Draw()
    {
        if (lifetime.IsCancellationRequested)
            return;
        try
        {
            float t = (float)seek.Value;
            SyncAudio();
            clock.Text = string.Format(UiText.Playback_PlaybackSeconds, t, seek.Maximum);
            gpu.ActorVisibility =
                effect != null && sequence != null && clips.SelectedIndex == linkedClip
                    ? schedule.Visibility(t, timelineOrigin, visibility)
                    : 1;
            gpu.FxTime = pap ? schedule.EffectTime(t) : t;
            bool animate = motion != null && gpu.TargetSpan > 0 && targetMotion != null && effect != null;
            if (animate && targetMotion is { } target)
            {
                schedule.SampleTarget(target, t);
                targetPose = target.CaptureEffectPose();
            }
            if (motion != null)
            {
                motion.Sample(schedule.MotionTime(t, motion.Duration));
                gpu.UpdateWeapons(motion, t);
                if (motion.ClipCount > 1)
                    clock.Text += $" · {motion.CurrentClip + 1}/{motion.ClipCount}";
                gpu.ActorPose = effect == null ? null : motion.CaptureEffectPose(targetDistance, targetPose);
                gpu.RefreshVertices(animate ? targetScene : null);
            }
            else
                gpu.RequestNextFrameRendering();
        }
        catch (Exception ex)
        {
            Play(false);
            status.Text = ErrorMessage(ex);
        }
    }
}
