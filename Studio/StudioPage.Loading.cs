using Godbert.Explorer;
using Godbert.Studio.Animation;

namespace Godbert.Studio;

sealed partial class StudioPage
{
    async Task Load(bool append, bool direct = false, Asset? asset = null)
    {
        using var progress = loading.BeginLoad();
        string file = path.Text?.Trim() ?? "";
        var subject = direct
            ? new Subject(file, (object?)asset ?? file, 0, "")
            : list.SelectedItem as Subject;
        if (subject == null)
            return;
        if (
            subject.Sheet == "Cutscene"
            || direct && file.EndsWith(".cutb", StringComparison.OrdinalIgnoreCase)
        )
        {
            string selected = direct ? file : (string)subject.Model;
            BackToModel();
            var token = BeginOperation(string.Format(UiText.Common_LoadingItem, selected));
            var sequence = await Task.Run(
                () =>
                {
                    var source =
                        asset?.Open()
                        ?? (ClientSession.Packs.TryGetFile(selected, out var local) ? local : null);
                    if (source == null)
                        throw new FileNotFoundException(
                            string.Format(UiText.Studio_CutsceneIsMissingFromThisClient, selected)
                        );
                    return CutscenePanel.Read(source, token);
                },
                token
            );
            token.ThrowIfCancellationRequested();
            path.Text = selected;
            motionTitle.Text = Path.GetFileName(selected);
            terrainTools.IsVisible = resources.IsVisible = modelView.IsVisible = false;
            playView.IsVisible = true;
            player.Content = new CutscenePanel(
                ClientSession,
                sequence,
                token,
                Actor?.Copy(),
                selected,
                (sheet, id) => OwnerWindow.OpenSheet(sheet, id),
                message => OwnerWindow.SetStatus(message)
            );
            return;
        }
        if (direct && Path.GetExtension(file).ToLowerInvariant() is ".avfx" or ".pap" or ".tmb")
            subject = new(file, new StudioSource("file", file.ToLowerInvariant()), 0, "");
        if (subject.Model is StudioSource)
        {
            await ShowResources(subject);
            return;
        }
        BackToModel();
        var ct = BeginOperation(string.Format(UiText.Common_LoadingItem, subject.Name));
        string? partCode = part.IsVisible ? SelectedPart : null;

        await gate.WaitAsync(ct);
        try
        {
            if (
                !direct
                && category.SelectedIndex == StudioCategory.Equipment
                && trying
                && subject.Model is Xiv.Item or Xiv.EquipmentModel
            )
            {
                var source = Actor ?? new CharacterPreset();
                var result = await Task.Run(
                    () =>
                    {
                        var maker = new CharacterBuilder(ClientSession.GameData);
                        var copy = maker.TryOn(source, subject.Model);
                        return maker.Pose(copy, 0, WeaponDisplay.Drawn, ct);
                    },
                    ct
                );
                ct.ThrowIfCancellationRequested();
                await viewport.Show(result.Scene, false, ct, result.Animation);
                modelPath = result.Model.Paths;
                path.Text = modelPath;
                motionTitle.Text = subject.Name;
                levelScene = null;
                terrainTools.IsVisible = false;
                season.IsVisible = collision.IsVisible = markers.IsVisible = layerPicker.IsVisible = false;
                OwnerWindow.SetStatus(
                    string.Join(
                        " · ",
                        new[] { subject.Name, result.Label, result.Scene.Summary }.Concat(
                            result.Model.Warnings
                        )
                    )
                );
                return;
            }
            bool fullGeometry = nearbyOnly.IsChecked != true;
            var loaded = await Task.Run(
                () => subject.Load(ClientSession, null, false, partCode, ct, fullGeometry),
                ct
            );
            ct.ThrowIfCancellationRequested();
            var initial =
                !append && loaded.Festivals.Any()
                    ? await Task.Run(() => loaded.SelectFestival(default(Festival), false, ct), ct)
                    : loaded;
            viewport.TerritoryId = subject.Sheet == "TerritoryType" ? subject.Id : 0;
            await viewport.Show(initial, append, ct);
            modelPath = direct ? file : loaded.ModelPaths.FirstOrDefault() ?? "";
            path.Text = modelPath;
            motionTitle.Text = modelPath.Length == 0 ? UiText.Studio_GamePath : Path.GetFileName(modelPath);
            levelScene = null;
            season.IsVisible = !append && loaded.Festivals.Any();
            collision.IsVisible = !append && loaded.CollisionTiles > 0;
            markers.IsVisible = !append && loaded.Points.Count != 0;
            layerPicker.IsVisible = !append && loaded.Layers.Any();
            terrainTools.IsVisible = layerPicker.IsVisible;
            mapSubject = layerPicker.IsVisible ? subject : null;
            if (layerPicker.IsVisible)
            {
                var groups = loaded.ResidentLayers.OrderBy(g => g.Key).ToArray();
                residents.IsVisible = groups.Length > 0;
                people = [];
                scenery = pointFilter = null;
                LayerMenu(
                    residents,
                    UiText.Studio_ENPCLayers,
                    groups.Select(g => (g.Key, $"{g.Key}  ({g.Count()})")).ToArray(),
                    false,
                    set => people = set ?? []
                );
                var kinds = loaded.Points.GroupBy(p => p.Kind).OrderBy(g => g.Key);
                LayerMenu(
                    pointKinds,
                    UiText.Studio_Markers,
                    kinds.Select(g => (g.Key, $"{g.Key}  ({g.Count()})")).ToArray(),
                    true,
                    set => pointFilter = set
                );
                pointKinds.IsVisible = markers.IsVisible;
                residentCount.Text = "";
                collision.IsChecked = false;
                markers.IsChecked = false;
                season.IsEnabled = true;
                FestivalMenu(loaded);
                var labels = loaded
                    .Points.GroupBy(p => p.Layer)
                    .ToDictionary(
                        g => g.Key,
                        g => string.Join(", ", g.GroupBy(p => p.Kind).Select(t => $"{t.Key} ×{t.Count()}"))
                    );
                LayerMenu(
                    layerPicker,
                    UiText.Studio_Layers,
                    loaded
                        .Layers.OrderByDescending(name => name == "Terrain")
                        .ThenByDescending(name => loaded.MeshCount(name) > 0)
                        .ThenBy(name => name)
                        .Select(name =>
                            (
                                name,
                                string.Format(
                                    UiText.Studio_MeshSummary,
                                    name,
                                    loaded.MeshCount(name),
                                    labels.GetValueOrDefault(name)
                                )
                            )
                        )
                        .ToArray(),
                    true,
                    set => scenery = set
                );
                levelScene = loaded;
            }
            OwnerWindow.SetStatus(subject.Name + "   /   " + initial.Summary);
        }
        finally
        {
            gate.Release();
        }
    }
}
