using Godbert.Studio.Animation;
using Godbert.Workspace;

namespace Godbert.Studio;

sealed partial class StudioPage
{
    string? SceneModels() =>
        Actor == null && viewport.Current?.ModelPaths.Count is > 0 and <= 12
            ? string.Join(" + ", viewport.Current.ModelPaths)
            : null;

    bool playEffects = true;

    void StopPlayback()
    {
        (player.Content as IDisposable)?.Dispose();
        player.Content = null;
    }

    void BackToModel() => BackToModel(true);

    void BackToModel(bool cancel)
    {
        if (cancel)
            Work.Cancel();
        StopPlayback();
        resources.ItemsSource = null;
        monsterPlayback = skills.IsVisible = false;
        motionTitle.Text = modelPath.Length == 0 ? UiText.Studio_GamePath : Path.GetFileName(modelPath);
        path.Text = modelPath;
        resources.IsVisible = true;
        motions.SelectedIndex = -1;
        playView.IsVisible = false;
        modelView.IsVisible = true;
        terrainTools.IsVisible = levelScene != null;
        viewport.Draw();
    }

    string ClipTitle(PapFile.MonsterAnimation x)
    {
        string clip = x.Clip.Name;
        if (list.SelectedItem is not Subject { PetName: not null })
            return clip;
        string? label = clip switch
        {
            "cbnm_id0" => UiText.Common_Idle,
            "cbfm_base_attack" => UiText.Studio_Attack,
            "cbfm_talk01" => UiText.Studio_Talk,
            _ when clip.StartsWith("cbnm_idact") => UiText.Studio_IdleReaction,
            _ when clip.StartsWith("cbnm_idle_sp") => UiText.Studio_SpecialIdle,
            _ => null,
        };
        return label == null ? clip : label + "  /  " + clip;
    }

    void FilterAnimations() =>
        motions.ItemsSource = available
            .Where(x =>
                ClipTitle(x).Contains(motionFilter.Text ?? "", StringComparison.OrdinalIgnoreCase)
                || x.ToString().Contains(motionFilter.Text ?? "", StringComparison.OrdinalIgnoreCase)
                || Links(x)
                    .Any(a =>
                        a.ToString().Contains(motionFilter.Text ?? "", StringComparison.OrdinalIgnoreCase)
                    )
            )
            .ToArray();

    async Task PlayMonster(Xiv.ModelChara monster, PapFile.MonsterAnimation action, MonsterAction? skill)
    {
        using var progress = loading.BeginLoad();
        var ct = BeginOperation(string.Format(UiText.Common_LoadingItem, action.Clip.Name));
        StopPlayback();
        var data = await Task.Run(
            () =>
            {
                var file = action.File;
                if (file.UncompressedLength > 48 << 20)
                    throw new IOException(UiText.Studio_AnimationExceedsPreviewLimit);
                return file.GetData();
            },
            ct
        );
        ct.ThrowIfCancellationRequested();
        CharacterModel? actor = null;
        if (monster.Type == 2)
        {
            string? suffix = SelectedPart;
            var pieces = await Task.Run(
                () => Scene.DemiParts(ClientSession.Packs, monster, suffix, ct).ToArray(),
                ct
            );
            ct.ThrowIfCancellationRequested();
            if (pieces.Length == 0)
                throw new FileNotFoundException(UiText.Studio_MissingDemiHumanModel);
            actor = new(Motion.Defaults(data).Skeleton, pieces, []);
        }
        var model = actor?.Paths ?? monster.Resource!.ModelPath;
        if (actor == null && !ClientSession.Packs.FileExists(model))
            throw new FileNotFoundException(string.Format(UiText.Studio_MissingMonsterModel, model));
        motionTitle.Text =
            $"{(actor == null ? "m" : "d")}{monster.Model:D4} / {(actor == null ? "b" : "e")}{monster.Base:D4}   ·   {action.Clip.Name}";
        skills.IsVisible = skill != null;
        monsterPlayback = true;
        path.Text = model;
        resources.IsVisible = false;
        terrainTools.IsVisible = modelView.IsVisible = false;
        playView.IsVisible = true;
        var overlays = skill
            ?.Effects.Select(f => new StudioClip(
                f.Path,
                Frame: f.Frame,
                Placement: f.Placement,
                Frames: f.Frames
            ))
            .ToArray();
        if (skill != null && skill.Timeline.StartsWith("mount_sp/"))
        {
            try
            {
                var effects = await Task.Run(
                    () =>
                        new ActionTimelineResolver(ClientSession.GameData)
                            .ResolveAction(skill.Id, model, ct)
                            .Where(x => x.IsEffect)
                            .DistinctBy(x => (x.Path, x.Frame, x.Placement))
                            .ToArray(),
                    ct
                );
                if (effects.Length > 0)
                    overlays = effects;
            }
            catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException))
            {
                Settings.Log(ex.Message);
            }
            ct.ThrowIfCancellationRequested();
        }
        if (actor == null)
        {
            var variant = await Task.Run(() => monster.OpenModel()?.Variant, ct);
            ct.ThrowIfCancellationRequested();
            actor = new(Motion.Defaults(data).Skeleton, [new CharacterPart(model, variant)], []);
        }
        player.Content = new PlaybackPanel(
            ClientSession.Packs,
            data,
            () => model,
            action.Clip.Name,
            true,
            overlays,
            skill?.Frame ?? 0,
            clipIndex: action.Clip.Index,
            timing: skill?.Timing,
            autoEffects: playEffects,
            rememberFx: on => playEffects = on,
            game: ClientSession,
            settings: OwnerWindow.Preferences,
            actor: actor,
            monsterRow: monster.RowId,
            timelineKey: skill?.Timeline
        );
        OwnerWindow.SetStatus(action.ToString());
    }

    async Task PlayClip(StudioClip clip)
    {
        using var progress = loading.BeginLoad();
        path.Text = clip.Path;
        motionTitle.Text = Path.GetFileName(clip.Path);
        var ct = BeginOperation(string.Format(UiText.Common_LoadingItem, clip.Path));
        StopPlayback();
        var data = await Task.Run(
            () =>
            {
                var file = ClientSession.Packs.GetFile(clip.Path);
                if (file.CommonHeader.Length > 48 << 20)
                    throw new IOException(UiText.Common_FileExceedsPreviewLimit);
                return file.GetData();
            },
            ct
        );
        ct.ThrowIfCancellationRequested();
        var items = resources.Items.OfType<StudioClip>().ToArray();
        var overlays = clip.Overlays(items);
        CharacterModel? actor = null;
        string warning = "";
        if (
            clip.IsMotion
            && PapFile.ReadHeader(data).ModelType == 0
            && (
                Actor != null
                || list.SelectedItem is Subject { Sheet: "Emote" }
                || AssetInspector
                    .HeldProps(data, PapFile.ReadClips(data).FirstOrDefault(c => c.Name == clip.Clip).Index)
                    .Length > 0
            )
        )
        {
            try
            {
                var preset = Actor ?? new CharacterPreset();
                var emote = list.SelectedItem is Subject { Sheet: "Emote" } selected ? selected.Id : 0;
                actor = await Task.Run(
                    () =>
                    {
                        var builder = new CharacterBuilder(ClientSession.GameData);
                        return builder.ForTimeline(preset, clip, data, emote, ct);
                    },
                    ct
                );
                warning = string.Join(" · ", actor.Warnings);
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                warning = string.Format(UiText.Studio_DefaultActorName, ErrorMessage(e));
            }
            ct.ThrowIfCancellationRequested();
        }
        if (
            clip.IsMotion
            && PapFile.ReadHeader(data) is { ModelType: 1 or 2 } header
            && list.SelectedItem is Subject { Sheet: "Action" or "ActionTimeline" }
        )
        {
            actor = await Task.Run(
                () =>
                {
                    var rows = ClientSession.Tables.ModelChara.Where(x =>
                        x.Model == header.ModelId
                        && (header.ModelType == 2 ? x.Type == 2 : x.Resource != null)
                    );
                    foreach (var row in rows)
                    {
                        ct.ThrowIfCancellationRequested();
                        if (row.Type == 2)
                        {
                            var pieces = Scene.DemiParts(ClientSession.Packs, row, null, ct).ToArray();
                            if (pieces.Length > 0)
                                return new CharacterModel(Motion.Defaults(data).Skeleton, pieces, []);
                        }
                        else if (
                            row.Resource is { } resource
                            && ClientSession.Packs.FileExists(resource.ModelPath)
                        )
                            return new CharacterModel(
                                Motion.Defaults(data).Skeleton,
                                [new CharacterPart(resource.ModelPath, row.OpenModel()?.Variant)],
                                []
                            );
                    }
                    return null;
                },
                ct
            );
            ct.ThrowIfCancellationRequested();
        }
        if (clip.IsMotion && PapFile.ReadHeader(data).ModelType == 3 && Actor is { } armed)
        {
            actor = await Task.Run(
                () =>
                {
                    var skeleton = Motion.Defaults(data).Skeleton;
                    var root = skeleton.Split("/skeleton/")[0] + "/";
                    var piece = new CharacterBuilder(ClientSession.GameData)
                        .Resolve(armed, ct)
                        .Parts.FirstOrDefault(p => p.Path.StartsWith(root));
                    return piece == null
                        ? null
                        : new CharacterModel(skeleton, [new CharacterPart(piece.Path, piece.Material)], []);
                },
                ct
            );
            ct.ThrowIfCancellationRequested();
        }
        var panel = new PlaybackPanel(
            ClientSession.Packs,
            data,
            SceneModels,
            clip.Clip,
            true,
            overlays,
            clip.Frame,
            clip.Path,
            actor: actor,
            sequence: clip.Sequence,
            timelineKey: clip.Timeline,
            timing: clip.Timing,
            self: clip.Self,
            autoEffects: playEffects,
            rememberFx: on => playEffects = on,
            game: ClientSession,
            settings: OwnerWindow.Preferences
        );
        player.Content = panel;
        ToolTip.SetTip(resources, clip.ToString());
        OwnerWindow.SetStatus(
            warning != "" ? warning : string.Format(UiText.Studio_Resources, resources.ItemCount, clip.Path)
        );
    }

    async Task ShowResources(Subject subject)
    {
        using var progress = loading.BeginLoad();
        string? model = subject.Sheet == "Emote" ? null : SceneModels()?.Split(" + ")[0];
        var preset = subject.Sheet == "WeaponTimeline" ? Actor : null;
        var token = BeginOperation(string.Format(UiText.Studio_ResolvingTimelinesAndClipsFor, subject.Name));
        StudioClip[] matches;
        await gate.WaitAsync(token);
        try
        {
            matches = await Task.Run(
                () =>
                {
                    if (preset != null)
                        model =
                            new CharacterBuilder(ClientSession.GameData)
                                .Resolve(preset, token)
                                .Parts.FirstOrDefault(p => p.Slot == Xiv.EquipmentSlot.MainHand)
                                ?.Path
                            ?? model;
                    return library.Resolve(subject, model, token);
                },
                token
            );
        }
        finally
        {
            gate.Release();
        }
        token.ThrowIfCancellationRequested();
        if (matches.Length == 0)
        {
            BackToModel();
            OwnerWindow.SetStatus(string.Format(UiText.Studio_MissingClip, subject.Name));
            return;
        }
        terrainTools.IsVisible = modelView.IsVisible = false;
        playView.IsVisible = true;
        resources.IsVisible = true;
        monsterPlayback = skills.IsVisible = false;
        resources.ItemsSource = matches;
        resources.SelectedIndex = 0;
    }
}
