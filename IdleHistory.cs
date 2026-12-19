namespace Godbert;

sealed partial class Shell
{
    long activity=Environment.TickCount64;
    bool scanned,working;
    long retry;
    CancellationTokenSource? idleJob;
    internal string IdleStatus {get;private set;}="Waiting for idle";
    internal void ResetIdle()
    {
        idleJob?.Cancel();
        scanned=false;retry=0;
        activity=Environment.TickCount64;
    }
    internal void StartIdleService()
    {
        void Active()=>activity=Environment.TickCount64;
        const Avalonia.Interactivity.RoutingStrategies tunnel=Avalonia.Interactivity.RoutingStrategies.Tunnel;
        AddHandler(PointerMovedEvent,(_,_)=>Active(),tunnel,true);
        AddHandler(PointerPressedEvent,(_,_)=>Active(),tunnel,true);
        AddHandler(PointerWheelChangedEvent,(_,_)=>Active(),tunnel,true);
        AddHandler(KeyDownEvent,(_,_)=>Active(),tunnel,true);
        Closed+=(_,_)=>idleJob?.Cancel();
        _=Loop();
        async Task Loop()
        {

            try
            {
                while(!closed.IsCancellationRequested)
                {
                    await Task.Delay(5000,closed.Token);
                    if(Data==null || opening || working || current is VersionPage {Scanning:true} ||
                       Environment.TickCount64-activity<45000 || Environment.TickCount64<retry)continue;
                    if(!Pref.IdleScan && !Pref.PullVersions && !Pref.ShareVersions)continue;
                    await BackgroundHistory();

                }
            }
            catch(OperationCanceledException) when(closed.IsCancellationRequested){}
        }
    }
    internal async Task BackgroundHistory()
    {
        if(working)return;
        working=true;
        using var job=CancellationTokenSource.CreateLinkedTokenSource(closed.Token);
        idleJob=job;
        var ct=job.Token;
        void Report(string text)
        {
            IdleStatus=text;
            if(current is SettingsPage p)p.Sharing.Report(text);
        }
        try
        {
            var settings=Pref.ConnectionCopy();
            settings.Notes=new(Pref.Notes);
            settings.ClientDefinitions=new(Pref.ClientDefinitions);
            settings.Clients=Pref.Clients.Prepend(Pref.Root).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var resolved=Data.Game.DefinitionSource;
            bool capture=settings.IdleScan && !scanned;
            scanned=true;
            int added=0,failed=0;
            if(capture)
            {
                foreach(var root in settings.Clients)
                {
                    ct.ThrowIfCancellationRequested();
                    if(!Directory.Exists(root)){failed++;continue;}
                    Report("Checking "+Path.GetFileName(root));
                    try
                    {
                        var copy=settings.ConnectionCopy();
                        copy.Root=root;
                        copy.Definitions=root==settings.Root && Directory.Exists(resolved)?resolved:settings.DefinitionsFor(root);
                        var created=await Task.Run(()=>CaptureMissing(copy,ct),ct);
                        if(created)added++;
                    }
                    catch(Exception e) when(e is not OperationCanceledException){failed++;Settings.Log($"Idle scan {root}: {e.Message}");}
                    if(Environment.TickCount64-activity<45000 && root!=settings.Clients.Last()){scanned=false;break;}
                }
            }
            if(failed>0){scanned=false;retry=Environment.TickCount64+900000;}
            var note=$"Local · {added} new · {failed} failed";
            Report(note);
            if(added>0 && current is VersionPage page)page.NewHistory();
            if(added>0 && current is IconsPage icons)icons.RefreshHistory();
            if(settings.PullVersions || settings.ShareVersions)
            {
                Report(note+" · syncing…");
                var result=await Task.Run(()=>new Sharing(settings).Sync(settings,ct),ct);
                Report(note+" · "+result);
                if(settings.PullVersions && current is VersionPage versions)versions.NewHistory();
                if(settings.PullVersions && current is IconsPage activeIcons)activeIcons.RefreshHistory();
            }
        }
        catch(OperationCanceledException) when(ct.IsCancellationRequested){Report("Cancelled");}
        catch(Exception ex){Report("Retry pending · "+ex.Message);Settings.Log("Sharing: "+ex.Message);}
        finally {if(scanned)retry=Environment.TickCount64+900000;working=false;idleJob=null;}
    }

    internal static bool CaptureMissing(Settings settings,CancellationToken ct)
    {
        Directory.CreateDirectory(settings.VersionDirectory);
        using var guard=File.Open(Path.Combine(settings.VersionDirectory,".autoscan.lock"),FileMode.OpenOrCreate,FileAccess.Write,FileShare.None);
        using var session=new Session(settings.Root,settings.Definitions,settings.Language);
        var stamp=VersionStore.Stamp(session);
        if(VersionStore.Read(settings.VersionDirectory).Any(v=>v.Info.Stamp==stamp))return false;
        var build=ClientInventory.Build(session.Packs);
        VersionStore.Capture(session,settings,build==""?Path.GetFileName(settings.Root):build,settings.VersionDirectory,_=>{},ct);
        return true;
    }
}
