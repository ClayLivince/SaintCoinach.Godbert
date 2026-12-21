using Godbert.Explorer;
using Godbert.Workspace;

namespace Godbert.Studio;

sealed class StudioLibrary
{
    readonly Session game;
    readonly ActionTimelineResolver resolver;

    public StudioLibrary(Session session, Settings settings)
    {
        game = session;
        resolver = new(session.GameData, Paths, Settings.Log);
        IEnumerable<string> Paths(string pack, CancellationToken ct)
        {
            var paths = settings.Paths;
            var feed = paths != null && paths.Ready ? paths.Feed() : null;
            foreach (var info in session.Archives.Where(x => x.Id.ToString("x6") == pack))
            {
                Asset[] names;
                try
                {
                    names = Asset.List(session, info, settings.Database, ct, feed);
                }
                catch (Exception ex)
                    when (feed != null
                        && File.Exists(settings.Database)
                        && ex is not OperationCanceledException and not OutOfMemoryException
                    )
                {
                    Settings.Log(ex.Message);
                    names = Asset.List(session, info, settings.Database, ct);
                }
                foreach (var asset in names)
                    yield return asset.Path;
            }
        }
    }

    public static readonly string[] Categories =
    [
        "Equipment",
        "Furniture",
        "Monsters",
        "Demi-humans",
        "Territories",
        "Action",
        "Emote",
        "ActionTimeline",
        "MotionTimeline",
        "VFX",
        "Omen",
        "Channeling",
        "StatusLoopVFX",
        "WeaponTimeline",
        "PAP files",
        "AVFX files",
        "Cutscene",
    ];

    // Keep the resolver and inventory keys independent of the UI culture.
    public static string DisplayName(string category) =>
        category switch
        {
            "Equipment" => UiText.Studio_Equipment,
            "Furniture" => UiText.Studio_Furniture,
            "Monsters" => UiText.Studio_Monsters,
            "Demi-humans" => UiText.Studio_DemiHumans,
            "Territories" => UiText.Studio_Territories,
            "PAP files" => UiText.Studio_PAPFiles,
            "AVFX files" => UiText.Studio_AVFXFiles,
            "Cutscene" => UiText.Common_Cutscene,
            _ => category,
        };

    public IEnumerable<Subject> Browse(int category, CancellationToken ct)
    {
        var kind = Categories[category] switch
        {
            "PAP files" => ".pap",
            "AVFX files" => ".avfx",
            var sheet => sheet,
        };
        if (kind == "Cutscene")
        {
            var table = game.GameData.TryGetSheet<Xiv.Cutscene>();
            if (table == null)
                yield break;
            foreach (int id in table.Keys.Order())
            {
                ct.ThrowIfCancellationRequested();
                var path = CutsceneSequence.PathFor(table[id].Path.ToString().Trim());
                if (path.Length > 0 && game.Packs.FileExists(path))
                    yield return new($"{id}   {path}", path, id, kind);
            }
            yield break;
        }
        foreach (var (id, source) in resolver.Browse(kind, ct))
            yield return source.Kind == "file"
                ? new(source.Value, source, 0, "")
                : new($"{id}   {source.Value}", source, id, source.Kind);
    }

    public StudioClip[] Resolve(Subject subject, string? model, CancellationToken ct) =>
        resolver.Resolve((StudioSource)subject.Model, subject.Id, model, ct);
}
