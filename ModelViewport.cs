namespace Godbert;

// Shared interactive model surface. The owning browser supplies scene and cancellation.
sealed class ModelViewport : Page
{
    readonly CheckBox wire=new(){Content="Wire"};
    public Scene? Current=>scene;
    readonly GpuView gpu = new();
    readonly TextBlock backend = Label("Initializing graphics…", 12, Muted);
    readonly ComboBox hide=new(){MinWidth=100,MaxWidth=220,PlaceholderText="Hide material"};
    readonly Slider light=new(){Minimum=-3.14,Maximum=3.14,Value=-.65,Width=95};
    readonly Slider cut=new(){Minimum=0,Maximum=1,Width=100};
    readonly CheckBox detail=new(){Content="Detail",IsChecked=true};
    readonly Slider exposure = new() { Minimum = .25, Maximum = 2.5, Value = 1, Width = 112 };
    bool software;
    readonly Image view = new() { Stretch = Stretch.Uniform };
    readonly TextBlock caption = Label("Choose a model, then Replace or Add.", 13, Muted);
    Scene? scene;
    Bitmap? image;
    Camera camera = Camera.Default;
    Point? start;
    bool pan, drawing, dirty;
    CancellationTokenSource? frame;
    public ModelViewport(Shell w):base(w)
    {
        var surface = Card(new Grid { Children = { view, gpu } }, 0);
        gpu.Ready = renderer => backend.Text = "GPU   ·   " + renderer;
        gpu.Failed = reason =>
        {
            if (Lifetime.IsCancellationRequested || software) return;
            software = true;
            gpu.IsVisible = false;
            gpu.Model = null; gpu.Batches = [];
            hide.IsEnabled=detail.IsEnabled=light.IsEnabled=cut.IsEnabled=exposure.IsEnabled=false;
            backend.Text = "CPU   ·   " + reason;
            Settings.Log(reason);
            Draw();
        };
        hide.SelectionChanged+=(_,_)=>{gpu.HiddenMaterial=(hide.SelectedItem as Named<string?>)?.Value;Draw();};
        light.ValueChanged+=(_,_)=>Draw();
        cut.ValueChanged+=(_,_)=>Draw();
        detail.IsCheckedChanged+=(_,_)=>Draw();
        ToolTip.SetTip(cut,"Slice away surfaces facing the camera. Drag back to the left to restore.");
        exposure.PropertyChanged += (_, e) => { if (e.Property == Slider.ValueProperty) Draw(); };
        gpu.Loaded+=async (_,_)=>{
            try{await Task.Delay(5000,Lifetime.Token);}
            catch(OperationCanceledException){return;}
            if (gpu.IsEffectivelyVisible && !gpu.Active) gpu.Failed("GPU initialization unavailable");
        };
        surface.PointerPressed += (_, e) => { start = e.GetPosition(surface); pan = e.GetCurrentPoint(surface).Properties.IsRightButtonPressed; e.Pointer.Capture(surface); };
        surface.PointerReleased += (_, e) => { start = null; e.Pointer.Capture(null); Draw(); };
        surface.PointerCaptureLost += (_, _) => start = null;
        surface.PointerMoved += (_, e) =>
        {
            if (start is not { } prev) return; var p = e.GetPosition(surface); start = p;
            float dx = (float)(p.X - prev.X), dy = (float)(p.Y - prev.Y);
            camera = pan ? camera with { X = camera.X + dx / (float)Math.Max(1, surface.Bounds.Width), Y = camera.Y + dy / (float)Math.Max(1, surface.Bounds.Height) } :
                camera with { Yaw = camera.Yaw + dx * .012f, Pitch = camera.Pitch + dy * .012f };
            Draw();
        };
        surface.PointerWheelChanged += (_, e) => { camera = camera with { Zoom = Math.Clamp(camera.Zoom * (float)Math.Pow(1.14, e.Delta.Y), .1f, 40) }; Draw(); e.Handled = true; };
        wire.IsCheckedChanged += (_, _) => Draw(); surface.SizeChanged += (_, _) => Draw();
        var reset=Btn("Reset",()=>{camera=scene?.Home??Camera.Default;cut.Value=0;light.Value=-.65;exposure.Value=1;Draw();});
        var controls=H("Auto,*,Auto,*,Auto,*,Auto",Label("Exposure",12,Muted),exposure,Label("Light",12,Muted),light,Label("Slice",12,Muted),cut,detail);
        exposure.Width=light.Width=cut.Width=double.NaN;
        var more=new Expander{Header="Lighting & materials",Content=Col(controls,H("*,Auto",backend,hide)),HorizontalAlignment=HorizontalAlignment.Stretch};
        var export=Actions("Export",("PNG",()=>Run(()=>Export("png"))),("OBJ",()=>Run(()=>Export("obj"))),("FBX",()=>Run(()=>Export("fbx"))));
        View=V("Auto,*,Auto",H("*,Auto,Auto,Auto",caption,wire,reset,export),surface,more);
    }
    public async Task Show(Scene loaded,bool append,CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
            if (append && scene != null) { var merged = new Scene(); merged.Merge(scene); merged.Merge(loaded); loaded = merged; }
            if (!software)
            {
                var batches = await Task.Run(() => GpuBatch.Prepare(loaded, ct), ct);
                ct.ThrowIfCancellationRequested();
                if (!software) { gpu.Batches = batches; gpu.Model = loaded; }
            }
            if (!append || scene == null) camera = loaded.Home;
            scene = loaded;
            hide.ItemsSource=new Named<string?>[]{new("Show all",null)}.Concat(scene.Parts.Select(p=>p.Surface?.Path)
                .OfType<string>().Distinct().Order().Select(x=>new Named<string?>("Hide "+Path.GetFileName(x),x))).ToArray();
            hide.SelectedIndex=0;
            caption.Text = scene.Summary;
            ToolTip.SetTip(caption,string.Join("\n",scene.Parts.Select(x=>x.Surface).OfType<StudioMaterial>().Distinct()
                .Select(x=>x.Shader+"   "+x.Path).Concat(scene.Missing).Take(32))); Draw();
    }
    public void Draw()
    {
        if (scene == null || Lifetime.IsCancellationRequested) return;
        if (!software)
        {
            gpu.Pose = camera with { Wire = wire.IsChecked == true };
            gpu.Cut=(float)cut.Value;gpu.LightAngle=(float)light.Value;gpu.Details=detail.IsChecked==true;
            gpu.Exposure = (float)exposure.Value;
            gpu.RequestNextFrameRendering();
            return;
        }
        dirty = true;
        if (drawing) return;
        drawing = true;
        Run(async () =>
        {
            try
            {
                while (dirty && !Lifetime.IsCancellationRequested)
                {
                    dirty = false; var model = scene; var pose = camera with { Wire = wire.IsChecked == true };
                    double scale = start == null ? 1 : .55;
                    int width = Math.Clamp((int)(view.Bounds.Width * scale), 240, 1600);
                    int height = Math.Clamp((int)(view.Bounds.Height * scale), 180, 1200);
                    frame?.Dispose(); frame = CancellationTokenSource.CreateLinkedTokenSource(Lifetime.Token);
                    var ct = frame.Token;
                    var result = await Task.Run(() => model.Render(pose, width, height, ct), ct);
                    ct.ThrowIfCancellationRequested();
                    if (model != scene) continue;
                    var next = result.Bitmap(); view.Source = next; image?.Dispose(); image = next;
                }
            }
            finally { drawing = false; }
        });
    }
    async Task Export(string ext)
    {
        if (scene is not { } model || await W.Save((model.Limited ? "godbert-partial." : "godbert.") + ext) is not string file) return;
        if (ext == "png")
        {
            var snapshot = camera with { Wire = wire.IsChecked == true };
            var width = Math.Clamp((int)view.Bounds.Width, 1, 2048);
            var height = Math.Clamp((int)view.Bounds.Height, 1, 2048);
            var render = Begin("Rendering PNG…");
            var pixels = software ? await Task.Run(() => model.Render(snapshot, width, height, render), render)
                : await gpu.Capture().WaitAsync(TimeSpan.FromSeconds(10), render);
            await Task.Run(() => Pictures.SavePng(pixels, file), render);
            W.Status("Saved " + file); return;
        }
        var ct = Begin("Writing geometry…"); await Task.Run(() => model.Export(file, ct), ct); W.Status("Saved " + file);
    }
    public override void Cancel(){base.Cancel();frame?.Cancel();}
    public override void Dispose()
    {
        base.Dispose();frame?.Cancel();view.Source=null;image?.Dispose();gpu.Model=null;gpu.Batches=[];scene=null;
    }
}
