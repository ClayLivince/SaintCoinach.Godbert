using SaintCoinach.Distribution;
using SaintCoinach.Paths;
namespace Godbert;

sealed class SharingPage : Page
{
    internal Action RefreshSources {get;}
    internal Control Connections { get; }
    readonly TextBlock state=Label("",13,Accent);
    public void Report(string text){state.Text=text;ToolTip.SetTip(state,text);}
    public SharingPage(Shell w):base(w)
    {
        var p=w.Pref;
        var url=Input("https://hub.example.org",p.HubAddress);
        var scan=new CheckBox{Content="Scan Workspace clients after 45 s idle",IsChecked=p.IdleScan};
        var send=new CheckBox{Content="Share local inventories",IsChecked=p.ShareVersions};
        var pull=new CheckBox{Content="Fetch community history",IsChecked=p.PullVersions};
        var channel=Choice(new[]{"versions","definitions","paths"});
        var list=new ListBox();
        var summary=Label("Choose a channel and refresh.",13,Muted);
        var sources=Label("",13,Muted);
        Report(w.IdleStatus);
        void Describe()=>sources.Text="Signed releases   ·   definitions "+(p.Catalog.PublicKey==""?"need trusted key":"key configured")+
            "   ·   paths "+(File.Exists(p.Paths?.KeyFile)?"key configured":"need trusted key");
        RefreshSources=Describe;
        Describe();
        var fields=new Dictionary<string,TextBox>();
        var clear=new Dictionary<string,CheckBox>();
        Control Secret(string name,string role)
        {
            var box=fields[role]=Input("Optional token");
            box.PasswordChar='●';
            var forget=clear[role]=new CheckBox{Content="Remove"};
            return H("175,*,Auto",Label(name,14),box,forget);
        }
        var access=Label("",13,Accent);
        var definitions=Input("owner/repository",p.Catalog.Repository);
        var paths=Input("owner/repository",p.Paths?.Repository);
        Connections=new ScrollViewer{Content=Card(Col(Label("SAINTCOINACH HUB",13,Accent),url,
            Secret("Contribution token","WRITE"),Secret("Review token","REVIEW"),
            Label("GITHUB",13,Accent),H("175,*",Label("Definitions"),definitions),Secret("Definitions token",AccessKeys.Definitions),
            H("175,*",Label("Paths"),paths),Secret("Paths token",AccessKeys.Paths),
            Label("Stored with your Windows account. Hub tokens are specific to the saved address.",13,Muted),
            Row(Btn("Save connections",()=>Run(()=>{SaveKeys();return Task.CompletedTask;}),true),access)))};
        void UpdateHints()
        {
            foreach(var (role,box) in fields)
            {
                bool git=role is AccessKeys.Paths or AccessKeys.Definitions;
                box.PlaceholderText=p.Access.Has(role,git?"":url.Text?.Trim().TrimEnd('/')??"")?"Saved · enter to replace":"Optional token";
            }
        }
        url.TextChanged+=(_,_)=>UpdateHints();
        UpdateHints();
        void SaveKeys()
        {
            var address=url.Text?.Trim()??"";
            if(address!="")address=new Sharing(address).Root;
            var keys=new AccessKeys{Protected=new(p.Access.Protected)};
            foreach(var (role,box) in fields)
            {
                bool git=role is AccessKeys.Paths or AccessKeys.Definitions;
                var value=box.Text?.Trim()??"";
                if(!git && address=="" && value!="")throw new ArgumentException("Enter a Hub address.");
                if(clear[role].IsChecked==true || value!="")keys.Store(role,clear[role].IsChecked==true?"":value,git?"":address);
            }
            if(address!=p.HubAddress){p.ShareVersions=p.PullVersions=false;send.IsChecked=pull.IsChecked=false;}
            if(!keys.Has("WRITE",address)){p.ShareVersions=false;send.IsChecked=false;}
            p.HubAddress=address;p.Access=keys;
            p.Catalog.Repository=definitions.Text?.Trim()??"";
            (p.Paths??=new()).Repository=paths.Text?.Trim()??"";
            w.ResetIdle();p.Save();list.ItemsSource=null;
            foreach(var box in fields.Values)box.Text="";
            foreach(var box in clear.Values)box.IsChecked=false;
            UpdateHints();Describe();access.Text="Saved";
        }
        void Save()
        {
            string address=p.HubAddress;
            if(address=="" && (send.IsChecked==true||pull.IsChecked==true))throw new ArgumentException("Specify a Hub URL first.");
            if(send.IsChecked==true && !p.Access.Has("WRITE",address))
                throw new InvalidOperationException("Enter a contribution token in Connections first.");
            p.IdleScan=scan.IsChecked==true;p.HubAddress=address;p.ShareVersions=send.IsChecked==true;p.PullVersions=pull.IsChecked==true;
            w.ResetIdle();p.Save();list.ItemsSource=null;Report("Saved · waiting for idle");
        }
        Sharing Client()=>new(p);
        string Channel()=>channel.SelectedItem as string??"versions";
        channel.SelectionChanged+=(_,_)=>{list.ItemsSource=null;summary.Text="Refresh to list this channel.";};
        async Task Refresh()
        {
            var c=Channel();
            var token=Begin("Listing "+c);
            var entries=await Client().List(c,token);
            if(token.IsCancellationRequested||c!=Channel())return;
            list.ItemsSource=entries;
            summary.Text=$"{entries.Length} {c} · server receipt time / digest / compressed or submitted size";
            w.Status("Catalog loaded");
        }
        async Task Import()
        {
            if(list.SelectedItem is not HubEntry entry)throw new InvalidOperationException("Select an entry first.");
            var c=Channel();
            var token=Begin("Verifying "+c);
            var data=await Client().Fetch(c,entry,token);
            var settings=p.ConnectionCopy();
            await Task.Run(()=>{
                if(c=="versions")VersionStore.Import(settings.VersionDirectory,entry,data,token);
                else if(c=="paths")Review.Stage((settings.Paths??new PathSettings()).ReviewRoot,data);
                else settings.Catalog.Hub(settings.Root).Submit(data);
            },token);
            w.Status(c=="versions"?"Imported. Open Versions to compare.":"Queued for local review in Review Center.");
        }
        void UseFeeds()
        {
            var root=Client().Root+"/v1/releases/";
            if(p.Paths==null||!File.Exists(p.Paths.KeyFile)||p.Catalog.PublicKey=="")
                throw new InvalidOperationException("Trust both public keys in Review Center before connecting releases.");
            p.Catalog.LocalFeed=root+"definitions";
            p.Paths.Location=root+"paths";
            p.Save();w.Navigate(10);w.Status("Feeds saved. Use Install latest and Update in Review Center to activate.");
        }
        async Task Publish()
        {
            string c=Channel();
            if(c=="versions")throw new InvalidOperationException("Choose paths or definitions for a signed release.");
            if(await w.Folder("Upload signed "+c+" release folder to "+Client().Root) is not {} dir)return;
            SignedFeed feed=c=="paths"?new PathFeed(dir,p.Paths!.Feed().PublicKey,dir):
                new DefinitionFeed(dir,p.Catalog.PublicKey,dir,_=>{});
            await Client().Publish(c,feed,Begin("Uploading signed release…"));
            w.Status("Published signed "+c+" release");
        }
        View=V("Auto,Auto,*",
            Card(Col(Label("SAINTCOINACH HUB",13,Accent),H("*,Auto,Auto",Label("Configure the Hub in Connections",13,Muted),Btn("Save",()=>Run(()=>{Save();return Task.CompletedTask;})),Btn("Save & sync",()=>Run(async()=>{Save();if(w.Data!=null)await w.BackgroundHistory();}),true)),
                Row(scan,send,pull),
                Label("Uploads include existing and future inventories. Build, language, object IDs and hashes only. No notes, labels or resolved paths.",13,Muted),
                state)),
            Card(Col(sources,Row(Btn("Use Hub for both signed feeds",()=>Run(()=>{UseFeeds();return Task.CompletedTask;})),Btn("Review Center",()=>w.Navigate(8)),Btn("Versions",()=>w.Navigate(9))))),
            Card(V("Auto,Auto,*",Row(channel,Btn("Refresh",()=>Run(Refresh)),Btn("Import selected",()=>Run(Import)),Btn("Upload signed release…",()=>Run(Publish))),summary,list)));
    }
}
