using System.Diagnostics;
using System.Text;
namespace Godbert;

sealed class Playback:Window
{
    public Playback(SC.PackCollection source,string path,byte[] bytes,Func<string?> selected)
    {
        Title="Godbert  /  "+path;Width=990;Height=760;MinWidth=690;MinHeight=520;
        Background=CanvasBg;
        var panel=new PlaybackPanel(source,bytes,selected,path:path);
        Content=panel;
        Closed+=(_,_)=>panel.Dispose();
    }
}

sealed class PlaybackPanel:UserControl,IDisposable
{
    readonly GpuView gpu=new(){Pose=Camera.Default};
    readonly TextBlock status=Label(),clock=Label();
    readonly Slider seek=new(){Minimum=0,Maximum=1};
    readonly ComboBox rate=Choice(new[]{"0.25×","0.5×","1×","2×"},2);
    readonly CheckBox repeat=new(){Content="Loop",IsChecked=true};
    readonly Button toggle;
    readonly LoadingLayer loading=new();
    static void Icon(Button button,string label)
    {
        var shape=label switch{
            "Play"=>"M3 1 L15 8 L3 15 Z",
            "Pause"=>"M2 1 H6 V15 H2 Z M10 1 H14 V15 H10 Z",
            _=>"M1 1 L3.2 3.2 A7 7 0 1 1 1 10 L3.2 10 A5 5 0 1 0 4.6 4.6 L7 7 H1 Z"
        };
        button.Content=new PathIcon{Data=Geometry.Parse(shape),Width=14,Height=14};
        ToolTip.SetTip(button,label);
        Avalonia.Automation.AutomationProperties.SetName(button,label);
    }
    readonly DispatcherTimer timer=new(){Interval=TimeSpan.FromMilliseconds(33)};
    readonly Stopwatch watch=new();
    readonly CancellationTokenSource lifetime=new();
    readonly TextBox mdl=Input("MDL game paths separated by +"),sklb=Input("Skeleton path");
    readonly ComboBox rider=new(){IsVisible=false,MaxWidth=210};
    readonly Session? riderGame;
    readonly int? monsterRow;
    readonly ComboBox seats=new(){IsVisible=false,MinWidth=96};
    readonly Dictionary<int,CharacterPreset> passengers=[];
    bool changingSeat;
    readonly ComboBox clips=new(){MinWidth=120,MaxWidth=220};
    readonly SC.PackCollection packs;
    readonly byte[] data;
    readonly bool pap;
    readonly (string Skeleton,string Model) defaults;
    EffectTimeline schedule=new([],0,30);
    float targetDistance=5;
    readonly StudioClip[]? sequence;
    int linkedClip;
    float fps=30;
    readonly MotionTiming? firstTiming;
    readonly VisibilityCue[] visibility;
    readonly int timelineOrigin;
    internal int MotionCount=>motion?.ClipCount??0;
    internal int MotionIndex=>motion?.CurrentClip??0;
    internal float EndTime()=>schedule.EndTime(motion?.Duration??0,ReactionDuration,gpu.TargetSpan>0);
    int layerVersion;
    readonly CharacterModel? character;
    Motion? motion;
    Effect? effect;
    float zoom=1;
    bool busy;
    GpuBatch[] actorBatches=[];
    EffectPose? targetPose;
    Motion? targetMotion;
    internal IReadOnlyList<int> Impacts=>schedule.Impacts;
    internal Motion? TargetMotion=>targetMotion;
    internal float ReactionDuration=>targetMotion?.ReactionDuration??0;
    Scene? targetScene;
    GpuBatch[] targetBatches=[];
    float placedAt;
    void PositionTarget()
    {
        float z=gpu.TargetSpan;
        if(motion==null)return;
        if(z==0||targetScene==null)
        {
            gpu.Batches=actorBatches;gpu.TargetSize=0;
            return;
        }
        if(z!=placedAt)
        {
            foreach(var b in targetBatches)
                for(int i=2;i<b.Vertices.Length;i+=b.Stride)b.Vertices[i]+=z-placedAt;
            placedAt=z;
        }
        gpu.TargetSize=targetScene.Diameter;
        gpu.Batches=[..actorBatches,..targetBatches];
    }

    internal async Task SetTarget(Session game,object? choice)
    {
        var ct=lifetime.Token;
        if(choice==null){targetMotion=null;targetPose=null;targetScene=null;targetBatches=[];}
        else
        {
            // Enumerated on the loader thread only when resident clips are incomplete.
            IEnumerable<PapFile.MonsterAnimation> Fallback(Xiv.ModelChara m)
            {
                IEnumerable<PapFile.MonsterAnimation> clips=[];
                try { clips=game.MonsterAnimations().WaitAsync(ct).GetAwaiter().GetResult()[m.Model].OrderByDescending(x=>x.Variant==m.Base); }
                catch(Exception e) when(e is not (OperationCanceledException or OutOfMemoryException)){Settings.Log(e.Message);}
                foreach(var clip in clips)yield return clip;
            }
            var loaded=await Task.Run(()=>{
                Scene scene;string skeleton;
                Motion? idle=null;
                if(choice is CharacterPreset preset){
                    var model=new CharacterBuilder(game.Game,game.Lang).Resolve(preset,ct);
                    skeleton=model.Skeleton;
                    idle=Motion.TargetIdle(packs,skeleton,model.Paths,ct,model,null,[]);
                    scene=idle?.Scene??model.Preview(packs,ct);
                }
                else if(choice is Xiv.ModelChara monster){
                    skeleton=Motion.MonsterSkeleton(monster.Model);
                    if(monster.OpenModel() is {} resolved)
                        idle=Motion.TargetIdle(packs,skeleton,resolved.File.Path,ct,null,resolved.Variant,Fallback(monster));
                    scene=idle?.Scene??Scene.FromCharacter(packs,monster,null,ct);
                }
                else throw new ArgumentException("Unknown target");
                if(scene.Parts.Count==0)throw new InvalidDataException("Target model unavailable");
                var pose=EffectPose.Target(packs,skeleton,scene);
                var batches=GpuBatch.Prepare(scene,ct).Select(b=>b with{IsTarget=true}).ToArray();
                foreach(var b in batches)
                    for(int i=0;i<b.Vertices.Length;i+=b.Stride){
                        b.Vertices[i]*=-1;b.Vertices[i+2]*=-1;
                        b.Vertices[i+3]*=-1;b.Vertices[i+5]*=-1;
                    }
                return (scene,pose,batches,idle);
            },ct);
            ct.ThrowIfCancellationRequested();
            (targetScene,targetPose,targetBatches,targetMotion)=loaded;placedAt=0;
        }
        PositionTarget();seek.Maximum=EndTime();Draw();
    }
    Button TargetPicker(Session game,Settings settings)
    {
        var button=new Button{Content="Target model",MaxWidth=175};
        var search=Input("Preset, ModelChara ID or monster model");
        var list=new ListBox{Height=300};
        var content=V("Auto,*",search,list);
        content.Width=330;
        var popup=new Avalonia.Controls.Flyout{Content=content};
        button.Flyout=popup;
        var items=new List<Named<object?>>{new("Point only",null)};
        foreach(var (name,preset) in settings.Characters.OrderBy(x=>x.Key))items.Add(new("Preset · "+name,preset));
        void Filter()=>list.ItemsSource=items.Where(x=>x.ToString().Contains(search.Text??"",StringComparison.OrdinalIgnoreCase)).ToArray();
        search.TextChanged+=(_,_)=>Filter();
        bool started=false;
        popup.Opened+=async (_,_)=>{
            list.SelectedIndex=-1;Filter();search.Focus();
            if(started)return;
            started=true;
            var ct=lifetime.Token;
            try{
                var monsters=await Task.Run(()=>Subject.Browse(game,2,ct).Where(x=>x.Model is Xiv.ModelChara m&&m.Resource?.ModelPath is {} path&&packs.FileExists(path))
                    .Select(x=>new Named<object?>("Monster · "+x.Name,x.Model)).ToArray(),ct);
                if(!ct.IsCancellationRequested){items.AddRange(monsters);Filter();}
            }
            catch(Exception e){started=false;if(!ct.IsCancellationRequested)status.Text=Error(e);}
        };
        list.SelectionChanged+=async (_,_)=>{
            if(list.SelectedItem is not Named<object?> choice||!popup.IsOpen)return;
            popup.Hide();button.IsEnabled=false;
            try{
                await SetTarget(game,choice.Value);
                button.Content=choice.Value is Xiv.ModelChara m?$"Monster {m.RowId}":choice.Value==null?"Target model":choice.ToString();
                ToolTip.SetTip(button,choice.ToString());
            }
            catch(Exception e){if(!lifetime.IsCancellationRequested)status.Text=Error(e);}
            finally{button.IsEnabled=true;}
        };
        return button;
    }
    public PlaybackPanel(SC.PackCollection source,byte[] bytes,Func<string?> selected,string? clip=null,bool studio=false,StudioClip[]? overlays=null,int startFrame=0,string path="",bool inline=false,int? clipIndex=null,bool autoEffects=false,CharacterModel? actor=null,Action<bool>? rememberFx=null,StudioClip[]? sequence=null,bool self=false,MotionTiming? timing=null,Session? game=null,Settings? settings=null,int? monsterRow=null)
    {
        this.monsterRow=monsterRow;
        visibility=sequence?.FirstOrDefault(s=>s.IsMotion)?.Visibility??[];
        timelineOrigin=startFrame;
        this.sequence=sequence;firstTiming=timing??sequence?.FirstOrDefault(s=>s.IsMotion)?.Timing;packs=source;data=bytes;pap=AssetData.Identify(bytes)==AssetKind.Pap;
        if(!pap&&AssetData.Identify(bytes)!=AssetKind.Avfx)throw new InvalidDataException("Expected PAP or AVFX");
        Background=CanvasBg;
        if(pap)
        {
            defaults=Motion.SelectRig(source,data,path);
            sklb.Text=defaults.Skeleton;mdl.Text=defaults.Model;
            if(actor!=null && PapFile.ReadHeader(bytes).ModelType==0 && !defaults.Skeleton.Contains("/skeleton/face/"))
            {
                character=actor;mdl.Text=actor.Paths;sklb.Text=actor.Skeleton;
            }
            var options=PapFile.ReadClips(bytes).Select(c=>new Named<int>(c.Name,c.Index)).ToArray();
            if(options.Length==0)throw new InvalidDataException("Empty PAP clip list");
            clips.ItemsSource=options;
            clips.SelectedIndex=Math.Max(0,Array.FindIndex(options,x=>clipIndex.HasValue?x.Value==clipIndex:clip==null?x.Value>=0:string.Equals(x.Name,clip,StringComparison.OrdinalIgnoreCase)));
            if(character==null&&studio&&selected() is {} paths&&paths.Contains("/model/")&&paths.Contains(defaults.Skeleton.Split('/')[2]))mdl.Text=paths;
            clips.SelectionChanged+=(_,_)=>LoadPreview();
        }
        void Pick()
        {
            var path=selected();
            if(path?.EndsWith(".mdl",StringComparison.OrdinalIgnoreCase)==true)mdl.Text=path;
            else if(path?.EndsWith(".sklb",StringComparison.OrdinalIgnoreCase)==true)sklb.Text=path;
            else status.Text=studio?"Load a model in Studio first.":"Select an MDL or SKLB in Explorer, then click Use selection.";
        }
        if(studio&&game!=null&&settings!=null&&pap&&Motion.IsMonsterRig(defaults.Skeleton))
        {
            riderGame=game;
            var presets=settings.Characters.OrderBy(x=>x.Key).ToArray();
            rider.ItemsSource=new[]{new Named<CharacterPreset?>("No rider",null)}.Concat(
                presets.Select(x=>new Named<CharacterPreset?>("Rider · "+x.Key,x.Value))).ToArray();
            foreach(var (slot,key) in settings.Passengers)
                if(slot is >=1 and <8&&settings.Characters.TryGetValue(key,out var passenger))passengers[slot]=passenger;
            void SelectSeat(){
                changingSeat=true;
                int slot=Math.Max(0,seats.SelectedIndex);
                var key=slot==0?settings.SelectedRider:settings.Passengers.GetValueOrDefault(slot);
                rider.SelectedIndex=1+Array.FindIndex(presets,x=>x.Key==key);
                changingSeat=false;
            }
            seats.SelectionChanged+=(_,_)=>SelectSeat();
            seats.ItemsSource=new[]{"Driver"};
            seats.SelectedIndex=0;
            SelectSeat();
            if(rider.SelectedItem is Named<CharacterPreset?> {Value:{} driver})passengers[0]=driver;
            rider.SelectionChanged+=(_,_)=>{
                if(changingSeat||busy||lifetime.IsCancellationRequested||rider.SelectedIndex<0)return;
                int slot=Math.Max(0,seats.SelectedIndex);
                var key=rider.SelectedIndex==0?"":presets[rider.SelectedIndex-1].Key;
                if(slot==0)settings.SelectedRider=key;
                else if(key=="")settings.Passengers.Remove(slot);
                else settings.Passengers[slot]=key;
                if(key=="")passengers.Remove(slot);
                else passengers[slot]=settings.Characters[key];
                settings.Save();
                LoadPreview();
            };
        }
        if(studio)Enter(sklb,LoadPreview);
        var models=studio ? H("Auto,*,Auto,Auto,Auto",Label("SKLB"),sklb,clips,seats,rider) : inline ? V("Auto,Auto",H("Auto,*,Auto",Label("MDL"),mdl,clips),H("Auto,*,Auto",Label("SKLB"),sklb,Btn("Load",LoadPreview,true))) :
            V("Auto,Auto",H("Auto,*,Auto",Label("MDL"),mdl,Btn("Use selection",Pick)),
            H("Auto,*,Auto,Auto,Auto,Auto",Label("SKLB"),sklb,clips,seats,rider,Btn("Load",LoadPreview,true)));
        models.IsVisible=pap;
        toggle=Btn("Play",()=>Play(!watch.IsRunning),true);
        var restart=Btn("",()=>{seek.Value=0;Play(true);});
        Icon(toggle,"Play");Icon(restart,"Restart");
        var bar=H("Auto,Auto,*,Auto,Auto,Auto",toggle,restart,seek,clock,rate,repeat);
        linkedClip=clips.SelectedIndex;
        var enable=new CheckBox{Content="Play FX",IsChecked=autoEffects};
        var layer=Choice(new[]{new Named<StudioClip?>("All timeline effects",null)}.Concat((overlays??[]).Select(x=>
            new Named<StudioClip?>($"{x.Frame-startFrame:+0;-0;0}f   {x.Path}",x))));
        layer.SelectedIndex=0;
        (Effect Fx,StudioClip Event)[] loaded=[];
        var speed=Choice(new[]{"30 fps","60 fps"});
        if(self)targetDistance=0;
        var distance=Choice(new[]{"Self","Target 2m","Target 5m","Target 10m"},self?0:2);
        distance.IsVisible=overlays is {Length:>0};
        bool ranged=false;
        void FrameTarget()
        {
            bool wasRanged=gpu.TargetSpan>0;
            gpu.TargetSpan=ranged?targetDistance:0;
            PositionTarget();
            if(wasRanged!=(gpu.TargetSpan>0))
                gpu.Pose=gpu.TargetSpan>0?Camera.Default with{Yaw=1.16f,Pitch=.16f,Zoom=zoom}:Camera.Default with{Zoom=zoom};
        }
        ToolTip.SetTip(distance,"Target distance in front of the actor.");
        distance.SelectionChanged+=(_,_)=>{
            targetDistance=distance.SelectedIndex switch{1=>2,2=>5,3=>10,_=>0};
            FrameTarget();
            seek.Maximum=EndTime();Draw();
        };
        var picker=game!=null&&settings!=null?TargetPicker(game,settings):new Button();
        void UpdatePicker()=>picker.IsVisible=game!=null&&settings!=null&&gpu.TargetSpan>0;
        distance.SelectionChanged+=(_,_)=>UpdatePicker();
        UpdatePicker();
        var fxBar=H("Auto,*,Auto,Auto,Auto",enable,layer,picker,distance,speed);
        fxBar.IsVisible=pap&&overlays is {Length:>0};
        ToolTip.SetTip(fxBar,"Scene-space preview. Select the TMB timing rate.");
        void RefreshOffset()
        {
            fps=speed.SelectedIndex==0?30f:60f;
            if(motion!=null)motion.FrameRate=fps;
            schedule=new(loaded,startFrame,fps);
            gpu.Placement=schedule.Placement;
            gpu.ExtraEffects=schedule.Layers;
            if(motion!=null){seek.Maximum=EndTime();seek.Value=Math.Min(seek.Value,seek.Maximum);}
        }
        speed.SelectionChanged+=(_,_)=>{RefreshOffset();Draw();};
        async void UpdateFx()
        {
            enable.IsEnabled=clips.SelectedIndex==linkedClip;
            layer.IsEnabled=distance.IsEnabled=speed.IsEnabled=enable.IsEnabled&&enable.IsChecked==true;
            int request=++layerVersion;
            loaded=[];effect=null;gpu.Fx=null;gpu.RequestNextFrameRendering();RefreshOffset();
            if(motion!=null)status.Text=motion.Summary;
            if(!layer.IsEnabled||layer.SelectedIndex<0)
            {
                ranged=false;FrameTarget();UpdatePicker();
                if(motion!=null){seek.Value=0;Draw();}
                return;
            }
            StudioClip[] selectedFx=layer.SelectedItem is Named<StudioClip?> {Value:{} selectedFxClip} ? [selectedFxClip] : overlays??[];
            try
            {
                var token=lifetime.Token;
                var next=await Task.Run(()=>SaintCoinach.Graphics.Preview.Effect.LoadTimeline(packs,selectedFx,token,Settings.Log),token);
                if(token.IsCancellationRequested||request!=layerVersion)return;
                if(next.Length==0){ranged=false;FrameTarget();UpdatePicker();status.Text="No readable effects";return;}
                ranged=next.Any(x=>x.Fx.UsesTarget(x.Event.Placement));
                FrameTarget();UpdatePicker();
                loaded=next;effect=gpu.Fx=next[0].Fx;RefreshOffset();
                status.Text=$"{next.Length}/{selectedFx.Length} effects · "+effect.Summary;
                if(motion!=null){seek.Value=0;if(watch.IsRunning)Play(true);}
                Draw();
            }
            catch(Exception ex){if(request==layerVersion)status.Text=Error(ex);}
        }
        if(fxBar.IsVisible)
        {
            layer.SelectionChanged+=(_,_)=>UpdateFx();
            enable.IsCheckedChanged+=(_,_)=>{rememberFx?.Invoke(enable.IsChecked==true);UpdateFx();};
            clips.SelectionChanged+=(_,_)=>UpdateFx();
            UpdateFx();
        }
        bool pan=false;
        var surface=new Border{Background=CanvasBg,ClipToBounds=true,Child=new Grid{Children={gpu,loading}}};
        Content=Card(V("Auto,Auto,*,Auto,Auto",models,fxBar,surface,H("*,Auto",status,Label("Right drag to pan · Wheel to zoom",12,Muted)),bar));
        Point? drag=null;
        surface.PointerPressed+=(_,e)=>{pan=e.GetCurrentPoint(surface).Properties.IsRightButtonPressed;drag=e.GetPosition(surface);e.Pointer.Capture(surface);};
        surface.PointerReleased+=(_,e)=>{drag=null;e.Pointer.Capture(null);};
        surface.PointerCaptureLost+=(_,_)=>drag=null;
        surface.PointerMoved+=(_,e)=>{
            if(drag is not {} p)return;
            var next=e.GetPosition(surface);
            float dx=(float)(next.X-p.X),dy=(float)(next.Y-p.Y);
            var pose=gpu.Pose;
            gpu.Pose=pan?pose with{X=pose.X+dx/(float)Math.Max(1,surface.Bounds.Width),Y=pose.Y+dy/(float)Math.Max(1,surface.Bounds.Height)}
                :pose with{Yaw=pose.Yaw+dx*.012f,Pitch=pose.Pitch+dy*.012f};
            drag=next;gpu.RequestNextFrameRendering();
        };
        surface.PointerWheelChanged+=(_,e)=>{
            zoom=Math.Clamp(zoom*(float)Math.Pow(1.15,e.Delta.Y),.05f,25);
            gpu.Pose=gpu.Pose with {Zoom=zoom};Draw();e.Handled=true;
        };
        gpu.Failed=message=>{Play(false);status.Text=message;};
        seek.ValueChanged+=(_,_)=>Draw();
        timer.Tick+=(_,_)=>{
            double next=seek.Value+watch.Elapsed.TotalSeconds*Math.Pow(2,rate.SelectedIndex-2);watch.Restart();
            if(next>=seek.Maximum)
            {
                if(repeat.IsChecked==true)next%=seek.Maximum;
                else {next=seek.Maximum;Play(false);}
            }
            seek.Value=next;
        };
        Loaded+=(_,_)=>{if(motion==null && (pap||effect==null))LoadPreview();};
        Unloaded+=(_,_)=>Play(false);
    }
    public void Dispose()
    {
        timer.Stop();lifetime.Cancel();gpu.Fx=null;
        motion=null;gpu.Model=null;gpu.Batches=[];actorBatches=[];targetBatches=[];targetScene=null;targetPose=null;targetMotion=null;
    }
    void Play(bool play)
    {
        if(play&&(motion!=null||effect!=null))
        {
            if(seek.Value>=seek.Maximum)seek.Value=0;
            watch.Restart();timer.Start();Icon(toggle,"Pause");
        }
        else {watch.Stop();timer.Stop();Icon(toggle,"Play");}
    }
    async void LoadPreview()
    {
        if(busy||lifetime.IsCancellationRequested)return;
        using var progress=loading.BeginLoad();
        busy=true;clips.IsEnabled=seats.IsEnabled=rider.IsEnabled=false;Play(false);
        status.Text="Reading "+(pap?"skeleton, tracks and meshes…":"emitter curves and textures…");
        var token=lifetime.Token;
        try
        {
            var model=mdl.Text??"";var skeleton=sklb.Text??"";
            if(pap)
            {
                motion=null;gpu.Model=null;gpu.Batches=[];gpu.RequestNextFrameRendering();
                var choice=(Named<int>)clips.SelectedItem!;
                int index=choice.Value;
                string movement=choice.Name;
                var occupants=passengers.OrderBy(x=>x.Key).ToArray();
                string? riderError=null;
                if(index<0)throw new InvalidDataException("No animation bound to this clip.");
                var steps=clips.SelectedIndex==linkedClip?sequence:null;
                var timing=clips.SelectedIndex==linkedClip?firstTiming:null;
                int skipped=0;
                var (next,batches)=await Task.Run(()=>{
                    var animation=Motion.Preview(packs,data,index,skeleton.Trim(),model,token,(skeleton,model)==defaults,character?.Skeleton==skeleton && character.Paths==model?character:null);
                    animation.FirstTiming=timing;
                    if(steps!=null)skipped=animation.AppendSequence(packs,data,steps,token,Settings.Log);
                    if(riderGame!=null&&animation.HasSeat)
                    {
                        animation.ConfigureSeats(packs,riderGame.Tables,model.Trim(),monsterRow);
                        foreach(var (slot,preset) in occupants.Where(p=>p.Key<animation.SeatCount))
                        try
                        {
                            var modelRider=new CharacterBuilder(riderGame.Game,riderGame.Lang).Resolve(preset,token);
                            animation.AttachRider(packs,modelRider,movement,token,riderGame.Tables,model.Trim(),slot);
                        }
                        catch(Exception ex) when(ex is not (OperationCanceledException or OutOfMemoryException)){riderError=$"Seat {slot+1} · {ex.Message}";}
                    }
                    return (animation,GpuBatch.Prepare(animation.Scene,token));
                },token);
                token.ThrowIfCancellationRequested();
                rider.IsVisible=riderGame!=null&&next.HasSeat&&rider.ItemCount>1;
                seats.IsVisible=rider.IsVisible&&next.SeatCount>1;
                if(seats.ItemCount!=Math.Max(1,next.SeatCount)){
                    seats.ItemsSource=Enumerable.Range(0,Math.Max(1,next.SeatCount)).Select(i=>i==0?"Driver":$"Seat {i+1}").ToArray();
                    seats.SelectedIndex=0;
                }
                ToolTip.SetTip(rider,riderError);
                motion=next;motion.FrameRate=fps;gpu.Model=next.Scene;actorBatches=batches;PositionTarget();
                status.Text=next.Summary+(riderError!=null?" · "+riderError:next.RiderClip!=null?" · "+next.RiderClip:"")+(skipped>0?$" · {skipped} skipped":"");seek.Maximum=EndTime();
            }
            else
            {
                effect=await Task.Run(()=>new Effect(packs,data,token),token);
                token.ThrowIfCancellationRequested();
                gpu.Model=effect.Stage;gpu.Fx=effect;status.Text=effect.Summary;seek.Maximum=effect.Duration;
            }
            seek.Value=0;Draw();Play(true);
        }
        catch(Exception ex){status.Text=Error(ex);}
        finally{busy=false;clips.IsEnabled=seats.IsEnabled=rider.IsEnabled=true;}
    }
    void Draw()
    {
        if(lifetime.IsCancellationRequested)return;
        try
        {
            float t=(float)seek.Value;
            clock.Text=$"{t:0.00} / {seek.Maximum:0.00} s";
            gpu.ActorVisibility=effect!=null&&sequence!=null&&clips.SelectedIndex==linkedClip
                ? schedule.Visibility(t,timelineOrigin,visibility) : 1;
            gpu.FxTime=pap?schedule.EffectTime(t):t;
            bool animate=motion!=null&&gpu.TargetSpan>0&&targetMotion!=null&&effect!=null;
            if(animate&&targetMotion is {} target)
            {
                schedule.SampleTarget(target,t);
                targetPose=target.CaptureEffectPose();
            }
            if(motion!=null){motion.Sample(schedule.MotionTime(t,motion.Duration));if(motion.ClipCount>1)clock.Text+=$" · {motion.CurrentClip+1}/{motion.ClipCount}";gpu.ActorPose=effect==null?null:motion.CaptureEffectPose(targetDistance,targetPose);gpu.RefreshVertices(animate?targetScene:null);}
            else gpu.RequestNextFrameRendering();
        }
        catch(Exception ex){Play(false);status.Text=Error(ex);}
    }
}
