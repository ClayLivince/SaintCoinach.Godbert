using SaintCoinach.Paths;

namespace Godbert;

sealed class PathSettings
{
    public string Location { get; set; } = "";
    public string KeyFile { get; set; } = "";
    public string Cache { get; set; } = Path.Combine(Settings.Folder,"paths");
    public string ReviewRoot { get; set; } = Path.Combine(Settings.Folder,"reviews");
    public string Repository { get; set; } = "";
    public bool AutoUpdate { get; set; }
    public PathFeed Feed()
    {
        if (!File.Exists(KeyFile)) throw new FileNotFoundException("Choose the trusted public key first.");
        var key = File.ReadAllText(KeyFile);
        if (!key.StartsWith("-----BEGIN PUBLIC KEY-----")) throw new InvalidDataException("Select a public PEM key.");
        return new(Location,key,Cache);
    }
}

sealed class PathsPage : Page
{
    readonly ListBox list = new();
    readonly TextBox search = Input("Pack, source, client or batch ID");
    Named<string>[] batches = [];
    Dictionary<string,string> descriptions = [];
    readonly TextBox details = Output(), reason = Input("Review note");
    readonly TextBlock release = Label("",13,Accent), count = Label("",13,Muted);
    PathSettings Config => W.Pref.Paths!;
    byte[]? chosen;
    string? selectedFile, verified;
    bool busy;

    public PathsPage(Shell w) : base(w)
    {
        W.Pref.Paths ??= new();
        list.SelectionChanged += (_,_) =>
        {
            if (list.SelectedItem is Named<string> n) Run(() => Select(n.Value));
        };
        var header=H("*,Auto,Auto",release,Btn("Update",()=>Job(Update),true),Btn("Rollback",()=>Job(Rollback)));
        search.TextChanged += (_,_)=>Filter();
        var queue=V("Auto,Auto,*,Auto",count,search,list,Row(Btn("Refresh",Refresh),Btn("Load JSON",()=>Run(async()=>
        {
            if(await W.Pick("Open a path proposal") is {} file) await Select(file);
        })),Btn("Scan client",()=>Job(Scan),true)));
        var review=V("Auto,*,Auto,Auto",
            Row(Btn("Verify",()=>Job(Verify)),Btn("Queue locally",()=>Job(Stage)),Btn("Share",()=>Job(Share)),Btn("Submit GitHub PR",()=>Job(Submit))),
            details,reason,Row(Btn("Approve locally",()=>Job(()=>Decide(true))),Btn("Reject locally",()=>Job(()=>Decide(false))),Btn("Publish local�",()=>Job(Publish))));
        View=V("Auto,*",header,H("2*,3*",Card(queue),Card(review)));
        Refresh();
    }
    void Job(Func<Task> task)
    {
        if (busy) return;
        Run(async()=>
        {
            busy=true;
            View.IsEnabled=false;
            try { await task(); }
            finally { busy=false; View.IsEnabled=true; }
        });
    }
    void Refresh()
    {
        selectedFile=verified=null; chosen=null; reason.Text="";
        try
        {
            var v=Config.Feed().Installed();
            release.Text=v==null?"No installed release":$"Release {v.Sequence}   ·   {v.Shards.Count():N0} packs   ·   {v.Shards.Sum(x=>x.Count):N0} paths";
        }
        catch(Exception e) { release.Text=Error(e); }
        string dir=Path.Combine(Config.ReviewRoot,"queue");
        var labels=new Dictionary<string,string>();
        descriptions.Clear();
        var index=Path.Combine(Config.ReviewRoot,"review.tsv");
        if(File.Exists(index))
            foreach(var line in File.ReadLines(index).Skip(1))
            {
                var parts=line.Split('\t');
                if(parts.Length>=5) labels[parts[0]]=$"{parts[1]}   {parts[2]}   ·   {parts[4]}   {parts[3]}";
            }
        var files=Directory.Exists(dir)?Directory.GetFiles(dir,"*.json"):[];
        batches=files.Select(f=>new Named<string>(labels.GetValueOrDefault(Path.GetFileNameWithoutExtension(f))??Path.GetFileName(f),f))
            .OrderBy(n=>n.ToString()).ToArray();
        Filter();
        details.Text="Select a proposal to verify it against this client. Approval stays local until a signed release is published.";
    }
    void Filter()
    {
        var term=search.Text?.Trim()??"";
        var matches=batches.Where(b=>b.ToString().Contains(term,StringComparison.OrdinalIgnoreCase) ||
            b.Value.Contains(term,StringComparison.OrdinalIgnoreCase) ||
            descriptions.GetValueOrDefault(Path.GetFileNameWithoutExtension(b.Value),"").Contains(term,StringComparison.OrdinalIgnoreCase)).ToArray();
        selectedFile=verified=null; chosen=null; details.Text=""; reason.Text="";
        list.ItemsSource=matches;
        count.Text=$"LOCAL REVIEW   /   {matches.Length:N0} of {batches.Length:N0} batches";
    }
    async Task Select(string path)
    {
        chosen=null; verified=null; selectedFile=path; reason.Text="";
        if(new FileInfo(path).Length>1048576) throw new InvalidDataException("Proposal exceeds 1 MiB");
        var bytes=await File.ReadAllBytesAsync(path,Lifetime.Token);
        var p=Proposal.Parse(bytes);
        if(path!=selectedFile || Lifetime.IsCancellationRequested) return;
        chosen=bytes;
        details.Text=$"{p.Paths.Length} paths   ·   {Path.GetFileName(path)}\n"+string.Join("\n",p.Paths.Select(c=>$"{c.Pack}  {c.Path}"));
        W.Status("Loaded. Verify against the active game before approving.");
    }
    async Task Publish()
    {
        var feed=Config.Feed();
        var seed=Path.Combine(Config.ReviewRoot,"seed");
        var approved=Path.Combine(Config.ReviewRoot,"approved");
        if (!Path.IsPathFullyQualified(feed.Location) || !Directory.Exists(seed) || !Directory.Exists(approved))
            throw new InvalidOperationException("Local maintainers only. A local feed, seed and approved folder are required.");
        var release=new PathFeed(feed.Location,feed.PublicKey,feed.Location);
        string manifest=Path.Combine(feed.Location,"manifest.json");
        long sequence=File.Exists(manifest) ? checked(release.Verify(File.ReadAllBytes(manifest)).Sequence+1) : 1;
        if (await W.Pick($"Publish local release {sequence} � select matching private PEM") is not {} key) return;
        using var signer=System.Security.Cryptography.ECDsa.Create();
        signer.ImportFromPem(await File.ReadAllTextAsync(key));
        if (signer.ExportSubjectPublicKeyInfoPem().ReplaceLineEndings().Trim()!=feed.PublicKey.ReplaceLineEndings().Trim())
            throw new InvalidOperationException("The signing key does not match the saved public key.");
        W.Status($"Signing local release {sequence}�");
        await Task.Run(()=>Publisher.Publish(seed,approved,feed.Location,key,sequence,"local"));
        await Update();
    }
    async Task Update()
    {
        var ct=Begin("Checking signed feed…");
        var progress=new Progress<string>(s=>{ if(!ct.IsCancellationRequested) W.Status(s); });
        var version=await Task.Run(()=>Config.Feed().Update(ct,progress),ct);
        Refresh(); W.Status($"Installed release {version.Sequence}. Reopen Explorer to load the new names.");
    }
    async Task Rollback()
    {
        var ct=Begin("Checking previous release…");
        var version=await Task.Run(()=>Config.Feed().Rollback(),ct);
        Config.AutoUpdate=false; W.Pref.Save();
        Refresh(); W.Status($"Restored release {version.Sequence}. Startup updates paused.");
    }
    async Task Scan()
    {
        var feed=Config.Feed();
        if(feed.Installed()==null) { W.Status("Install a release before scanning."); return; }
        var ct=Begin("Scanning sheets and client indexes…");
        string destination=Path.Combine(Config.ReviewRoot,"scans",DateTime.UtcNow.ToString("yyyyMMdd-HHmmss")+"-"+Guid.NewGuid().ToString("N")[..6]);
        string client=W.Pref.Root, defs=Directory.Exists(S.Game.DefinitionSource)?S.Game.DefinitionSource:W.Pref.Definitions;
        var progress=new Progress<string>(s=>{ if(!ct.IsCancellationRequested) W.Status(s); });
        var root=Config.ReviewRoot;
        var result=await Task.Run(()=>AutomaticReview.Scan(client,destination,root,feed,defs,
            ((IProgress<string>)progress).Report,ct),ct);
        Refresh();
        details.Text=$"Approved locally   {result.Approved:N0}   ·   Pending   {result.Pending:N0}\nScan results   {destination}";
        W.Status($"{result.Approved:N0} paths approved locally, {result.Pending:N0} pending. Nothing uploaded.");
    }

    async Task Verify()
    {
        if (chosen is not {} data) { W.Status("Choose a proposal."); return; }
        var ct=Begin("Verifying hashes and data locations…");
        var client=W.Pref.Root;
        string temp=Path.Combine(Path.GetTempPath(),"gb-check-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            string path=Path.Combine(temp,"batch.json");
            await File.WriteAllBytesAsync(path,data,ct);
            await Task.Run(()=>ClientScanner.Run([client,temp,"","--verify",path],_=>{},ct,definitions:""),ct);
            if(chosen==data) verified=PathFeed.Digest(data);
            W.Status("All paths confirmed on this client.");
        }
        finally { Directory.Delete(temp,true); }
    }
    async Task Stage()
    {
        if(chosen is not {} data) return;
        string status=await Task.Run(()=>Review.Stage(Config.ReviewRoot,data));
        Refresh(); W.Status(status);
    }
    async Task Share()
    {
        if(chosen is not {} data || verified!=PathFeed.Digest(data)) { W.Status("Verify this proposal first.");return; }
        var id=await new Sharing(W.Pref).Submit("paths",data,Begin("Sharing verified paths…"));
        W.Status("Submitted for Hub review · "+id[..12]);
    }
    async Task Submit()
    {
        if(chosen is not {} data || verified!=PathFeed.Digest(data)) { W.Status("Verify this proposal first."); return; }
        var repo=Config.Repository;
        if (string.IsNullOrEmpty(repo)) throw new InvalidOperationException("Save a GitHub repository before submitting.");
        var ct=Begin("Submitting PR to "+repo);
        var link=await Review.Submit(repo,data,ct,W.Pref.Access.Read(AccessKeys.Paths));
        details.Text=link+"\n"+details.Text;
        W.Status(link);
    }
    Task Decide(bool approve)
    {
        if(chosen is not {} data) return Task.CompletedTask;
        string id=Review.Id(data);
        if(selectedFile!=Path.Combine(Config.ReviewRoot,"queue",id+".json"))
            throw new InvalidOperationException("Queue locally first.");
        if(approve && verified!=PathFeed.Digest(data)) throw new InvalidOperationException("Verify this proposal first.");
        Review.Decide(Config.ReviewRoot,id,approve,reason.Text??"",PathFeed.Digest(data));
        Refresh(); W.Status(approve?"Approved locally. Awaiting signed release.":"Rejected locally.");
        return Task.CompletedTask;
    }
}
