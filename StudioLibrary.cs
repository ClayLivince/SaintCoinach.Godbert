namespace Godbert;

sealed class StudioLibrary
{
    readonly ActionTimelineResolver resolver;
    public StudioLibrary(Session session, Settings settings)
    {
        resolver = new(session.Game,session.Lang,Paths,Settings.Log);
        IEnumerable<string> Paths(string pack,CancellationToken ct)
        {
            var paths=settings.Paths;
            var feed=paths!=null&&File.Exists(Path.Combine(paths.Cache,"current.json"))?paths.Feed():null;
            foreach(var info in session.Archives.Where(x=>x.Id.ToString("x6")==pack))
            {
                Asset[] names;
                try { names=Asset.List(session,info,settings.Database,ct,feed); }
                catch(Exception ex) when(feed!=null&&File.Exists(settings.Database)&&ex is not OperationCanceledException and not OutOfMemoryException)
                {
                    Settings.Log(ex.Message);
                    names=Asset.List(session,info,settings.Database,ct);
                }
                foreach(var asset in names) yield return asset.Path;
            }
        }
    }

    public static readonly string[] Categories=["Equipment","Furniture","Monsters","Demi-humans","Territories",
        "Action","Emote","ActionTimeline","MotionTimeline","VFX","Omen","Channeling","StatusLoopVFX","WeaponTimeline","PAP files","AVFX files"];

    public IEnumerable<Subject> Browse(int category,CancellationToken ct)
    {
        var kind=Categories[category] switch { "PAP files"=>".pap", "AVFX files"=>".avfx", var sheet=>sheet };
        foreach(var (id,source) in resolver.Browse(kind,ct))
            yield return source.Kind=="file" ? new(source.Value,source,0,"")
                : new($"{id}   {source.Value}",source,id,source.Kind);
    }

    public StudioClip[] Resolve(Subject subject,string? model,CancellationToken ct) =>
        resolver.Resolve((StudioSource)subject.Model,subject.Id,model,ct);
}
