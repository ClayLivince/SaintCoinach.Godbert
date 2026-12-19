using Slot=SaintCoinach.Xiv.EquipmentSlot;

namespace Godbert;

sealed class CharacterPage:Page
{
    readonly CharacterBuilder maker;
    readonly ModelViewport viewport;
    readonly LoadingLayer loading=new();
    readonly Action<string> saved;
    readonly TextBox name=Input("Preset name"), gearQuery=Input("Item name or ID"), npcQuery=Input("ENPC name or ID");
    readonly ComboBox npcRace=Picker(),npcTribe=Picker(),npcGender=Picker(),npcGear=Picker();
    readonly ComboBox skin=Picker(),origin=Picker(),face=Picker(),hair=Picker(),tail=Picker(),slot=Picker();
    readonly TextBlock worn=Label("",13,Accent),notice=Label("",13,Muted),source=Label("",13,Muted);
    readonly ListBox gearList=new(),npcList=new();
    readonly TextBox details=Output();
    readonly TabControl tabs=new();
    readonly Button save;
    CharacterPreset current=new();
    CharacterOrigin[] origins=[];
    ILookup<Slot,Garment>? gear;
    readonly Dictionary<(int Body,Slot Slot),Garment[]> available=[];
    CharacterPreset ReadNpc(NpcChoice entry)=>maker.Import(entry,gear);
    NpcChoice[] npcs=[];
    bool syncing,ready;
    string loaded="";
    static ComboBox Picker()=>new(){HorizontalAlignment=HorizontalAlignment.Stretch};
    static Control Field(string label,Control control)=>H("86,*",Label(label,13,Muted),control);
    public CharacterPage(Shell w,Action<string> onSave):base(w)
    {
        maker=new(S.Game,S.Lang);saved=onSave;
        viewport=new ModelViewport(w);
        notice.TextWrapping=Avalonia.Media.TextWrapping.Wrap;
        origin.PlaceholderText="CharaMake";
        name.MaxLength=96;
        worn.PointerEntered+=(_,_)=>ToolTip.SetTip(worn,worn.Text);
        ToolTip.SetTip(gearList,"Equipment available for the current model");
        ToolTip.SetTip(source,"Imported values remain in the original ENPC record");
        slot.ItemsSource=CharacterBuilder.Slots.ToArray();slot.SelectedItem=Slot.Body;
        skin.ItemTemplate=new Avalonia.Controls.Templates.FuncDataTemplate<SkinTone>((tone,_)=>Row(
            new Border{Width=36,Height=18,CornerRadius=new CornerRadius(3),Background=new SolidColorBrush(Color.FromRgb(tone.R,tone.G,tone.B))},
            Label(tone.Index.ToString())));
        skin.SelectionChanged+=(_,_)=>{
            if(syncing||skin.SelectedItem is not SkinTone tone)return;
            current.Parameters["SkinColor"]=tone.Index;
            Refresh();
        };
        var appearance=Col(Label("CharaMake",15,Accent),origin,Field("Face",face),Field("Skin",skin),Field("Hair",hair),Field("Tail / ears",tail),source,controls);
        var equipment=V("Auto,Auto,Auto,*",H("*,Auto",slot,Btn("Remove",()=>Equip(null))),worn,gearQuery,gearList);
        ToolTip.SetTip(details,"≈ closest model match · (+n) additional items sharing this model");
        npcGear.ItemsSource=new[]{"Any gear","Equipped","Unequipped","Unavailable","Missing"};
        ToolTip.SetTip(npcGear,"Equipped · all requested models found\nUnavailable · no requested model found\nMissing · incomplete outfit or missing base body");
        npcGender.ItemsSource=new[]{"All genders","男性","女性"};
        npcGender.SelectedIndex=0;
        npcGear.SelectedIndex=0;
        var npc=V("Auto,Auto,Auto,*,Auto,*,Auto",npcQuery,H("*,*",npcRace,npcTribe),H("*,*",npcGender,npcGear),npcList,Label("Source parameters",13,Muted),details,Btn("Copy to character",Import,true));
        tabs.ItemsSource=new TabItem[]{
            new(){Header="Look",Content=new ScrollViewer{Content=appearance}},
            new(){Header="Gear",Content=equipment},new(){Header="ENPC",Content=npc}};
        save=Btn("Save & use",Save,true);
        View=H("366,*",Card(V("Auto,*,Auto",H("*,Auto",name,save),tabs,notice)),new Grid{Children={viewport.View,loading}});
        name.TextChanged+=(_,_)=>UpdateSave();
        slot.SelectionChanged+=(_,_)=>FilterGear();
        gearQuery.TextChanged+=(_,_)=>FilterGear();
        gearList.SelectionChanged+=(_,_)=>{if(gearList.SelectedItem is Garment item)Equip(item);};
        npcRace.SelectionChanged+=(_,_)=>UpdateTribes();
        npcTribe.SelectionChanged+=(_,_)=>FilterNpc();
        npcGender.SelectionChanged+=(_,_)=>FilterNpc();
        npcGear.SelectionChanged+=(_,_)=>FilterNpc();
        npcQuery.TextChanged+=(_,_)=>FilterNpc();
        tabs.SelectionChanged+=(_,e)=>{
            if(e.Source!=tabs)return;
            UpdateSave();
            if(tabs.SelectedIndex==2)PreviewNpc();
            else Refresh();
        };
        npcList.SelectionChanged+=(_,_)=>PreviewNpc();
        void PreviewNpc()
        {
            if(tabs.SelectedIndex!=2)return;
            details.Text="";
            if(npcList.SelectedItem is not NpcChoice row){Refresh();return;}
            try{
                var c=ReadNpc(row);
                details.Text=$"{row.Gear}   {row.Loaded}/{row.Requested} models\n"+string.Join("\n",c.Parameters.Select(p=>$"{p.Key}   {p.Value}").Concat(c.Equipment.Select(e=>$"{e.Key}   {e.Value}  [{e.Value.Model}]")));
                Refresh(c);
            }catch(Exception e){details.Text=Error(e);Refresh();}
        }
        origin.SelectionChanged+=(_,_)=>{
            if(syncing||origin.SelectedItem is not CharacterOrigin entry)return;
            current.Parameters.Remove("BodyType");
            current=current with{Race=entry.Race,Tribe=entry.Tribe,Gender=entry.Gender,Face=1,Hair=1,Tail=1};
            Sync(false);
        };
        foreach(var box in new[]{face,hair,tail})box.SelectionChanged+=(_,_)=>{
            if(syncing)return;
            current=current with{Face=face.SelectedItem as int? ??0,Hair=hair.SelectedItem as int? ??0,Tail=tail.SelectedItem as int? ??0};
            Refresh();
        };
    }
    public async Task Initialize()
    {
        if(ready)return;
        ready=true;
        var ct=Lifetime.Token;
        notice.Text="Reading CharaMake…";
        try{origins=await Task.Run(maker.Origins,ct);}
        catch(Exception e) when(!ct.IsCancellationRequested){Settings.Log(e.Message);}
        ct.ThrowIfCancellationRequested();
        origin.ItemsSource=origins;
        npcRace.ItemsSource=new[]{new Named<int>("All races",0)}.Concat(Enumerable.Range(1,8)
            .Select(i=>new Named<int>(origins.FirstOrDefault(o=>o.Race==i)?.Name.Split(" · ")[0]??$"Race {i}",i))).ToArray();
        npcRace.SelectedIndex=0;
        LoadPreset(W.Pref.SelectedCharacter);
        gearQuery.PlaceholderText="Loading items…";
        npcQuery.PlaceholderText="Loading residents…";
        try{gear=await Task.Run(()=>maker.Wardrobe(ct),ct);ct.ThrowIfCancellationRequested();FilterGear();gearQuery.PlaceholderText="Item name or ID";}
        catch(Exception e) when(!ct.IsCancellationRequested){gearQuery.PlaceholderText="Items unavailable";ToolTip.SetTip(gearQuery,Error(e));}
        try{npcs=await Task.Run(()=>maker.Residents(ct),ct);ct.ThrowIfCancellationRequested();UpdateTribes();npcQuery.PlaceholderText="ENPC name or ID";}
        catch(Exception e) when(!ct.IsCancellationRequested){npcQuery.PlaceholderText="ENPC unavailable";ToolTip.SetTip(npcQuery,Error(e));}
    }
    void UpdateTribes()
    {
        int race=npcRace.SelectedItem is Named<int> r?r.Value:0;
        int previous=npcTribe.SelectedItem is Named<int> t?t.Value:0;
        var tribes=origins.Where(o=>race==0||o.Race==race).DistinctBy(o=>o.Tribe).OrderBy(o=>o.Tribe)
            .Select(o=>new Named<int>(o.Name.Split(" · ").ElementAtOrDefault(1)??$"Tribe {o.Tribe}",o.Tribe)).ToList();
        foreach(var id in npcs.Where(n=>race==0||n.Race==race).Select(n=>n.Tribe).Distinct().Order())
            if(id>0&&tribes.All(t=>t.Value!=id))tribes.Add(new($"Tribe {id}",id));
        tribes.Insert(0,new("All tribes",0));
        npcTribe.ItemsSource=tribes;
        npcTribe.SelectedIndex=Math.Max(0,tribes.FindIndex(t=>t.Value==previous));
        FilterNpc();
    }
    void FilterNpc()
    {
        string q=npcQuery.Text?.Trim()??"";
        int race=npcRace.SelectedItem is Named<int> r?r.Value:0;
        int tribe=npcTribe.SelectedItem is Named<int> t?t.Value:0;
        int gender=npcGender.SelectedIndex-1;
        int state=npcGear.SelectedIndex;
        npcList.ItemsSource=npcs.Where(n=>(race==0||n.Race==race)&&(tribe==0||n.Tribe==tribe)
            &&(gender<0||n.Gender==gender)&&(state<=0||(int)n.Gear==state)
            &&(q==""||n.ToString().Contains(q,StringComparison.OrdinalIgnoreCase))).ToArray();
    }
    void Import()
    {
        if(npcList.SelectedItem is not NpcChoice entry)return;
        try{
            var c=ReadNpc(entry);
            if(c.Race is <1 or >8 || c.Gender>1){notice.Text="This NPC has no human appearance.";return;}
            current=c;loaded="";name.Text=entry.Name==""?$"ENPC {entry.Id}":entry.Name;
            tabs.SelectedIndex=0;Sync(true);
        }catch(Exception e){notice.Text=Error(e);}
    }
    void UpdateSave()
    {
        string key=name.Text?.Trim()??"";
        save.IsEnabled=tabs.SelectedIndex!=2&&key.Length>0&&(!W.Pref.Characters.ContainsKey(key)||key==loaded);
        save.Content=key!=""&&key==loaded?"Update & use":"Save & use";
        ToolTip.SetTip(save,save.IsEnabled?"Use this character for human actions":"Enter an unused preset name");
    }
    void Save()
    {
        string key=name.Text?.Trim()??"";
        if(key==""||!save.IsEnabled)return;
        var previous=W.Pref.Characters.GetValueOrDefault(key);
        var selected=W.Pref.SelectedCharacter;
        W.Pref.Characters[key]=current.Copy();
        W.Pref.SelectedCharacter=key;
        if(!W.Pref.TrySave())
        {
            W.Pref.SelectedCharacter=selected;
            if(previous==null)W.Pref.Characters.Remove(key);else W.Pref.Characters[key]=previous;
            notice.Text="Could not save preset. Check workspace permissions.";
            return;
        }
        loaded=key;
        saved(key);UpdateSave();notice.Text="Saved · "+key;
    }
    public void LoadPreset(string key)
    {
        if(tabs.SelectedIndex==2)tabs.SelectedIndex=0;
        loaded=key;
        current=W.Pref.Characters.GetValueOrDefault(key)?.Copy()??new();
        name.Text=key;Sync(true);
    }
    readonly StackPanel controls=Col();
    void BuildOptions()
    {
        controls.Children.Clear();
        var options=maker.Options(current);
        int Get(string k,int fallback=0)=>current.Parameters.GetValueOrDefault(k,fallback);
        void Put(string k,int value)
        {
            if(syncing)return;
            current.Parameters[k]=value;
            Refresh();
        }
        void Add(string label,Control node)=>controls.Children.Add(H("116,*",Label(label,13,Muted),node));
        void Section(string title)=>controls.Children.Add(Label(title,14,Accent));
        void Flag(string label,string key,int bit=128)
        {
            var box=new CheckBox{Content=label,IsChecked=(Get(key)&bit)!=0};
            box.IsCheckedChanged+=(_,_)=>Put(key,box.IsChecked==true?Get(key)|bit:Get(key)&~bit);
            controls.Children.Add(box);
        }
        void Swatch(string label,string key,int fallback,bool dual=false)
        {
            var box=Picker();
            box.Name=key;box.ItemTemplate=skin.ItemTemplate;
            int value=Get(key,fallback);
            var tones=maker.Palette(current,key).Where(t=>t.Index==value||
                (dual?t.Index%128<96:t.Index<192)).ToArray();
            box.ItemsSource=tones;
            box.SelectedIndex=Array.FindIndex(tones,t=>t.Index==value);
            box.SelectionChanged+=(_,_)=>{if(box.SelectedItem is SkinTone t)Put(key,t.Index);};
            Add(label,box);
        }
        void Range(string label,string key,int code)
        {
            if(!options.ContainsKey(code))return;
            int initial=Math.Clamp(Get(key,50),0,100);
            var slider=new Slider{Name=key,Minimum=0,Maximum=100,TickFrequency=1,IsSnapToTickEnabled=true,Value=initial};
            var number=Label(initial.ToString(),12,Muted);
            slider.ValueChanged+=(_,_)=>{int v=(int)slider.Value;number.Text=v.ToString();Put(key,v);};
            Add(label,H("*,32",slider,number));
        }
        void ChoiceField(string label,string key,int code,int fallback,int[]? explicitIds=null)
        {
            if(!options.TryGetValue(code,out int count))return;
            var box=Picker();
            int value=Get(key,fallback)&127;
            int[] choices=explicitIds??Enumerable.Range(0,Math.Min(128,count)).ToArray();
            if(!choices.Contains(value))choices=[value,..choices];
            box.ItemsSource=choices;
            box.SelectedItem=value;
            box.SelectionChanged+=(_,_)=>{if(box.SelectedItem is int id)Put(key,(Get(key)&128)|id);};
            Add(label,box);
        }
        Section("Body");
        Range("Height","Height",3);
        Range(current.Race switch{8=>"Ear length",4 or 6 or 7=>"Tail length",_=>"Muscle tone"},"BustOrTone1",21);
        Range("Bust","ExtraFeature2OrBust",23);
        Section("Hair and eyes");
        Swatch("Hair color","HairColor",5);
        Flag("Highlights","HairHighlight");
        Swatch("Highlights","HairHighlightColor",1);
        Swatch("Left eye","EyeColor",37);
        Swatch("Right eye","EyeHeterochromia",Get("EyeColor",37));
        Flag("Small irises","EyeShape");
        Section("Face");
        ChoiceField("Jaw","Jaw",18,1);
        ChoiceField("Eye shape","EyeShape",16,2);
        ChoiceField("Eyebrows","Eyebrows",14,2);
        ChoiceField("Nose","Nose",17,2);
        ChoiceField("Mouth","Mouth",19,1);
        Flag("Lip color","Mouth");
        Swatch("Lips","LipColor",20,true);
        Section("Facial features");
        var flags=new WrapPanel();
        for(int i=0;i<7;i++)
        {
            int bit=1<<i;
            var flag=new CheckBox{Content=(i+1).ToString(),IsChecked=(Get("FacialFeature")&bit)!=0,MinWidth=53};
            flag.IsCheckedChanged+=(_,_)=>Put("FacialFeature",flag.IsChecked==true?Get("FacialFeature")|bit:Get("FacialFeature")&~bit);
            flags.Children.Add(flag);
        }
        controls.Children.Add(flags);
        Swatch("Tattoo","FacialFeatureColor",5);
        ChoiceField("Face paint","FacePaint",24,0,maker.Paints());
        Flag("Mirror face paint","FacePaint");
        Swatch("Paint color","FacePaintColor",5,true);
    }
    void Sync(bool preserve)
    {
        syncing=true;
        try
        {
            origin.SelectedItem=origins.FirstOrDefault(o=>o.Race==current.Race&&o.Tribe==current.Tribe&&o.Gender==current.Gender);
            int skinId=current.Parameters.GetValueOrDefault("SkinColor",40);
            var tones=maker.SkinColors(current).Where(t=>t.Index<192||t.Index==skinId).ToArray();
            skin.ItemsSource=tones;
            skin.IsEnabled=tones.Length>0;
            skin.SelectedIndex=Array.FindIndex(tones,t=>t.Index==skinId);
            int Populate(ComboBox box,int key,int value)
            {
                var items=maker.Features(current,key);
                if(preserve && !items.Contains(value) && value>0)items=[value,..items];
                if(key!=5||preserve&&value==0)items=[0,..items];
                box.ItemsSource=items;
                box.IsEnabled=items.Length>1;
                int choice=items.Contains(value)?value:items.FirstOrDefault();
                box.SelectedItem=choice;return choice;
            }
            current=current with{Face=Populate(face,5,current.Face),Hair=Populate(hair,6,current.Hair),Tail=Populate(tail,22,current.Tail)};
            source.Text=current.Npc>0?$"ENPC {current.Npc}  {current.NpcName}":$"Character model  c{current.Body:D4}";
            BuildOptions();FilterGear();UpdateSave();
        }
        finally{syncing=false;}
        Refresh();
    }
    void FilterGear()
    {
        if(slot.SelectedItem is not Slot target)return;
        worn.Text=current.Equipment.GetValueOrDefault(target)?.ToString()??"Default";
        var q=gearQuery.Text?.Trim()??"";
        if(gear==null)return;
        var key=(maker.BodyFor(current),target);
        if(!available.TryGetValue(key,out var items))
            available[key]=items=gear[target].Where(i=>maker.Available(current,target,i)).ToArray();
        gearList.ItemsSource=items.Where(i=>q==""||i.ToString().Contains(q,StringComparison.OrdinalIgnoreCase)).ToArray();
    }
    void Equip(Garment? item)
    {
        if(slot.SelectedItem is not Slot target || syncing)return;
        CharacterBuilder.Equip(current,target,item);
        if(item==null)gearList.SelectedIndex=-1;
        worn.Text=item?.ToString()??"Default";
        Refresh();
    }
    void Refresh(CharacterPreset? preview=null)=>Run(async()=>{
        var ct=Begin("Assembling character…");
        using var progress=loading.BeginLoad();
        var copy=(preview??current).Copy();
        viewport.View.IsVisible=preview==null;
        if(preview!=null&&(copy.Race is <1 or >8||copy.Gender>1))
        {
            notice.Text="This NPC has no human appearance.";
            return;
        }
        notice.Text="Loading…";
        try
        {
            await Task.Delay(100,ct);
            var (model,scene)=await Task.Run(()=>{
                var model=maker.Resolve(copy,ct);
                return (model,model.Preview(S.Packs,ct));
            },ct);
            ct.ThrowIfCancellationRequested();
            viewport.View.IsVisible=true;
            await viewport.Show(scene,false,ct);
            ct.ThrowIfCancellationRequested();
            notice.Text=model.Warnings.Length==0?$"{model.Parts.Length} parts · c{model.Body:D4}":string.Join(" · ",model.Warnings);
            ToolTip.SetTip(notice,model.Paths);
            W.Status(notice.Text);
        }
        catch(Exception e) when(!ct.IsCancellationRequested){notice.Text=Error(e);}
    });
    public override void Dispose(){base.Dispose();viewport.Dispose();}
}
