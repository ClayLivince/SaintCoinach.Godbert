using G = SaintCoinach.Graphics;
namespace Godbert;

sealed record TerrainSource(string Name,string Bg,bool Suggested);
sealed record Subject(string Name, object Model, int Id, string Sheet)
{
    public string? MountName {get;init;}
    public bool Matches(string text)=>Name.Contains(text,StringComparison.OrdinalIgnoreCase)||
        MountName?.Contains(text,StringComparison.OrdinalIgnoreCase)==true;
    public override string ToString() => MountName==null?Name:Name+"  "+MountName;
    public static IEnumerable<Subject> Browse(Session s, int category, CancellationToken ct)
    {
        if (category == 0)
        {
            foreach (var item in s.Tables.Item)
            {
                ct.ThrowIfCancellationRequested();
                if (item.ModelMain.Value1 > 0 && item.EquipSlotCategory != null)
                    yield return new($"{item.RowId}   {item.Name}", item, item.RowId, "Item");
            }
        }
        if (category == 1)
        {
            foreach (var prop in s.Tables.GetHousingItems())
            {
                ct.ThrowIfCancellationRequested();
                if (prop.Item is { } item && prop.ModelKey > 0) yield return new($"{prop.ModelKey:D4}   {item.Name}", prop, prop.RowId, prop.GetType().Name);
            }
        }
        if (category == 2 || category == 3)
        {
            foreach (var m in s.Tables.ModelChara)
            {
                ct.ThrowIfCancellationRequested();
                if (m.Model > 0 && (category == 2 ? m.Resource != null : m.Type == 2))
                    yield return new($"{m.RowId}   {m.Model:D4} / {m.Base:D4}  ·  v{m.Variant}", m, m.RowId, "ModelChara") {MountName=category==2?s.MountName(m.RowId,ct):null};
            }
        }
        if (category == 4)
        {
            var zones=s.Excel.SheetExists("TerritoryType")?new DefinedSheet.FieldsByName(s.Game,s.Lang,"TerritoryType",Settings.Log):null;
            DefinedSheet.FieldsByName? places=null;
            try { if(s.Excel.SheetExists("PlaceName"))places=new(s.Game,s.Lang,"PlaceName",Settings.Log); }
            catch(Exception ex) when(ex is not (OperationCanceledException or OutOfMemoryException)){Settings.Log(ex.Message);}
            bool found=false;
            if(zones!=null)foreach(int id in zones.Keys.Order())
            {
                ct.ThrowIfCancellationRequested();
                string bg=zones.Read(id,"Bg");
                if(!G.Territory.IsLevel(bg) || s.Partial && !G.Territory.IsInstalled(s.Packs,bg))continue;
                found=true;
                string name=zones.Read(id,"Name");
                string place=places?.Read(zones.Id(id,"PlaceName"),"Name")??"";
                if(name=="")name=bg;
                yield return new($"{id}   {place}  {name}",new TerrainSource(name,bg,zones.Suggested),id,"TerritoryType");
            }
            if(!found && s.Partial)
            {
                foreach(var bg in s.Levels(ct))
                {
                    found=true;
                    yield return new(bg,new TerrainSource(bg,bg,false),unchecked((int)SC.Hash.Compute("bg/"+bg)),"Lvb");
                }
            }
            if(!found)
            {
                zones?.RequireAny("Bg");
                throw new InvalidDataException("No readable TerritoryType.Bg paths or installed level scenes.");
            }
        }
    }
    public static IEnumerable<Subject> Probe(Session session, bool demi, int model, CancellationToken token)
    {
        foreach (string path in Xiv.ModelChara.FindModelPaths(session.Packs,demi,model,token))
            yield return new Subject(Path.GetFileName(path),path,0,"") {MountName=demi?null:session.MountName(path,token)};
    }
    public Scene Load(Session s, int? body, bool sub, string part, CancellationToken ct)
    {
        var scene = Model switch
        {
            Asset asset when asset.Open() is G.ModelFile model => Scene.FromModel(model, ct),
            string path when s.Packs.GetFile(path) is G.ModelFile model => Scene.FromModel(model, ct),
            Xiv.Item item => Scene.FromEquipment(item, body, sub, ct),
            Xiv.IHousingItem prop => Scene.FromFurniture(prop.OpenScene(), ct),
            Xiv.ModelChara m => Scene.FromCharacter(s.Packs, m, part == "All" ? null : part, ct),
            TerrainSource area => Scene.FromTerritory(new G.Territory(s.Packs,area.Name,area.Bg),ct),
            Xiv.TerritoryType territory => Scene.FromTerritory(territory, ct),
            _ => throw new InvalidDataException($"Expected a model or scene for {Name}.")
        };
        if (scene.Triangles == 0) throw new InvalidDataException($"No geometry for {Name}. Check the selected body, slot or file.");
        return scene;
    }
}

sealed class StudioPage : Page
{
    CharacterPage? editor;
    CharacterPreset? Actor=>W.Pref.Characters.GetValueOrDefault(W.Pref.SelectedCharacter);
    readonly InlineDiff diff;
    readonly StudioLibrary library;
    readonly ListBox motions=new(){Height=172};
    readonly TextBox motionFilter=Input("Find animation");
    readonly TextBlock motionCount=Label("Animations",13,Accent);
    readonly ComboBox skills=new(){HorizontalAlignment=HorizontalAlignment.Stretch};
    readonly TextBlock motionTitle=Label("");
    ILookup<(ushort Model,string Clip),MonsterAction>? matches;
    MonsterAction[] Links(PapFile.MonsterAnimation x)=>matches?[(x.ModelId,x.Clip.Name.ToLowerInvariant())].Where(a=>a.MatchesFile(x)).ToArray()??[];
    PapFile.MonsterAnimation[] available=[];
    int request;
    readonly ComboBox resources=new(){HorizontalAlignment=HorizontalAlignment.Stretch};
    readonly ContentControl player=new(){HorizontalContentAlignment=HorizontalAlignment.Stretch,VerticalContentAlignment=VerticalAlignment.Stretch};
    readonly LoadingLayer loading=new();
    string modelPath="";
    bool monsterPlayback;
    readonly Grid modelView,playView;
    readonly ModelViewport viewport;
    readonly ComboBox layerPicker=new(){MinWidth=180,MaxWidth=360,IsVisible=false};
    Scene? levelScene;
    readonly ComboBox category, part = Choice(new[] { "All", "met", "top", "glv", "dwn", "sho" });
    readonly TextBox search = Input("ID or name"), path = Input("Game path · chara/… .mdl"), body = Input("Auto");
    readonly ComboBox mountFilter=Choice(new[]{"All monsters","Mounts · all seats","Mounts · with rider pose","Mounts · missing pose","Mounts · multi-seat"});
    readonly CheckBox secondary = new() { Content = "Sub" };
    readonly ListBox list = new();
    readonly SemaphoreSlim gate = new(1, 1);
    Subject[] entries = [];
    internal VersionKey Location=>new("Studio",StudioLibrary.Categories[category.SelectedIndex],
        list.SelectedItem is Subject entry?VersionKey.StudioId(entry):"");
    internal override Task<VersionKey?> VersionItem()=>Task.FromResult<VersionKey?>(Location);
    public StudioPage(Shell w, string? target, Asset? asset = null) : base(w)
    {
        diff=new InlineDiff(w,"studio","All projects","New only");
        library=new(S,w.Pref);
        viewport=new ModelViewport(w);
        modelView=new Grid{Children={viewport.View}};
        layerPicker.SelectionChanged+=(_,_)=>{
            if(levelScene is not {} level||layerPicker.SelectedItem is not string selected)return;
            Run(async ()=>{
                using var progress=loading.BeginLoad();
                var ct=Begin(selected);
                await gate.WaitAsync(ct);
                try{
                    var scene=layerPicker.SelectedIndex==0?level:await Task.Run(()=>level.SelectLayer(selected,ct),ct);
                    await viewport.Show(scene,false,ct);
                }finally{gate.Release();}
            });
        };
        bool terrain = target?.StartsWith("territory:") == true;
        category = Choice(StudioLibrary.Categories, Initial is {Kind:"Studio"} item ? Math.Max(0,Array.IndexOf(StudioLibrary.Categories,item.Scope)) : terrain ? 4 : target != null ? 2 : 0);
        category.SelectionChanged += (_, _) => Run(() => Browse(null)); search.TextChanged += (_, _) => Filter();
        var monsterTemplate=new Avalonia.Controls.Templates.FuncDataTemplate<Subject>((entry,_)=>{
            var label=Label(entry?.Name??"");
            if(entry?.MountName is not {} names)return label;
            var title=Label(names,14,Accent);
            title.TextWrapping=Avalonia.Media.TextWrapping.Wrap;
            title.MaxWidth=220;
            var block=new StackPanel{Children={title,Label(entry.Name,12,Muted)}};
            ToolTip.SetTip(block,entry.ToString());
            return block;
        });
        void SearchHint(){
            bool monsters=category.SelectedIndex==2;
            search.PlaceholderText=monsters?"ID or mount name":"ID or name";
            list.ItemTemplate=monsters?monsterTemplate:null;
        }
        SearchHint();
        category.SelectionChanged+=(_,_)=>SearchHint();
        list.DoubleTapped += (_, _) => Run(() => Load(false));

        body.Width = 88;
        var probeId = Input("Model ID");
        var scan = H("*,Auto,Auto", probeId, Btn("Scan", () => Run(async () =>
        {
            if (!int.TryParse(probeId.Text, out var model) || model is < 1 or > 9999) { W.Status("Enter a model number from 1 to 9999."); return; }
            bool demi = category.SelectedIndex == 3;
            var ct = Begin("Looking up model folders…");
            int mode=demi?0:mountFilter.SelectedIndex;
            var matches = await Task.Run(() => Subject.Probe(S, demi, model, ct).Where(x=>MatchesMount(S,x,mode,ct)).ToArray(), ct);
            ct.ThrowIfCancellationRequested(); entries = matches; search.Text = ""; Filter();
            W.Status($"{entries.Length} MDL files found · Table restores the normal list");
        })), Btn("Table", () => Run(() => Browse(null))));
        scan.IsVisible = category.SelectedIndex is 2 or 3;
        category.SelectionChanged += (_, _) => scan.IsVisible = category.SelectedIndex is 2 or 3;
        mountFilter.IsVisible=category.SelectedIndex==2;
        category.SelectionChanged+=(_,_)=>mountFilter.IsVisible=category.SelectedIndex==2;
        mountFilter.SelectionChanged+=(_,_)=>{
            if(category.SelectedIndex==2)Run(()=>Browse(null,true));
        };
        var replace=Btn("Replace",()=>Run(()=>Load(false)),true);
        var add=Btn("Add",()=>Run(()=>Load(true)));
        category.SelectionChanged+=(_,_)=>{
            bool media=category.SelectedIndex>=5;
            replace.Content=media?"Play":"Replace";add.IsVisible=!media;
            if(!media&&playView?.IsVisible==true)BackToModel(false);
        };
        motions.ItemTemplate=new Avalonia.Controls.Templates.FuncDataTemplate<PapFile.MonsterAnimation>((x,_)=>{
            if(x==null)return Label("");
            var links=Links(x);
            var first=links.FirstOrDefault();
            string name=first?.Name is {Length:>0} text?text:x.Clip.Name;
            var title=Label(name+(links.Length>1?$"  +{links.Length-1}":"")+(links.Any(a=>a.Effects.Length>0)?"  · FX":""),13);
            ToolTip.SetTip(title,x.ToString()+"\n"+string.Join("\n",links.Select(a=>a.ToString())));
            return title;
        });
        var animationList=V("Auto,Auto,Auto",motionCount,motionFilter,motions);
        animationList.IsVisible=false;
        list.SelectionChanged+=(_,_)=>{
            int ticket=++request;
            available=[];
            motions.ItemsSource=null;
            animationList.IsVisible=false;
            if((monsterPlayback || skills.IsVisible) && playView?.IsVisible==true)BackToModel();
            if(category.SelectedIndex!=2 || list.SelectedItem is not Subject {Model:Xiv.ModelChara monster})return;
            animationList.IsVisible=true;
            motionCount.Text="Indexing monster animations…";
            motionFilter.Text="";
            Run(async()=>{
                var actions=S.MonsterActions();
                var indexing=S.MonsterAnimations();
                while(!indexing.IsCompleted)
                {
                    if(ticket!=request || Lifetime.IsCancellationRequested)return;
                    motionCount.Text=$"Indexing animations · {S.AnimationProgress}%";
                    await Task.WhenAny(indexing,Task.Delay(200,Lifetime.Token));
                }
                var index=await indexing;
                if(ticket!=request || Lifetime.IsCancellationRequested)return;
                motionCount.Text="Matching actions…";
                try { matches=await actions.WaitAsync(Lifetime.Token); }
                catch(Exception ex) when(ex is not (OperationCanceledException or OutOfMemoryException)){Settings.Log(ex.Message);}
                if(ticket!=request || Lifetime.IsCancellationRequested)return;
                available=index[monster.Model].ToArray();
                motionCount.Text=$"Animations · {available.Length:N0}   /   m{monster.Model:D4}";
                FilterAnimations();
            });
        };
        motionFilter.TextChanged+=(_,_)=>FilterAnimations();
        motions.SelectionChanged+=(_,_)=>{
            if(motions.SelectedItem is PapFile.MonsterAnimation action && list.SelectedItem is Subject {Model:Xiv.ModelChara monster})
            {
                var links=Links(action);
                skills.SelectedIndex=-1;
                skills.ItemsSource=links;
                if(links.Length>0)skills.SelectedIndex=0;
                else Run(()=>PlayMonster(monster,action,null));
            }
        };
        skills.SelectionChanged+=(_,_)=>{
            if(skills.SelectedItem is MonsterAction skill && motions.SelectedItem is PapFile.MonsterAnimation action &&
                list.SelectedItem is Subject {Model:Xiv.ModelChara monster})Run(()=>PlayMonster(monster,action,skill));
        };
        var left = Card(V("Auto,Auto,Auto,Auto,*,Auto,Auto", category, scan, mountFilter, search, list, Row(replace,add,Btn("Sheet", () =>
        {
            if (list.SelectedItem is Subject subject && subject.Sheet != "") W.Jump(subject.Sheet, subject.Id);
            else W.Status("No sheet row selected.");
        })),animationList), 8);
        resources.SelectionChanged+=(_,_)=>{
            if(resources.SelectedItem is StudioClip clip)Run(()=>PlayClip(clip));
        };
        monsterPlayback=skills.IsVisible=false;
        motionTitle.Text=modelPath.Length==0?"Game path…":Path.GetFileName(modelPath);
        path.Text=modelPath;
        playView=new Grid{Children={player},IsVisible=false};
        path.PlaceholderText="Game path · MDL / PAP / AVFX / TMB";
        path.IsVisible=false;
        var back=Btn("Back to model",BackToModel);
        var selections=new Grid{Children={resources,skills}};
        var playbackTools=H("*,Auto",selections,back);
        playbackTools.Bind(Control.IsVisibleProperty,playView.GetObservable(Control.IsVisibleProperty));
        var modelTools=Row(Label("Body",12,Muted),body,secondary,part,layerPicker);
        modelTools.Bind(Control.IsVisibleProperty,modelView.GetObservable(Control.IsVisibleProperty));
        string original="";
        var address=Btn("Game path…",()=>{
            original=path.Text??"";
            path.IsVisible=true;
            path.Focus();
            path.SelectAll();
        });
        address.Content=motionTitle;
        address.MaxWidth=340;
        address.Background=Brushes.Transparent;
        ToolTip.SetTip(address,"Edit game path");
        var heading=H("Auto,*",address,new Grid{Children={modelTools,playbackTools}});
        void Finish(bool commit)
        {
            if(!path.IsVisible)return;
            var value=path.Text?.Trim();
            path.IsVisible=false;
            if(commit&&!string.IsNullOrEmpty(value)&&value!=original)Run(()=>Load(false,true));
            else path.Text=original;
        }
        path.KeyDown+=(_,e)=>{
            if(e.Key is Avalonia.Input.Key.Enter or Avalonia.Input.Key.Escape){
                e.Handled=true;
                Finish(e.Key==Avalonia.Input.Key.Enter);
            }
        };
        path.LostFocus+=(_,_)=>Finish(true);
        // Clicking the GPU surface does not move keyboard focus on every platform.
        void OpenOnOutsidePress(object? sender,Avalonia.Input.PointerPressedEventArgs e)
        {
            if(path.IsVisible&&!path.IsPointerOver)Finish(true);
        }
        diff.Changed+=()=>Run(()=>Browse(null,true));
        var browser=H("273,*",left,V("Auto,*",new Grid{Children={heading,path}},new Grid{Children={modelView,playView,loading}}));
        browser.AddHandler(Control.PointerPressedEvent,OpenOnOutsidePress,Avalonia.Interactivity.RoutingStrategies.Tunnel);
        var host=new ContentControl{IsVisible=false,HorizontalContentAlignment=HorizontalAlignment.Stretch,VerticalContentAlignment=VerticalAlignment.Stretch};
        var actors=new ComboBox{Width=215};
        bool filling=false,reloadEditor=false;
        void Fill(string key)
        {
            filling=true;
            var choices=W.Pref.Characters.Keys.Order().Select(k=>new Named<string>(k,k)).Prepend(new("Default actor","")).ToArray();
            actors.ItemsSource=choices;
            actors.SelectedItem=choices.FirstOrDefault(a=>a.Value==key)??choices[0];
            filling=false;
        }
        Fill(W.Pref.SelectedCharacter);
        actors.SelectionChanged+=(_,_)=>{
            if(filling||actors.SelectedItem is not Named<string> choice)return;
            W.Pref.SelectedCharacter=choice.Value;W.Pref.Save();
            if(host.IsVisible)editor?.LoadPreset(choice.Value);
            else reloadEditor=true;
            if(playView.IsVisible&&resources.SelectedItem is StudioClip clip && clip.IsMotion)Run(()=>PlayClip(clip));
        };
        var toggle=Btn("Character",()=>{});
        var fresh=Btn("New",()=>editor?.LoadPreset(""));
        fresh.IsVisible=false;
        toggle.Click+=(_,_)=>{
            fresh.IsVisible=host.IsVisible=!host.IsVisible;
            browser.IsVisible=!host.IsVisible;
            toggle.Content=host.IsVisible?"Back to Studio":"Character";
            if(!host.IsVisible)return;
            if(playView.IsVisible)BackToModel();
            if(editor!=null)
            {
                if(reloadEditor)editor.LoadPreset(W.Pref.SelectedCharacter);
                reloadEditor=false;
                return;
            }
            reloadEditor=false;
            editor=new CharacterPage(W,Fill);
            host.Content=editor.View;
            Run(editor.Initialize);
        };
        w.StudioTools.Content=Row(toggle,actors,fresh);
        View=new Grid{Children={browser,host}};
        if (target != null && !terrain) { path.Text = target; Run(() => Load(false, true, asset)); }
        else Run(() => Browse(terrain ? int.Parse(target![10..]) : null));
    }
    internal static bool MatchesMount(Session session,Subject subject,int mode,CancellationToken ct)
    {
        if(mode<=0)return true;
        var path=subject.Model is Xiv.ModelChara monster?monster.Resource?.ModelPath:subject.Model as string;
        var support=Motion.InspectMount(session.Packs,path,ct);
        return mode switch {
            2=>support==Motion.RidingSupport.WithPose,
            3=>support==Motion.RidingSupport.SeatOnly,
            4=>support!=Motion.RidingSupport.None&&path!=null&&session.MultiMount(subject.Id,path,ct),
            _=>support!=Motion.RidingSupport.None
        };
    }
    async Task Browse(int? focus,bool keepSearch=false)
    {
        int type = category.SelectedIndex;
        int mode=type==2?mountFilter.SelectedIndex:0;
        if(playView.IsVisible&&(monsterPlayback||skills.IsVisible))BackToModel();
        var ct = Begin("Indexing models…"); entries = []; if(!keepSearch)search.Text = "";
        list.ItemsSource=null;
        Subject[] data;
        await gate.WaitAsync(ct);
        var before=diff.Baseline;
        bool incomplete=false;
        try{data=await Task.Run(()=>{
            var items=type<5?Subject.Browse(S,type,ct):library.Browse(type,ct);
            if(mode>0)items=items.Where(x=>MatchesMount(S,x,mode,ct));
            if(before==null)return items.ToArray();
            var ids=VersionStore.Ids(before,"Studio",StudioLibrary.Categories[type],ct,out incomplete);
            return items.Where(x=>!ids.Contains(VersionStore.StudioCompareKey(before,x))).ToArray();
        },ct);}
        finally{gate.Release();}
        ct.ThrowIfCancellationRequested();
        if(before!=null)diff.Status($"{data.Length:N0} new · {StudioLibrary.Categories[type]}",incomplete);
        entries = VersionFilter==null ? data : data.Where(x=>Included("Studio",StudioLibrary.Categories[type],VersionKey.StudioId(x))).ToArray();
        Filter();
        if(before==null && Initial is {Kind:"Studio",Id.Length:>0} item && item.Scope==StudioLibrary.Categories[type])
        {
            var hit=entries.FirstOrDefault(x=>VersionKey.StudioId(x)==item.Id);
            if(hit!=null){list.SelectedItem=hit;list.ScrollIntoView(hit);}
            else { W.Status("Subject not available with the current definitions or path catalog.");return; }
        }
        bool suggested=data.FirstOrDefault()?.Model is TerrainSource {Suggested:true} or StudioSource {Suggested:true};
        W.Status($"{entries.Length:N0} available entries"+(suggested?" · Using inferred columns":""));
        if (focus.HasValue) { list.SelectedItem = entries.FirstOrDefault(e => e.Id == focus); await Load(false); }
    }
    void Filter() => list.ItemsSource = entries.Where(e => e.Matches(search.Text?.Trim() ?? "")).ToArray();
    string? SceneModels()=>Actor==null && viewport.Current?.ModelPaths.Count is >0 and <=12?string.Join(" + ",viewport.Current.ModelPaths):null;
    bool playEffects=true;
    void StopPlayback()
    {
        (player.Content as PlaybackPanel)?.Dispose();
        player.Content=null;
    }
    void BackToModel()=>BackToModel(true);
    void BackToModel(bool cancel)
    {
        if(cancel)Work.Cancel();
        StopPlayback();resources.ItemsSource=null;
        monsterPlayback=skills.IsVisible=false;
        motionTitle.Text=modelPath.Length==0?"Game path…":Path.GetFileName(modelPath);
        path.Text=modelPath;resources.IsVisible=true;motions.SelectedIndex=-1;
        playView.IsVisible=false;modelView.IsVisible=true;viewport.Draw();
    }
    void FilterAnimations()=>motions.ItemsSource=available.Where(x=>x.ToString().Contains(motionFilter.Text??"",StringComparison.OrdinalIgnoreCase)||Links(x).Any(a=>a.ToString().Contains(motionFilter.Text??"",StringComparison.OrdinalIgnoreCase))).ToArray();
    async Task PlayMonster(Xiv.ModelChara monster,PapFile.MonsterAnimation action,MonsterAction? skill)
    {
        using var progress=loading.BeginLoad();
        var ct=Begin("Loading "+action.Clip.Name);
        StopPlayback();
        var data=await Task.Run(()=>{
            var file=action.File;
            if(file.UncompressedLength>48<<20)throw new IOException("Animation exceeds preview limit");
            return file.GetData();
        },ct);
        ct.ThrowIfCancellationRequested();
        var model=monster.Resource!.ModelPath;
        if(!S.Packs.FileExists(model))throw new FileNotFoundException("Missing monster model: "+model);
        motionTitle.Text=$"m{monster.Model:D4} / b{monster.Base:D4}   ·   {action.Clip.Name}";
        skills.IsVisible=skill!=null;monsterPlayback=true;path.Text=model;resources.IsVisible=false;
        modelView.IsVisible=false;playView.IsVisible=true;
        var overlays=skill?.Effects.Select(f=>new StudioClip(f.Path,Frame:f.Frame,Placement:f.Placement,Frames:f.Frames)).ToArray();
        player.Content=new PlaybackPanel(S.Packs,data,()=>model,action.Clip.Name,true,overlays,skill?.Frame??0,clipIndex:action.Clip.Index,timing:skill?.Timing,autoEffects:playEffects,rememberFx:on=>playEffects=on,game:S,settings:W.Pref,monsterRow:monster.RowId);
        W.Status(action.ToString());
    }
    async Task PlayClip(StudioClip clip)
    {
        using var progress=loading.BeginLoad();
        path.Text=clip.Path;motionTitle.Text=Path.GetFileName(clip.Path);
        var ct=Begin("Loading "+clip.Path);
        StopPlayback();
        var data=await Task.Run(()=>{
            var file=S.Packs.GetFile(clip.Path);
            if(file.CommonHeader.Length>48<<20)throw new IOException("File exceeds preview limit");
            return file.GetData();
        },ct);
        ct.ThrowIfCancellationRequested();
        var items=resources.Items.OfType<StudioClip>().ToArray();
        var overlays=clip.Overlays(items);
        CharacterModel? actor=null;
        string warning="";
        if(Actor is {} preset && clip.IsMotion&&PapFile.ReadHeader(data).ModelType==0)
        {
            try{
                actor=await Task.Run(()=>new CharacterBuilder(S.Game,S.Lang).Resolve(preset,ct),ct);
                warning=string.Join(" · ",actor.Warnings);
            }
            catch(Exception e) when(!ct.IsCancellationRequested){warning="Default actor · "+Error(e);}
            ct.ThrowIfCancellationRequested();
        }
        var panel=new PlaybackPanel(S.Packs,data,SceneModels,clip.Clip,true,overlays,clip.Frame,clip.Path,actor:actor,sequence:clip.Sequence,timing:clip.Timing,self:clip.Self,autoEffects:playEffects,rememberFx:on=>playEffects=on,game:S,settings:W.Pref);
        player.Content=panel;
        ToolTip.SetTip(resources,clip.ToString());
        W.Status(warning!=""?warning:$"{resources.ItemCount} resources   ·   {clip.Path}");
    }
    async Task ShowResources(Subject subject)
    {
        using var progress=loading.BeginLoad();
        string? model=SceneModels()?.Split(" + ")[0];
        var token=Begin("Resolving timelines and clips for "+subject.Name);
        StudioClip[] matches;
        await gate.WaitAsync(token);
        try{matches=await Task.Run(()=>library.Resolve(subject,model,token),token);}
        finally{gate.Release();}
        token.ThrowIfCancellationRequested();
        if(matches.Length==0)
        {
            BackToModel();W.Status("No matching PAP or AVFX for "+subject.Name+". Check the model, path catalog and game version.");return;
        }
        modelView.IsVisible=false;playView.IsVisible=true;
        resources.IsVisible=true;monsterPlayback=skills.IsVisible=false;
        resources.ItemsSource=matches;resources.SelectedIndex=0;
    }
    async Task Load(bool append, bool direct = false, Asset? asset = null)
    {
        using var progress=loading.BeginLoad();
        string file = path.Text?.Trim() ?? "";
        var subject = direct ? new Subject(file, (object?)asset ?? file, 0, "") : list.SelectedItem as Subject;
        if (subject == null) return;
        if(direct&&Path.GetExtension(file).ToLowerInvariant() is ".avfx" or ".pap" or ".tmb")
            subject=new(file,new StudioSource("file",file.ToLowerInvariant()),0,"");
        if(subject.Model is StudioSource){await ShowResources(subject);return;}
        BackToModel();
        var ct = Begin("Loading " + subject.Name); bool sub = secondary.IsChecked == true; string p = part.SelectedItem?.ToString() ?? "All";
        int? race = int.TryParse(body.Text, out int id) ? id : null;
        await gate.WaitAsync(ct);
        try
        {
            var loaded = await Task.Run(() => subject.Load(S, race, sub, p, ct), ct); ct.ThrowIfCancellationRequested();
            await viewport.Show(loaded,append,ct);
            modelPath=direct?file:loaded.ModelPaths.FirstOrDefault()??"";
            path.Text=modelPath;
            motionTitle.Text=modelPath.Length==0?"Game path…":Path.GetFileName(modelPath);
            levelScene=null;
            layerPicker.IsVisible=!append&&loaded.Layers.Any();
            if(layerPicker.IsVisible)
            {
                layerPicker.ItemsSource=loaded.Layers.Order().Prepend("All layers").ToArray();
                layerPicker.SelectedIndex=0;levelScene=loaded;
            }
            W.Status(subject.Name);
        }
        finally { gate.Release(); }
    }
    public override void Cancel() { editor?.Cancel();base.Cancel(); viewport.Cancel(); }
    public override void Dispose() { StopPlayback();editor?.Dispose();base.Dispose(); viewport.Dispose(); }
}
