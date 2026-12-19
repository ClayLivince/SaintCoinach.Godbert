using Avalonia.Input.Platform;
namespace Godbert;

sealed partial class Shell : Window
{
    internal bool Travelling {get;private set;}
    internal string? PreviousClient { get; private set; }
    internal Settings Pref { get; }
    internal Session Data { get; private set; } = null!;
    internal readonly ContentControl StudioTools=new(){IsVisible=false};
    internal readonly ContentControl Host = new();
    readonly TextBlock status = Label("Ready", 13, Muted), title = Label("Workspace", 23);
    internal VersionSelection? Selection { get; private set; }
    internal VersionKey? FocusItem { get; private set; }
    readonly Button clearVersion,back,forward,versions,cancel;
    int running;
    readonly StackPanel nav = Col();
    readonly ComboBox clients = new() { Width = 160 };
    readonly ComboBox languages = new() { MinWidth = 145 };
    readonly Dictionary<int,Button> menu = new();
    readonly CancellationTokenSource closed = new();
    Page? current;
    internal IconsPage? ActiveIcons=>current as IconsPage;
    internal TablesPage? ActiveTables=>current as TablesPage;
    bool opening, refreshingClients;
    int selected = -1;
    public Shell(string? path = null, Settings? settings = null, bool test = false)
    {
        Pref = settings ?? Settings.Load();
        InitializeTheme();
        Pref.NormalizeClients();
        Title = "Godbert   /   SaintCoinach V2";
        Width = 1450; Height = 900; MinWidth = 1100; MinHeight = 680;
        Background = CanvasBg;
        clearVersion=Btn("Clear version filter",()=>Navigate(selected));
        clearVersion.IsVisible=false;
        back=Glyph.Button("\uF060","Back (Alt+Left)",()=>Travel(-1));
        forward=Glyph.Button("\uF061","Forward (Alt+Right)",()=>Travel(1));
        versions=Glyph.Button("\uF1DA","Version history",()=>Run(HistoryForSelection));
        cancel=Btn("Cancel task",()=>current?.Cancel());
        cancel.IsVisible=false;
        var body=V("Auto,*,Auto",H("Auto,*,Auto",Row(title,back,forward),Comparison,Row(clearVersion,versions,StudioTools)),Host,H("*,Auto",status,cancel));
        body.Margin = new(8, 12, 14, 8);
        Content=LayoutShell(body);
        clients.SelectionChanged += (_, _) =>
        {
            if (!opening && !refreshingClients && clients.SelectedItem is Named<string> entry && (Data == null || entry.Value != Pref.Root))
            {
                Run(() => Connect(selected, entry.Value));
            }
        };
        LoadClients();
        languages.SelectionChanged += (_, _) =>
        {
            if (!opening && languages.SelectedItem is Language lang && Data != null && lang != Data.Lang)
            {
                Run(() => Connect(selected, language: lang));
            }
        };
        KeyDown += (_, e) => { if (e.Key == Key.Escape) current?.Cancel(); if(e.KeyModifiers==KeyModifiers.Alt&&e.Key is Key.Left or Key.Right){Travel(e.Key==Key.Left?-1:1);e.Handled=true;} };
        Closing += async (_, e) =>
        {
            if (current is not SchemaPage page || closingConfirmed) return;
            var leaving = page.CanLeave();
            if (leaving.IsCompletedSuccessfully && leaving.Result) { RememberEditor(page); return; }
            e.Cancel = true;
            if (!await leaving || current != page) return;
            RememberEditor(page);
            closingConfirmed = true;
            Close();
        };
        Closed += (_, _) => { closed.Cancel(); ClearPages();current?.Dispose(); Data?.Dispose(); };
        if(!test)StartIdleService();
        if (!test) Opened += async (_, _) =>
        {
            var initialRoot = path ?? Pref.Root;
            if (string.IsNullOrEmpty(initialRoot)) Navigate(6);
            else clients.IsEnabled = nav.IsEnabled = false;
            if(Pref.Paths is {} initial && initial.Location==Path.Combine(AppContext.BaseDirectory,"catalog") && !File.Exists(Path.Combine(initial.Cache,"current.json")))
            {
                Status("Preparing bundled path catalog");
                try { await Task.Run(()=>initial.Feed().Update(closed.Token),closed.Token); }
                catch(Exception e){ Settings.Log(e.Message); }
                if(closed.IsCancellationRequested)return;
            }
            if (!string.IsNullOrEmpty(initialRoot)) await Connect(0, initialRoot);
            if (Pref.Paths is { AutoUpdate: true } paths) Run(async () =>
            {
                try { await Task.Run(() => paths.Feed().Update(closed.Token), closed.Token); }
                catch (Exception ex) when (ex is not OperationCanceledException)
                { Settings.Log("Path update failed. Using local cache. " + ex.Message); }
            });
        };
    }

    bool closingConfirmed;
    void RememberEditor(SchemaPage page)
    {
        if (page.ChangedSource is not {} path) return;
        Pref.Definitions = path;
        Pref.Save();
    }

    void LoadClients()
    {
        refreshingClients = true;
        try
        {
            var paths = Pref.Clients.Select(p => new Named<string>(Path.GetFileName(p), p)).ToArray();
            var choices = paths.Select(p => paths.Count(x => string.Equals(x.Name, p.Name, StringComparison.OrdinalIgnoreCase)) > 1
                ? new Named<string>(p.Value, p.Value) : p).ToArray();
            clients.ItemsSource = choices;
            clients.SelectedItem = Data == null ? null : choices.FirstOrDefault(p => string.Equals(p.Value, Pref.Root, StringComparison.OrdinalIgnoreCase));
            clients.PlaceholderText = "Add in Workspace";
            ToolTip.SetTip(clients, Pref.Root);
        }
        finally { refreshingClients = false; }
    }

    internal void RemoveClient(string path)
    {
        if (opening) return;
        Pref.ClientDefinitions.Remove(path.ToUpperInvariant());
        Pref.Clients.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
        if (string.Equals(Pref.Root, path, StringComparison.OrdinalIgnoreCase))
        {
            ClearPages();current?.Dispose(); current = null;
            Data?.Dispose(); Data = null!;
            Pref.Root = ""; Pref.Definitions = Pref.DefaultDefinitions ?? ""; ResetHistory();
            languages.ItemsSource = null;
        }
        LoadClients(); Pref.Save(); Navigate(6);
        Status("Removed from Workspace. No files were deleted.");
    }

    internal async Task Connect(int tab, string? path = null, Language? language = null, string? definitions = null, string? database = null, bool confirmed = false, string? target = null, int? key = null)
    {
        if (opening) return;
        if (!confirmed && current is SchemaPage page)
        {
            if (!await page.CanLeave() || current != page)
            {
                LoadClients();
                opening = true; languages.SelectedItem = Data.Lang; opening = false;
                return;
            }
            RememberEditor(page);
        }
        var location = (current as TablesPage)?.Location;
        opening = true; clients.IsEnabled = nav.IsEnabled = languages.IsEnabled = false; Host.IsEnabled = false;
        Status("Reading client and definitions…");
        try
        {
            var pending = Pref.ConnectionCopy();
            pending.Root = Settings.ClientRoot(path ?? Pref.Root);
            pending.Language = language ?? Pref.Language;
            pending.Definitions = definitions ?? (string.Equals(pending.Root, Pref.Root, StringComparison.OrdinalIgnoreCase)
                ? Pref.Definitions : Pref.DefinitionsFor(pending.Root));
            pending.Database = database ?? Pref.Database;
            if (!Directory.Exists(pending.Root)) throw new DirectoryNotFoundException(pending.Root);
            var next = await Task.Run(async () => new Session(pending.Root, await pending.Catalog.Resolve(pending,closed.Token), pending.Language,pending.Clients));
            if (closed.IsCancellationRequested) { next.Dispose(); return; }
            ResetIdle();
            ClearPages();current?.Dispose(); current = null; Data?.Dispose(); Data = next;
            if (Pref.Root != pending.Root && Directory.Exists(Pref.Root)) PreviousClient = Pref.Root;
            Pref.Root = pending.Root; Pref.Definitions = pending.Definitions; Pref.Database = pending.Database;
            Pref.Language = Data.Lang;
            if (!Pref.Clients.Contains(Pref.Root, StringComparer.OrdinalIgnoreCase)) Pref.Clients.Add(Pref.Root);
            LoadClients(); Pref.Save();
            languages.ItemsSource = Data.Game.Languages.ToArray(); languages.SelectedItem = Data.Lang;
            foreach (int i in new[] { 1, 2, 3 })
            {
                menu[i].IsEnabled = !Data.TablesOnly;
                ToolTip.SetTip(menu[i], Data.TablesOnly ? "This client contains only EXD files." : null);
            }
            ResetHistory(); Status("Connected"); Navigate(tab, target ?? (tab == 0 ? location?.Item1 : null), key ?? location?.Item2);
        }
        catch (Exception e)
        {
            LoadClients();
            if (Data != null) languages.SelectedItem = Data.Lang;
            if (Data == null) { clients.SelectedIndex = -1; if (current == null) Navigate(6); }
            Fail(e);
        }
        finally { opening = false; clients.IsEnabled = nav.IsEnabled = languages.IsEnabled = Host.IsEnabled = true; }
    }
    async Task HistoryForSelection()
    {
        var page=current;
        var item=page==null?null:await page.VersionItem();
        if(current==page) Navigate(9, focus:item);
    }

    public void OpenVersion(VersionKey item,VersionSelection? filter)
    {
        switch(item.Kind)
        {
            case "Sheets": Navigate(0,item.Id,focus:item,selection:filter);break;
            case "Rows": Navigate(0,item.Scope,focus:item,selection:filter);break;
            case "Icon sets": case "Icons": Navigate(1,focus:item,selection:filter);break;
            case "Maps": Navigate(2,key:int.Parse(item.Id),focus:item,selection:filter);break;
            case "Studio": Navigate(3,focus:item,selection:filter);break;
            case "Files": Navigate(4,focus:item,selection:filter);break;
        }
    }

    public void Navigate(int id, string? target = null, int? key = null, Asset? asset = null,VersionKey? focus=null,VersionSelection? selection=null,int step=0,bool sidebar=false)
    {
        if (current is SchemaPage page)
        {
            Run(async () =>
            {
                if (!await page.CanLeave() || current != page) return;
                if (page.ChangedSource is {} folder)
                {
                    await Connect(id, definitions: folder, confirmed: true, target: target, key: key);
                    return;
                }
                page.Dispose(); current = null;
                Navigate(id, target, key, asset,focus,selection,step,sidebar);
            });
            return;
        }
        if(id==7)id=8;
        if (Data == null && id!=10) id = 6;
        else if (Data?.TablesOnly==true && id is 1 or 2 or 3)
        {
            Status("This client has only EXD files. Choose a full client for images and models.");
            if (current != null) return;
            id = 0;
            target = null;
            key = null;
        }
        if(sidebar&&selected==id&&current!=null)return;
        var destination=sidebar&&savedPages.TryGetValue(id,out var last)
            ?last.Route:new Route(id,target,key,asset,focus,selection);
        if(route!=null){
            var origin=Capture();
            if(current!=null&&origin.Id is >=0 and <=4&&id!=origin.Id){
                if(current is ExplorerPage explorer)explorer.StopAudio();
                savedPages[origin.Id]=new(origin,current,Comparison.Content,StudioTools.Content,status.Text);
                current=null;
            }
            if(step!=0){
                var source=step<0?history:future;
                if(!source.TryPop(out destination))return;
                (step<0?future:history).Push(origin);
            }else if((origin with{View=null})!=destination){history.Push(origin);future.Clear();}
        }
        savedPages.Remove(id,out var cached);
        if(cached!=null&&!ReferenceEquals(destination,cached.Route)){
            cached.Page.Dispose();
            cached=null;
        }
        Travelling=step!=0;
        route=destination;
        Comparison.Content=null;
        current?.Dispose(); current = null; Host.Content = null;
        Selection=selection;
        FocusItem=focus;
        clearVersion.IsVisible=selection!=null;
        ToolTip.SetTip(clearVersion,selection?.Description);
        versions.IsVisible=id is >=0 and <=5;
        StudioTools.Content=null;
        StudioTools.IsVisible=id==3;
        Status("");
        selected = id;
        foreach (int i in menu.Keys)
        {
            menu[i].Background = i == (id==10?6:id) ? NavActive : Brushes.Transparent;
            menu[i].Foreground = i == (id==10?6:id) ? Gold : Ink;
        }
        title.Text = id == 11 ? "Definition diagnostics" : captions[id==10?6:id];
        try
        {
            if(cached!=null){
                current=cached.Page;
                if(current is IconsPage icons)icons.RefreshHistory();
                Comparison.HorizontalContentAlignment=HorizontalAlignment.Stretch;
                Comparison.Content=cached.Comparison;
                StudioTools.Content=cached.Tools;
                Selection=destination.Filter;FocusItem=destination.Focus;
                clearVersion.IsVisible=Selection!=null;
                ToolTip.SetTip(clearVersion,Selection?.Description);
                Status(cached.Status??"");
            }
            else current = id switch
            {
                0 => new TablesPage(this, target ?? "Item", key,destination.View),
                1 => new IconsPage(this, target),
                2 => new MapsPage(this, key),
                3 => new StudioPage(this, target, asset),
                4 => new ExplorerPage(this, target),
                5 => new SchemaPage(this, target),
                11 => new DefinitionsPage(this),
                10 => new SettingsPage(this,true),
                9 => new VersionPage(this,focus),

                8 => new ReviewCenter(this),
                _ => new SettingsPage(this)
            };
            Host.Content = current.View;UpdateArrows();
        }
        catch (Exception e) { Fail(e); }
        finally{Travelling=false;}
    }
    public void Jump(string name, int? id = null)
    {
        Navigate(0, name, id);
    }
    public void Status(string message) { status.Text = Short(message.ReplaceLineEndings("  "), 350); ToolTip.SetTip(status, message); }
    public void Fail(Exception e) { Settings.Log(e.ToString()); Status(Error(e)); }
    public async void Run(Func<Task> task)
    {
        var owner=current;
        bool finished=false;
        running++;
        async Task ShowCancel()
        {
            await Task.Delay(900);
            if(!finished && owner==current && running>0 && !closed.IsCancellationRequested)cancel.IsVisible=true;
        }
        _=ShowCancel();
        try { await task(); }
        catch (OperationCanceledException) { }
        catch (Exception e) { Fail(e); }
        finally{finished=true;if(--running==0)cancel.IsVisible=false;}
    }
    public async Task<string?> Folder(string title) => (await StorageProvider.OpenFolderPickerAsync(new() { Title = title })).FirstOrDefault()?.TryGetLocalPath();
    public async Task<string?> Save(string name) => (await StorageProvider.SaveFilePickerAsync(new() { SuggestedFileName = Safe(name), ShowOverwritePrompt = true }))?.TryGetLocalPath();
    public async Task<string?> Pick(string title) => (await StorageProvider.OpenFilePickerAsync(new() { Title = title })).FirstOrDefault()?.TryGetLocalPath();
    public async void Copy(string? value) { try { if (Clipboard != null && value != null) await Clipboard.SetTextAsync(value); } catch (Exception e) { Fail(e); } }
    public void OpenEditor(string? sheet = null) => Navigate(5, sheet);

}

abstract partial class Page(Shell shell) : IDisposable
{
    protected readonly Shell W = shell;
    protected readonly Session S = shell.Data;
    public Control View { get; protected set; } = null!;
    internal virtual Task<VersionKey?> VersionItem()=>Task.FromResult<VersionKey?>(null);
    protected readonly VersionSelection? VersionFilter=shell.Selection;
    protected readonly VersionKey? Initial=shell.FocusItem;
    protected bool Included(string kind,string scope,string id)=>VersionFilter?.Matches(kind,scope,id)??true;
    protected CancellationTokenSource Work = new();
    protected readonly CancellationTokenSource Lifetime = new();
    protected CancellationToken Begin(string message)
    {
        Work.Cancel(); Work.Dispose(); Work = CancellationTokenSource.CreateLinkedTokenSource(Lifetime.Token); W.Status(message);
        return Work.Token;
    }
    protected void Run(Func<Task> task) => W.Run(async () =>
    {
        try { await task(); }
        catch (Exception) when (Lifetime.IsCancellationRequested) { }
    });
    public virtual void Cancel() { Work.Cancel(); W.Status("Cancelled"); }
    public virtual void Dispose() { Lifetime.Cancel(); Work.Cancel(); Work.Dispose(); }
}

sealed partial class SettingsPage : Page
{
    internal readonly SharingPage Sharing;
    public override void Dispose(){Sharing.Dispose();base.Dispose();}
    public override void Cancel(){Sharing.Cancel();base.Cancel();}
    public SettingsPage(Shell w,bool sharing=false) : base(w)
    {
        var p = W.Pref;
        var path = Input("Game folder, game or sqpack");
        var db = Input("Optional legacy hashlist.db", p.Database);
        var defs = Input("Empty uses V2 embedded definitions", p.Definitions);
        Control Field(string text, TextBox box, bool folder) => Col(Label(text, 13, Muted), H("*,Auto", box, Btn("Browse", () => Run(async () =>
        {
            var v = folder ? await W.Folder(text) : await W.Pick(text); if (v != null) box.Text = v;
        }))));
        var log = Output();
        void Refresh()
        {
            var f = Path.Combine(Settings.Folder, "godbert.log");
            log.Text = File.Exists(f) ? string.Join(Environment.NewLine, File.ReadLines(f).TakeLast(90)) : "No errors recorded.";
        }
        Refresh();
        var entries = Col();
        foreach (var root in p.Clients)
        {
            bool active = S != null && string.Equals(root, p.Root, StringComparison.OrdinalIgnoreCase);
            var name = Label(root, 14, active ? Accent : Ink);
            ToolTip.SetTip(name, root);
            var use = Btn(active ? "Connected" : "Switch", () => Run(() => W.Connect(6, root)));
            use.IsEnabled = !active;
            entries.Children.Add(H("*,Auto,Auto", name, use, Btn("Remove", () => W.RemoveClient(root))));
        }
        void Apply(bool add) => Run(() => W.Connect(0, add ? path.Text ?? "" : p.Root,
            definitions: add && defs.Text == p.Definitions ? null : defs.Text?.Trim() ?? "", database: db.Text?.Trim() ?? ""));
        Enter(path, () => Apply(true));
        var apply = Btn("Apply settings", () => Apply(false));
        apply.IsEnabled = S != null;
        var clients = V("*,Auto,135", new ScrollViewer
        {
            Content = Card(Col(Label("GAME CLIENTS", 13, Muted), entries,
                H("*,Auto,Auto", path, Btn("Browse", () => Run(async () =>
                {
                    if (await W.Folder("Choose game directory") is {} v) path.Text = v;
                })), Btn("Add and connect", () => Apply(true), true)),
                Label(S==null?"No client connected":$"{S.Lang}   ·   {(S.Partial?"Partial client":S.TablesOnly?"EXD only":"Connected")}   ·   {S.Game.ReleaseWarnings.Count} warnings",13,Muted),
                Label(S?.Game.DefinitionSource??"",12,Muted),
                Field("DEFINITIONS DIRECTORY FOR THIS CLIENT", defs, true), Field("OPTIONAL HASH DATABASE", db, false),
                Row(apply, Btn("Refresh log", Refresh))))
        },
            Label("Application log   /   " + Settings.Folder, 13, Muted), log);
        Sharing=new SharingPage(w);
        View=new TabControl{ItemsSource=new TabItem[]{
            new(){Header="Game clients",Content=clients},
            new(){Header="Sharing",Content=Sharing.View},
            new(){Header="Connections",Content=Sharing.Connections},
            new(){Header="Sources",Content=Sources()}
        },SelectedIndex=sharing?1:0};
    }
}
