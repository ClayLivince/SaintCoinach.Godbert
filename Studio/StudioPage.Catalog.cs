using Godbert.Controls;
using Godbert.Studio.Animation;
using Godbert.Versions;
using Godbert.Workspace;

namespace Godbert.Studio;

sealed partial class StudioPage
{
    internal static bool MatchesMount(Session session, Subject subject, int mode, CancellationToken ct)
    {
        if (mode <= 0)
            return true;
        var path = subject.Model is Xiv.ModelChara monster
            ? monster.Resource?.ModelPath
            : subject.Model as string;
        if (mode == 5)
            return subject.PetName != null;
        if (mode == 6 && (subject.PetName != null || subject.MountName != null))
            return false;
        var support = Motion.InspectMount(session.Packs, path, ct);
        return mode switch
        {
            6 => support == Motion.RidingSupport.None,
            2 => support == Motion.RidingSupport.WithPose,
            3 => support == Motion.RidingSupport.SeatOnly,
            4 => support != Motion.RidingSupport.None
                && path != null
                && session.MultiMount(subject.Id, path, ct),
            _ => support != Motion.RidingSupport.None,
        };
    }

    async Task Browse(int? focus, bool keepSearch = false, int? actorModel = null)
    {
        using var busy = indexingLayer.BeginLoad();
        int type = category.SelectedIndex;
        equipmentPanel.IsVisible = false;
        if (!keepSearch)
            selectedCategory = null;
        int mode = type == StudioCategory.Monsters ? mountFilter.SelectedIndex : 0;
        if (playView.IsVisible && (monsterPlayback || skills.IsVisible || player.Content is CutscenePanel))
            BackToModel();
        var ct = BeginOperation(UiText.Studio_IndexingModels);
        entries = [];
        if (!keepSearch)
            search.Text = "";
        list.ItemsSource = null;
        Subject[] data;
        EquipmentIndex? equipment = null;
        await gate.WaitAsync(ct);
        var before = diff.Baseline;
        bool incomplete = false;
        try
        {
            data = await Task.Run(
                () =>
                {
                    var items =
                        type < StudioCategory.Action
                            ? Subject.Browse(ClientSession, type, ct)
                            : library.Browse(type, ct);
                    if (type == StudioCategory.Action)
                        actionIndex ??= Xiv.ActionIndex.Build(ClientSession.Tables, ct, Settings.Log);
                    if (mode > 0)
                        items = items.Where(x => MatchesMount(ClientSession, x, mode, ct));
                    if (type is StudioCategory.Equipment or StudioCategory.Furniture)
                    {
                        var all = items.ToArray();
                        equipment = IndexEquipment(all, ct);
                        items = all;
                    }
                    if (before == null)
                        return items.ToArray();
                    var ids = VersionStore.ReadIds(
                        before,
                        VersionKind.Studio,
                        StudioLibrary.Categories[type],
                        ct,
                        out incomplete
                    );
                    return items
                        .Where(x => !ids.Contains(VersionStore.StudioCompareKey(before, x)))
                        .ToArray();
                },
                ct
            );
        }
        finally
        {
            gate.Release();
        }
        ct.ThrowIfCancellationRequested();
        if (before != null)
            diff.Status(
                string.Format(
                    UiText.Studio_NewEntries,
                    data.Length,
                    StudioLibrary.DisplayName(StudioLibrary.Categories[type])
                ),
                incomplete
            );
        entries =
            VersionFilter == null
                ? data
                : data.Where(x =>
                        Included(VersionKind.Studio, StudioLibrary.Categories[type], VersionKey.StudioId(x))
                    )
                    .ToArray();
        BuildEquipmentFilters(equipment);
        if (type == StudioCategory.Action)
            BuildJobs();
        if (type == StudioCategory.Territories)
        {
            var previous = (expansion.SelectedItem as Named<int?>)?.Value;
            var choices = entries
                .Select(e => e.Model)
                .OfType<TerrainSource>()
                .Select(t => t.Expansion)
                .Distinct()
                .Order()
                .Select(id => new Named<int?>(ExpansionName(id), id))
                .Prepend(new(UiText.Common_AllExVersions, null))
                .ToArray();
            expansion.ItemsSource = choices;
            expansion.SelectedItem = choices.FirstOrDefault(x => x.Value == previous) ?? choices[0];
        }
        if (actorModel != null)
        {
            var caster = entries.FirstOrDefault(e =>
                e.Model is Xiv.ModelChara m
                && m.Model == actorModel
                && (
                    m.Type == 2
                        ? Scene.DemiParts(ClientSession.Packs, m, null, ct).Any()
                        : m.Resource is { } r && ClientSession.Packs.FileExists(r.ModelPath)
                )
            );
            if (caster == null)
            {
                Filter();
                OwnerWindow.SetStatus(string.Format(UiText.Studio_NoInstalledModelFor, actorModel));
                return;
            }
            search.Text = actorModel.Value.ToString("D4");
            Filter();
            list.SelectedItem = caster;
            list.ScrollIntoView(caster);
            await Load(false);
            return;
        }
        Filter();
        if (
            before == null
            && Initial is { Kind: VersionKind.Studio, Id.Length: > 0 } item
            && item.Scope == StudioLibrary.Categories[type]
        )
        {
            var hit = entries.FirstOrDefault(x => VersionKey.StudioId(x) == item.Id);
            if (hit != null)
            {
                list.SelectedItem = hit;
                list.ScrollIntoView(hit);
            }
            else
            {
                OwnerWindow.SetStatus(UiText.Studio_SubjectUnavailable);
                return;
            }
        }
        bool suggested =
            data.FirstOrDefault()?.Model
            is TerrainSource { Suggested: true }
                or StudioSource { Suggested: true };
        OwnerWindow.SetStatus(
            string.Format(UiText.Studio_AvailableEntries, entries.Length)
                + (suggested ? UiText.Studio_UsingInferredColumns : "")
        );
        if (focus.HasValue)
        {
            list.SelectedItem = entries.FirstOrDefault(e => e.Id == focus);
            await Load(false);
        }
    }

    void Filter() =>
        list.ItemsSource = entries
            .Where(e =>
                (
                    e.Model is not TerrainSource zone
                    || expansion.SelectedItem is not Named<int?> { Value: int ex }
                    || zone.Expansion == ex
                )
                && MatchesAction(e)
                && MatchesEquipment(e)
                && e.Matches(search.Text?.Trim() ?? "")
            )
            .ToArray();
}
