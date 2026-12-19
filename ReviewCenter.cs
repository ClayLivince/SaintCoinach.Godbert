using System.Text.Json;
using SaintCoinach.Distribution;

namespace Godbert;

sealed class ReviewCenter : Page
{
    readonly DefinitionReview hub;
    readonly DefinitionCatalog catalog;
    readonly TextBox branch,message=Input("Submission title or review reason"),number=Input("PR #");
    readonly ListBox inbox=new();
    readonly ComboBox file=new(){HorizontalAlignment=HorizontalAlignment.Stretch};
    readonly TextBox left=Output(),right=Output();
    readonly TextBlock status=Label("",13,Muted);
    readonly PathsPage paths;
    readonly Grid panel;
    string? selected;
    Submission? proposal;
    (int Number,string Sha,string Id,string Repo)? remote;
    bool busy;
    string Client=>W.Pref.Root;

    public ReviewCenter(Shell w):base(w)
    {
        catalog=w.Pref.Catalog;
        hub=catalog.Hub(Client);
        paths=new PathsPage(w);
        branch=Input("Branch",catalog.Branch);
        inbox.SelectionChanged+=(_,_)=>{
            if(inbox.SelectedItem is Named<string> row)
            {
                try { Show(hub.Load(row.Value),row.Value); }
                catch(Exception e){ W.Fail(e); }
            }
        };
        file.SelectionChanged+=(_,_)=>{try { Diff(); }catch(Exception e){ W.Fail(e); }};
        var queue=V("Auto,*,Auto",Label("PENDING REVIEWS",12,Muted),inbox,
            Row(Btn("Import",()=>Job(Import)),Btn("Export",()=>Job(Export)),Btn("Share",()=>Job(Share))));
        var diff=V("Auto,Auto,*,Auto,Auto",file,H("*,*",Label("Approved",13,Muted),Label("Proposed",13,Accent)),
            H("*,*",left,right),message,Row(Btn("Verify",()=>Job(Verify)),Btn("Samples",()=>Job(Samples)),Btn("Approve locally",()=>Job(()=>Decide(true)),true),
            Btn("Reject locally",()=>Job(()=>Decide(false))),Btn("Open sheet",OpenSheet)));
        var previous=new ComboBox{PlaceholderText="Branches",ItemsSource=hub.Branches().ToArray(),MinWidth=120};
        previous.SelectionChanged+=(_,_)=>{if(previous.SelectedItem is string name)branch.Text=name;};
        var github=new Expander{Header="GitHub  �  "+catalog.Repository,HorizontalAlignment=HorizontalAlignment.Stretch,
            Content=H("Auto,*,Auto,Auto",Btn("Create GitHub PR",()=>Job(Push)),number,Btn("Load PR",()=>Job(LoadPr)),Btn("Send PR review",()=>Job(ReviewPr)))};
        panel=V("Auto,Auto,*,Auto",
            H("*,Auto,Auto,Auto,Auto,Auto,Auto",branch,previous,Btn("Open / create",()=>Job(Checkout)),Btn("Sync",()=>Job(Sync)),Btn("Edit",()=>Job(Edit)),
                Btn("Preview",()=>Job(Preview)),Btn("Submit locally",()=>Job(Submit),true)),
            H("*,Auto",status,Actions("Releases",("Publish locally",()=>Job(Publish)),("Install latest",()=>Job(()=>Install(false))),
                ("Rollback",()=>Job(()=>Install(true))),("Use bundled",()=>Job(Bundled)),("History",History))),
            H("2*,5*",Card(queue),Card(diff)),github);
        View=new TabControl{ItemsSource=new TabItem[]{new(){Header="Definitions",Content=panel},new(){Header="Paths",Content=paths.View}}};
        Refresh();
        status.Text="Preparing the definition review workspace…";
        Job(async()=>{await Task.Run(()=>hub.Initialize(catalog.Baseline(Client))); Refresh();});
    }
    public override void Dispose(){ paths.Dispose(); base.Dispose(); }
    string Branch=>branch.Text?.Trim()??"";
    string Note=>string.IsNullOrWhiteSpace(message.Text)?throw new ArgumentException("Enter a title or reason"):message.Text.Trim();
    void Job(Func<Task> work)
    {
        if(busy)return;
        busy=true;panel.IsEnabled=false;
        Run(async()=>{try{await work();}finally{busy=false;panel.IsEnabled=true;}});
    }
    void Refresh()
    {
        selected=null;proposal=null;file.ItemsSource=null;left.Text=right.Text="";
        var items=hub.Pending().Select(id=>new Named<string>(id[..10]+"   "+Short(hub.Load(id).Message,34),id)).ToArray();
        inbox.ItemsSource=items;
        string version="bundled / local";
        try { if(catalog.PublicKey!="" && catalog.Feed(Client).Installed() is {} r) version="cached v"+r.Sequence; }
        catch(Exception e){version=e.Message;}
        status.Text=$"{items.Length} pending    /    {version}    /    active: {S.Game.DefinitionSource}";
        ToolTip.SetTip(status,DefinitionCatalog.Home);
    }
    void Show(Submission p,string? id)
    {
        proposal=p; selected=id;
        file.ItemsSource=p.Changes.Select(c=>c.File).ToArray();file.SelectedIndex=0;Diff();
        status.Text=$"{p.Branch}   /   {p.Message}   /   {p.Changes.Length} files";
    }
    void Diff()
    {
        if(proposal==null||file.SelectedIndex<0)return;
        var c=proposal.Changes[file.SelectedIndex];
        var path=Path.Combine(hub.Current,c.File);
        var old=File.Exists(path)?File.ReadAllBytes(path):null;
        var lines=new List<string>();var values=new List<string>();
        void Compare(string key,JsonElement a,JsonElement b)
        {
            if(lines.Count>=400)return;
            if(a.ValueKind==b.ValueKind && a.ValueKind==JsonValueKind.Object)
            {
                foreach(var name in a.EnumerateObject().Concat(b.EnumerateObject()).Select(x=>x.Name).Distinct())
                { a.TryGetProperty(name,out var x); b.TryGetProperty(name,out var y); Compare(key+"."+name,x,y); }
            }
            else if(a.ValueKind==b.ValueKind && a.ValueKind==JsonValueKind.Array)
            {
                for(int i=0;i<Math.Max(a.GetArrayLength(),b.GetArrayLength())&&lines.Count<400;i++)
                    Compare(key+"["+i+"]",i<a.GetArrayLength()?a[i]:default,i<b.GetArrayLength()?b[i]:default);
            }
            else if(a.ValueKind!=b.ValueKind || a.ToString()!=b.ToString())
            {
                lines.Add(key+"\n"+Short(a.ValueKind==JsonValueKind.Undefined?"(missing)":a.GetRawText(),1200));
                values.Add(key+"\n"+Short(b.ValueKind==JsonValueKind.Undefined?"(missing)":b.GetRawText(),1200));
            }
        }
        using var previous=old==null?null:JsonDocument.Parse(old);
        using var next=JsonDocument.Parse(c.Content);
        Compare("$",previous?.RootElement??default,next.RootElement);
        left.Text=string.Join("\n\n",lines);right.Text=string.Join("\n\n",values);
        if(lines.Count==0) left.Text=right.Text="Formatting only";
        if(lines.Count>=400) W.Status("Showing first 400 differences. Export for full review.");
    }
    void OpenSheet()
    {
        if(file.SelectedItem is string name&&!name.Contains('/')) W.OpenEditor(Path.GetFileNameWithoutExtension(name));
    }
    async Task Edit()
    {
        if(W.Pref.Definitions!=hub.Work(Branch)) await Checkout();
        if(W.Pref.Definitions==hub.Work(Branch)) W.OpenEditor();
    }
    async Task Checkout()
    {
        var name=Branch;
        W.Pref.Definitions=await Task.Run(()=>hub.Checkout(name));
        catalog.Branch=name;W.Pref.Save();await W.Connect(8);
    }
    async Task Sync()
    {
        string name=Branch;
        string path=await Task.Run(()=>hub.Sync(name));
        if(W.Pref.Definitions==path) await W.Connect(8);
        W.Status("Synced with approved versions. Local edits retained.");
    }
    async Task Preview()
    {
        var name=Branch;var text=message.Text??"";
        var p=await Task.Run(()=>hub.Compare(name,text));
        inbox.SelectedIndex=-1; Show(p,null);
    }
    async Task Submit()
    {
        var name=Branch;var note=Note;
        var id=await Task.Run(()=>hub.Submit(JsonSerializer.SerializeToUtf8Bytes(hub.Compare(name,note))));
        Select(id);
    }
    void Select(string id)
    {
        Refresh();inbox.SelectedItem=inbox.Items.OfType<Named<string>>().Single(i=>i.Value==id);
    }
    async Task Share()
    {
        var item=hub.Load(Selected);
        var token=Begin("Verifying submission…");
        await Task.Run(()=>hub.Verify(item),token);
        var id=await new Sharing(W.Pref).Submit("definitions",JsonSerializer.SerializeToUtf8Bytes(item),token);
        W.Status("Submitted for Hub review · "+id[..12]);
    }
    async Task Import()
    {
        if(await W.Pick("Import definition submission") is not {} path)return;
        if(new FileInfo(path).Length>8388608)throw new IOException("Too large");
        Select(hub.Submit(await File.ReadAllBytesAsync(path)));
    }
    string Selected=>selected??throw new InvalidOperationException("Select a pending submission");
    async Task Export()
    {
        var p=hub.Load(Selected);
        if(await W.Save(Selected+".json") is {} path)await File.WriteAllBytesAsync(path,JsonSerializer.SerializeToUtf8Bytes(p));
    }
    async Task Verify()
    {
        var p=hub.Load(Selected);await Task.Run(()=>hub.Verify(p));W.Status("All active client layouts verified");
    }
    async Task Samples()
    {
        if(file.SelectedItem is not string name || name.Contains('/')) throw new IOException("Select a sheet definition");
        var p=hub.Load(Selected);
        string sheet=Path.GetFileNameWithoutExtension(name),client=Client;
        var lang=S.Lang;
        var token=Begin("Validating and reading samples");
        var result=await Task.Run(()=>
        {
            var version=hub.Verify(p);
            using var source=new Session(client,hub.Current,lang);
            using var candidate=new Session(client,hub.Version(version),lang);
            var before=new Sheet(source,sheet,token);
            var after=new Sheet(candidate,sheet,token);
            string Describe(Sheet table)
            {
                var rows=table.Keys.Take(4).ToArray();
                return string.Join("\n\n",table.Fields.Take(512).Select(f=>
                    $"#{f.Column}   {f.Name}   {f.Type}   +{f.Offset}\n"+
                    string.Join("\n",rows.Select(row=>{var cell=table.Read(row,f,false);
                        return $"{row}   {Short(cell.Text,120)}   {cell.Target} {cell.Id}";}))));
            }
            return (Old:Describe(before),New:Describe(after));
        },token);
        left.Text=result.Old;right.Text=result.New;
        W.Status("First four rows, up to 512 columns. Reselect the file for JSON differences.");
    }
    async Task Decide(bool approve)
    {
        string id=Selected,note=Note;
        await Task.Run(()=>hub.Decide(id,approve,note));Refresh();W.Status(approve?"Approved locally":"Rejected locally");
    }
    async Task Publish()
    {
        string? path;
        if(catalog.PublicKey=="" && string.IsNullOrWhiteSpace(catalog.LocalFeed))
        {
            path=catalog.CreateLocalKey();
        }
        else if(catalog.LocalFeed==Path.Combine(DefinitionCatalog.Home,"feed")&&File.Exists(Path.Combine(DefinitionCatalog.Home,"local.pem")))
            path=Path.Combine(DefinitionCatalog.Home,"local.pem");
        else if((path=await W.Pick("Choose matching private signing PEM"))==null)return;
        W.Pref.Save();var feed=catalog.Feed(Client);
        var r=await Task.Run(()=>hub.Publish(feed,File.ReadAllText(path)));
        W.Status($"Published v{r.Sequence} at {feed.Location}. Use Install latest to activate.");
    }
    async Task Install(bool rollback)
    {
        W.Pref.Save();var feed=catalog.Feed(Client);
        if(rollback){await Task.Run(()=>feed.Rollback());catalog.AutoUpdate=false;}
        else await Task.Run(()=>feed.Update(Lifetime.Token));
        catalog.UseRelease=true;W.Pref.Definitions="";W.Pref.Save();await W.Connect(8);
    }
    async Task Bundled()
    {
        catalog.UseRelease=false;W.Pref.Definitions="";W.Pref.Save();await W.Connect(8);
    }
    void History()
    {
        var folder=Path.Combine(catalog.ReviewRoot(),"decisions");
        status.Text="Review history / "+folder;
        left.Text=Directory.Exists(folder)?string.Join("\n\n",Directory.GetFiles(folder,"*.json").OrderByDescending(File.GetLastWriteTimeUtc).Take(100).Select(File.ReadAllText)):"No reviews yet";
        right.Text=catalog.PublicKey==""?"":string.Join("\n",new[]{catalog.Feed(Client).Current,catalog.Feed(Client).Previous}.Where(File.Exists).Select(f=>catalog.Feed(Client).Verify(File.ReadAllBytes(f))).Select(r=>$"v{r.Sequence}   {r.Revision}"));
    }
    async Task Push()
    {
        var p=hub.Load(Selected);await Task.Run(()=>hub.Verify(p));
        using var api=new GitHubDefinitions(catalog.Repository,Lifetime.Token,tokenValue:W.Pref.Access.Read(AccessKeys.Definitions));
        W.Status(await api.Submit(p,hub.Current));
    }
    async Task LoadPr()
    {
        var n=int.Parse(number.Text!);var repository=catalog.Repository;
        using var api=new GitHubDefinitions(repository,Lifetime.Token,tokenValue:W.Pref.Access.Read(AccessKeys.Definitions));
        var (p,sha)=await api.Read(n);
        var id=hub.Submit(JsonSerializer.SerializeToUtf8Bytes(p));
        remote=(n,sha,id,repository);Select(id);
    }
    async Task ReviewPr()
    {
        if(remote is not {} pr||pr.Id!=Selected)throw new IOException("Load the GitHub PR first");
        string reason=Note;
        var dialog=new Window{Title="GitHub review",Width=490,Height=160,WindowStartupLocation=WindowStartupLocation.CenterOwner};
        dialog.Content=Card(Col(Label(pr.Repo+" #"+pr.Number+" @ "+pr.Sha[..10]),Row(Btn("Approve PR",()=>dialog.Close(1)),Btn("Request changes",()=>dialog.Close(2)),Btn("Cancel",()=>dialog.Close(0)))));
        int decision=await dialog.ShowDialog<int>(W);
        if(decision==0)return;
        if(decision==1)await Verify();
        using var api=new GitHubDefinitions(pr.Repo,Lifetime.Token,tokenValue:W.Pref.Access.Read(AccessKeys.Definitions));
        W.Status(await api.Review(pr.Number,pr.Sha,decision==1,reason));
    }
}
