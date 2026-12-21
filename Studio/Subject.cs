using Godbert.Explorer;
using Godbert.Workspace;
using G = SaintCoinach.Graphics;

namespace Godbert.Studio;

sealed record TerrainSource(string Name, string Bg, bool Suggested, int Expansion = -1);

sealed record Subject(string Name, object Model, int Id, string Sheet)
{
    public string? ModelNumbers { get; init; }
    public string? PetName { get; init; }
    public string? DisplayName =>
        string.IsNullOrWhiteSpace(PetName) ? MountName
        : MountName == null ? PetName
        : MountName + " / " + PetName;
    public string? MountName { get; init; }

    public bool Matches(string text) =>
        Name.Contains(text, StringComparison.OrdinalIgnoreCase)
        || ModelNumbers?.Contains(text, StringComparison.OrdinalIgnoreCase) == true
        || DisplayName?.Contains(text, StringComparison.OrdinalIgnoreCase) == true;

    public override string ToString() => DisplayName == null ? Name : Name + "  " + DisplayName;

    static int ExpansionOf(string path)
    {
        var folder = path.TrimStart('/')
            .Split('/')
            .FirstOrDefault(s => s == "ffxiv" || s.StartsWith("ex", StringComparison.OrdinalIgnoreCase));
        return folder == "ffxiv" ? 0
            : folder != null && int.TryParse(folder.AsSpan(2), out int id) ? id
            : -1;
    }

    public static IEnumerable<Subject> Browse(Session s, int category, CancellationToken ct)
    {
        if (category == StudioCategory.Equipment)
        {
            var models = new List<Xiv.Item>();
            foreach (var item in s.Tables.Item)
            {
                ct.ThrowIfCancellationRequested();
                if (item.EquipSlotCategory == null)
                    continue;
                models.Add(item);
                if (item.ModelMain.Value1 > 0)
                    yield return new($"{item.RowId}   {item.Name}", item, item.RowId, "Item")
                    {
                        ModelNumbers = Xiv.EquipmentModel.WeaponNumbers(item),
                    };
            }
            foreach (var model in Xiv.EquipmentModel.Unlisted(s.Packs, models, ct))
                yield return new(
                    Path.GetFileNameWithoutExtension(model.Path),
                    model,
                    -model.Id,
                    "EquipmentModel"
                );
        }
        if (category == StudioCategory.Furniture)
        {
            foreach (var prop in s.Tables.GetHousingItems())
            {
                ct.ThrowIfCancellationRequested();
                if (prop.Item is { } item && prop.ModelKey > 0)
                    yield return new(
                        $"{prop.ModelKey:D4}   {item.Name}",
                        prop,
                        prop.RowId,
                        prop.GetType().Name
                    );
            }
        }
        if (category == StudioCategory.Monsters || category == StudioCategory.DemiHumans)
        {
            foreach (var m in s.Tables.ModelChara)
            {
                ct.ThrowIfCancellationRequested();
                if (m.Model > 0 && (category == StudioCategory.Monsters ? m.Resource != null : m.Type == 2))
                    yield return new(
                        $"{m.RowId}   {m.Model:D4} / {m.Base:D4}  ·  v{m.Variant}",
                        m,
                        m.RowId,
                        "ModelChara"
                    )
                    {
                        PetName = category == StudioCategory.Monsters ? s.PetName(m.RowId, null, ct) : null,
                        MountName = category == StudioCategory.Monsters ? s.MountName(m.RowId, ct) : null,
                    };
            }
        }
        if (category == StudioCategory.Territories)
        {
            var zones = s.GameData.TryGetSheet<Xiv.TerritoryType>();
            var places = s.GameData.TryGetSheet<Xiv.PlaceName>();
            bool found = false;
            if (zones != null)
                foreach (int id in zones.Keys.Order())
                {
                    ct.ThrowIfCancellationRequested();
                    var zone = zones[id];
                    string bg = zone.Bg.ToString().Trim();
                    if (!G.Territory.IsLevel(bg) || s.Partial && !G.Territory.IsInstalled(s.Packs, bg))
                        continue;
                    found = true;
                    string name = zone.Name.ToString().Trim();
                    string place = places?.GetOrDefault(zone.PlaceNameId)?.Name.ToString().Trim() ?? "";
                    if (name == "")
                        name = bg;
                    yield return new(
                        $"{id}   {place}  {name}",
                        new TerrainSource(name, bg, zones.IsInferred, zone.ExVersionId),
                        id,
                        "TerritoryType"
                    );
                }
            if (!found && s.Partial)
            {
                foreach (var bg in s.Levels(ct))
                {
                    found = true;
                    yield return new(
                        bg,
                        new TerrainSource(bg, bg, false, ExpansionOf(bg)),
                        unchecked((int)SC.Hash.Compute("bg/" + bg)),
                        "Lvb"
                    );
                }
            }
            if (!found)
            {
                throw new InvalidDataException(UiText.Studio_NoTerritoryPaths);
            }
        }
    }

    public static IEnumerable<Subject> Probe(Session session, bool demi, int model, CancellationToken token)
    {
        foreach (string path in Xiv.ModelChara.FindModelPaths(session.Packs, demi, model, token))
            yield return new Subject(Path.GetFileName(path), path, 0, "")
            {
                PetName = demi ? null : session.PetName(0, path, token),
                MountName = demi ? null : session.MountName(path, token),
            };
    }

    public Scene Load(
        Session s,
        int? body,
        bool sub,
        string? part,
        CancellationToken ct,
        bool fullGeometry = false
    )
    {
        var scene = Model switch
        {
            Xiv.EquipmentModel resource when s.Packs.GetFile(resource.Path) is G.ModelFile file =>
                Scene.FromModel(file, ct),
            Asset asset when asset.Open() is G.ModelFile model => Scene.FromModel(model, ct),
            string path when s.Packs.GetFile(path) is G.ModelFile model => Scene.FromModel(model, ct),
            Xiv.Item item => Scene.FromEquipment(item, body, sub, ct),
            Xiv.IHousingItem prop => Scene.FromFurniture(prop.OpenScene(), ct),
            Xiv.ModelChara m => Scene.FromCharacter(s.Packs, m, part, ct),
            TerrainSource area => Scene.FromTerritory(
                new G.Territory(s.Packs, area.Name, area.Bg, s.Tables),
                ct,
                fullGeometry
            ),
            Xiv.TerritoryType territory => Scene.FromTerritory(new G.Territory(territory), ct, fullGeometry),
            _ => throw new InvalidDataException(string.Format(UiText.Studio_ExpectedAModelOrSceneFor, Name)),
        };
        if (scene.Triangles == 0)
            throw new InvalidDataException(
                string.Format(UiText.Studio_NoGeometryForCheckTheSelectedBody, Name)
            );
        return scene;
    }
}
