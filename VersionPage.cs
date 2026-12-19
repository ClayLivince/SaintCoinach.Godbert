using System.Text;
using Avalonia.Controls.Templates;

namespace Godbert;

sealed record VersionSelection(string Kind,string Scope,HashSet<string> Keys,string Description)
{
    public bool Matches(string kind,string scope,string id) => Kind!=kind || Scope!=scope || Keys.Contains(id);
}

sealed class VersionPage : Page
{
    const int Size = 150;
    readonly TextBox label=Input("Patch name or build"), scopeQuery=Input("Filter categories"), query=Input("ID, name or path");
    readonly ComboBox target=new(){HorizontalAlignment=HorizontalAlignment.Stretch,PlaceholderText="Scan to start"},
        prior=new(){HorizontalAlignment=HorizontalAlignment.Stretch,PlaceholderText="No comparison"},
        kind=Choice(new[]{"Sheets","Rows","Studio","Icons","Icon sets","Maps","Files"}),
        mode=Choice(new[]{"All in target","Target only (+)","Baseline only (−)"});
    readonly CheckBox exact=new(){Content="Exact ID"};
    readonly TextBlock notice=Label("",13,Muted), count=Label("",13,Muted), warning=Label("",12,Muted);
    readonly ListBox scopes=new(), results=new();
    readonly TextBox timeline=Output();
    readonly Button prev,next,scan,open,apply;
    readonly Grid browser;
    readonly Dictionary<(string,string,string),Dictionary<string,long>> counts=new();
    CancellationTokenSource grouping=new();
    bool groupingBusy;
    readonly string stamp;
    Snapshot[] history=[];
    Coverage[] groups=[];
    int page, generation;
    bool changing, capturing;
    VersionKey? requested;
    CancellationTokenSource lookup=new();
    Snapshot? Selected=>target.SelectedItem as Snapshot;
    Snapshot? Baseline=>prior.SelectedItem as Snapshot;
    Snapshot? Source=>mode.SelectedIndex==2 ? Baseline : Selected;
    Snapshot? Except=>mode.SelectedIndex switch {1=>Baseline,2=>Selected,_=>null};
    string Kind=>kind.SelectedItem as string ?? "Sheets";
    string Scope=>(scopes.SelectedItem as Coverage)?.Scope??"";
    VersionKey? Item=>results.SelectedItem as VersionKey;

    public VersionPage(Shell shell,VersionKey? focus):base(shell)
    {
        requested=focus;
        stamp=VersionStore.Stamp(S);
        var build=ClientInventory.Build(S.Packs);
        label.Text=build=="" ? Path.GetFileName(W.Pref.Root) : build;
        scan=Btn("Scan current client",()=>Run(Scan),true);
        var top=H("*,Auto",label,scan);
        ToolTip.SetTip(scan,W.Pref.VersionDirectory);
        var pickers=H("Auto,*,Auto,*,Auto",Label("Target",13,Muted),target,Label("Baseline",13,Muted),prior,mode);
        prev=Btn("‹",()=>{if(page>0){page--;Refresh(false);}});
        next=Btn("›",()=>{page++;Refresh(false);});
        open=Btn("Open",()=>Open(false),true);
        apply=Btn("Filter page",()=>Open(true));
        var toolbar=H("Auto,*,Auto,Auto,Auto",kind,query,exact,Btn("Search",()=>Refresh()),Btn("Export CSV",()=>Run(Export)));
        var left=Card(V("Auto,*,Auto",scopeQuery,scopes,warning),8);
        var center=Card(V("Auto,*,Auto",H("*,Auto,Auto",count,prev,next),results,Row(open,apply,Btn("Copy ID",()=>W.Copy(Item?.Id)))),8);
        var right=Card(V("Auto,*",Label("OBSERVATIONS  /  SCAN ORDER",12,Accent),timeline),8);
        InlineDiff.Compact(target,S.Lang);
        InlineDiff.Compact(prior,S.Lang);
        pickers.MaxWidth=760;
        pickers.HorizontalAlignment=HorizontalAlignment.Right;
        pickers.Width=680;
        shell.Comparison.Content=pickers;
        browser=V("Auto,Auto,*",notice,toolbar,H("230,*,275",left,center,right));
        pickers.Bind(Control.IsEnabledProperty,browser.GetObservable(Control.IsEnabledProperty));
        View=V("Auto,*",top,browser);
        ToolTip.SetTip(apply,"Open this category with all matches from the selected snapshot comparison.");
        ToolTip.SetTip(exact,"Match the entire ID. Studio examples: Action:9, ModelChara:4819.");
        scopes.ItemTemplate=new FuncDataTemplate<Coverage>((v,_)=>{
            var t=Label(v?.ToString()??"",13);
            if(v!=null)ToolTip.SetTip(t,v+" "+v.Warning);
            return t;
        });
        results.ItemTemplate=new FuncDataTemplate<VersionKey>((v,_)=>{
            var t=Label(v?.ToString()??"",13);
            if(v!=null)ToolTip.SetTip(t,v.ToString());
            return t;
        });
        target.SelectionChanged+=(_,_)=>{if(!changing)Rebase();};
        prior.SelectionChanged+=(_,_)=>{if(!changing)Regroup();};
        kind.SelectionChanged+=(_,_)=>{if(!changing){query.Text="";exact.IsChecked=false;scopeQuery.Text="";Regroup();}};
        mode.SelectionChanged+=(_,_)=>{if(!changing)Regroup();};
        scopes.SelectionChanged+=(_,_)=>{if(!changing)Refresh();};
        scopeQuery.TextChanged+=(_,_)=>{if(!changing)ListScopes(Scope);};
        results.SelectionChanged+=(_,_)=>Inspect();
        results.DoubleTapped+=(_,_)=>Open(false);
        Enter(query,()=>Refresh());
        Reload();
    }

    void Reload(string? preferred=null)
    {
        history=VersionStore.Read(W.Pref.VersionDirectory);
        changing=true;
        target.ItemsSource=history;
        target.SelectedItem=history.FirstOrDefault(x=>x.File==preferred)??history.FirstOrDefault(x=>x.Info.Stamp==stamp)??history.FirstOrDefault();
        if(requested is {} item)
        {
            kind.SelectedItem=item.Kind;
            query.Text=item.Id;
            exact.IsChecked=item.Id!="";
        }
        changing=false;
        browser.IsEnabled=history.Length!=0;
        if(history.Length==0)
        {
            notice.Text="No snapshots yet. Scan a baseline before patching, then scan again after updating.";
            W.Status("Scans stay local unless sharing is enabled. See Sharing for status.");
            return;
        }
        Rebase();
    }

    void Rebase()
    {
        changing=true;
        var other=history.Where(v=>v!=Selected).ToArray();
        prior.ItemsSource=other;
        prior.SelectedItem=other.FirstOrDefault(x=>x.Info.Client==Selected?.Info.Client && x.Info.Language==Selected.Info.Language &&
            x.Info.Captured<Selected.Info.Captured)??other.FirstOrDefault(x=>x.Info.Captured<Selected?.Info.Captured)??other.FirstOrDefault();
        mode.IsEnabled=other.Length!=0;
        mode.SelectedIndex=requested==null && Baseline!=null && Baseline.Info.Captured<Selected?.Info.Captured ? 1 : 0;
        changing=false;
        Regroup();
        requested=null;
    }

    void Regroup()
    {
        if(Source is not {} source)return;
        ToolTip.SetTip(target,Selected?.ToString());
        ToolTip.SetTip(prior,Baseline?.ToString());
        var both=Except!=null;
        bool uncertain=source.Info.Partial || source.Info.TablesOnly || Except?.Info.Partial==true || Except?.Info.TablesOnly==true ||
            (both && (source.Info.Language!=Except!.Info.Language || source.Info.Client!=Except.Info.Client));
        notice.Text=!both ? $"{source.Info.Count:N0} entries · Presence in one snapshot does not establish a release date." :
            uncertain ? "Different clients, languages or incomplete data. Differences are observations, not confirmed additions or removals."
            : "Membership difference between the two selected builds. The first scan is a baseline.";
        if(source.Shared)notice.Text+="  ·  Community IDs only. Times reflect receipt.";
        else if(source.Info.Stamp!=stamp) notice.Text+="  ·  Switch to the matching client to open results.";
        grouping.Cancel();grouping.Dispose();grouping=CancellationTokenSource.CreateLinkedTokenSource(Lifetime.Token);
        var ct=grouping.Token;
        groupingBusy=false;
        var focus=requested?.Scope??"";
        var category=Kind;
        var totals=VersionStore.Scopes(source).Where(c=>c.Kind==category).ToArray();
        if(focus!="" && !totals.Any(g=>g.Scope==focus))
            totals=[new Coverage(category,focus,0,"Category absent from this scan."),..totals];
        if(Except is not {} other){groups=totals;ListScopes(focus);return;}
        var baseline=VersionStore.Scopes(other).Where(c=>c.Kind==category).ToDictionary(c=>c.Scope);
        var cacheKey=(source.File,other.File,category);
        void SetCounts(Dictionary<string,long> delta)
        {
            groups=totals.Select(g=>g with {
                Count=delta.GetValueOrDefault(g.Scope),
                Warning=baseline.TryGetValue(g.Scope,out var priorGroup) && priorGroup.Warning!=""
                    ? $"Comparison incomplete: {priorGroup.Warning}" : g.Warning
            }).OrderByDescending(g=>g.Count).ThenBy(g=>g.Scope,StringComparer.Ordinal).ToArray();
            groupingBusy=false;
            ListScopes(focus);
        }
        if(counts.TryGetValue(cacheKey,out var cached)){SetCounts(cached);return;}
        Work.Cancel();generation++;
        groupingBusy=true;
        changing=true;scopes.ItemsSource=null;results.ItemsSource=null;changing=false;
        prev.IsEnabled=next.IsEnabled=apply.IsEnabled=open.IsEnabled=false;
        count.Text="Counting differences…";
        Run(async ()=>{
            try
            {
                var delta=await Task.Run(()=>VersionStore.Counts(source,other,category,ct),ct);
                if(ct.IsCancellationRequested)return;
                counts[cacheKey]=delta;
                SetCounts(delta);
            }
            catch(Exception) when(ct.IsCancellationRequested){}
            finally { if(!ct.IsCancellationRequested)groupingBusy=false; }
        });
    }

    void ListScopes(string scope)
    {
        if(groupingBusy)return;
        changing=true;
        var filtered=groups.Where(c=>c.Scope.Contains(scopeQuery.Text??"",StringComparison.OrdinalIgnoreCase)).ToArray();
        var all=new Coverage(Kind,"",filtered.Sum(s=>s.Count),"");
        scopes.ItemsSource=scopeQuery.Text is {Length:>0} ? filtered : new[]{all}.Concat(filtered).ToArray();
        scopes.SelectedItem=filtered.FirstOrDefault(x=>x.Scope==scope);
        if(scopes.SelectedIndex<0 && scopes.ItemCount>0)scopes.SelectedIndex=0;
        changing=false;
        Refresh();
    }

    void Refresh(bool reset=true)
    {
        if(groupingBusy||capturing||Source is not {} src)return;
        if(reset)page=0;
        var key=Scope;
        var selected=scopes.SelectedItem as Coverage;
        var other=Except;
        var category=Kind;
        var text=query.Text?.Trim()??"";
        bool match=exact.IsChecked==true;
        var offset=page*Size;
        var ct=Begin("Comparing snapshots…");
        var serial=++generation;
        results.ItemsSource=null;
        prev.IsEnabled=next.IsEnabled=open.IsEnabled=apply.IsEnabled=false;
        count.Text="Reading…";
        var incomplete=groups.Count(g=>g.Warning!="");
        warning.Text=key=="" ? $"{groups.Length} groups · {incomplete} notices" : selected?.Warning??"";
        ToolTip.SetTip(warning,warning.Text);
        if(selected==null){count.Text="No matching categories";W.Status("No matching categories");return;}
        Run(async ()=>{
            try
            {
                var rows=await Task.Run(()=>VersionStore.Find(src,other,category,key,text,match,ct,offset,Size+1).ToArray(),ct);
                if(ct.IsCancellationRequested||serial!=generation)return;
                next.IsEnabled=rows.Length>Size;prev.IsEnabled=page>0;
                results.ItemsSource=rows.Take(Size).ToArray();
                count.Text=rows.Length==0?"No matches":$"{offset+1:N0}–{offset+Math.Min(Size,rows.Length):N0}"+(next.IsEnabled?"   ·   more":"");
                if(rows.Length>0)results.SelectedIndex=0;
                else if(match && text!="" && key!="")Inspect(new VersionKey(category,key,text));
                apply.IsEnabled=src.Info.Stamp==stamp && rows.Length>0 && (key!="" || groups.Length==1);
                W.Status($"{src.Info.Label} · {category} · counts follow the comparison before text search. Double-click a result to open it.");
            }
            catch(Exception) when(ct.IsCancellationRequested){}
        });
    }

    void Inspect(VersionKey? fallback=null)
    {
        lookup.Cancel();lookup.Dispose();
        lookup=CancellationTokenSource.CreateLinkedTokenSource(Lifetime.Token);
        var ct=lookup.Token;
        open.IsEnabled=Item!=null && Source?.Info.Stamp==stamp;
        timeline.Text="";
        if((Item??fallback) is not {} item)return;
        var snapshots=history;
        Run(async ()=>{
            var text=await Task.Run(()=>VersionStore.Timeline(snapshots,item,ct),ct);
            if(ct.IsCancellationRequested)return;
            timeline.Text=$"{item.Kind}  /  {item.Scope}\n{item.Id}\n{item.Caption}\n\n"+text;
        });
    }

    void Open(bool filtered)
    {
        if(Item is not {} item || Source is not {} src || src.Info.Stamp!=stamp)return;
        if(!filtered){W.OpenVersion(item,null);return;}
        var other=Except;
        var text=query.Text?.Trim()??"";
        var match=exact.IsChecked==true;
        var ct=Begin("Preparing page filter…");
        Run(async ()=>{
            var keys=await Task.Run(()=>VersionStore.Find(src,other,item.Kind,item.Scope,text,match,ct).Select(x=>x.Id).ToHashSet(),ct);
            ct.ThrowIfCancellationRequested();
            W.OpenVersion(item,new(item.Kind,item.Scope,keys,$"{src.Info.Label} · {item.Scope} · {keys.Count:N0}"));
        });
    }

    internal bool Scanning=>capturing;
    internal void NewHistory()
    {
        if(!capturing && history.Length==0)Reload();
        else if(!capturing)W.Status("History updated. Reopen Versions to refresh the snapshot list.");
    }
    async Task Scan()
    {
        if(capturing)return;
        var name=label.Text?.Trim()??"";
        if(name==""){W.Status("Enter a version label.");return;}
        var ct=Begin("Scanning current client…");
        capturing=true;
        scan.IsEnabled=browser.IsEnabled=false;
        W.ResetIdle();
        var settings=W.Pref.ConnectionCopy();
        var progress=new Progress<string>(s=>{if(!ct.IsCancellationRequested)W.Status(s);});
        try
        {
            var snapshot=await Task.Run(()=>VersionStore.Capture(S,settings,name,settings.VersionDirectory,((IProgress<string>)progress).Report,ct),ct);
            ct.ThrowIfCancellationRequested();
            capturing=false;
            scopeQuery.Text=query.Text="";exact.IsChecked=false;
            Reload(snapshot.File);
            W.ResetIdle();
        }
        finally {capturing=false;scan.IsEnabled=true;browser.IsEnabled=history.Length>0;}
    }

    async Task Export()
    {
        if(Source is not {} src || scopes.SelectedItem==null)return;
        var other=Except;var category=Kind;var section=Scope;var text=query.Text?.Trim()??"";bool match=exact.IsChecked==true;
        if(await W.Save($"{src.Info.Label}-{category}.csv") is not {} file)return;
        var ct=Begin("Exporting all matches…");
        await Task.Run(()=>{
            string tmp=file+Guid.NewGuid().ToString("N")+".tmp";
            static string Csv(string s)=>"\""+(s.Length>0 && "=+-@".Contains(s[0])?"'":"")+s.Replace("\"","\"\"")+"\"";
            try
            {
                using(var writer=new StreamWriter(tmp,false,new UTF8Encoding(true)))
                {
                    writer.WriteLine("Target,Except,Kind,Scope,ID,Caption");
                    foreach(var row in VersionStore.Find(src,other,category,section,text,match,ct))
                        writer.WriteLine(string.Join(",",new[]{src.Info.Label,other?.Info.Label??"",category,row.Scope,row.Id,row.Caption}.Select(Csv)));
                }
                ct.ThrowIfCancellationRequested();
                File.Move(tmp,file,true);
            }
            finally{if(File.Exists(tmp))File.Delete(tmp);}
        },ct);
        W.Status("Saved "+file);
    }

    public override void Cancel(){grouping.Cancel();groupingBusy=false;base.Cancel();}
    public override void Dispose(){base.Dispose();lookup.Cancel();lookup.Dispose();grouping.Cancel();grouping.Dispose();}
}
