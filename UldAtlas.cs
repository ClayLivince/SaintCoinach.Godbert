using Avalonia.Controls.Primitives;
namespace Godbert;

sealed class UldCanvas:Control,IDisposable
{
    static readonly Pen line=new(ColorOf("#667CC5FA"),1);
    static readonly Pen[] glow=Enumerable.Range(0,7).Select(i=>new Pen(new SolidColorBrush(Color.FromArgb((byte)(255*Math.Pow(.65,i)),54,177,255)),1.25)).ToArray();
    readonly Bitmap bitmap;
    internal readonly UldSlice[] Slices;
    internal readonly Pixels Source;
    UldSlice? hover;
    int zoom;
    public void ScaleTo(int factor)
    {
        zoom=factor;Width=Source.Width*zoom;Height=Source.Height*zoom;InvalidateVisual();
    }
    internal UldSlice? Hit(Point p)=>Slices.FirstOrDefault(s=>p.X>=s.X*zoom&&p.X<(s.X+s.W)*zoom&&p.Y>=s.Y*zoom&&p.Y<(s.Y+s.H)*zoom);
    public UldCanvas(Pixels source,UldSlice[] parts,Action<UldSlice?> report,Action<UldSlice,bool> open)
    {
        Source=source;bitmap=source.Bitmap();Slices=parts.Where(s=>s.Fits(source)).ToArray();
        HorizontalAlignment=HorizontalAlignment.Left;VerticalAlignment=VerticalAlignment.Top;
        RenderOptions.SetBitmapInterpolationMode(this,Avalonia.Media.Imaging.BitmapInterpolationMode.None);
        ScaleTo(1);
        void Hover(UldSlice? part)
        {
            if(part==hover)return;
            hover=part;report(part);InvalidateVisual();
        }
        PointerMoved+=(_,e)=>Hover(Hit(e.GetPosition(this)));
        PointerExited+=(_,_)=>Hover(null);
        DoubleTapped+=(_,e)=>{if(Hit(e.GetPosition(this)) is {} part){open(part,false);e.Handled=true;}};
        RightTapped+=(_,e)=>{
            if(Hit(e.GetPosition(this)) is not {} part)return;
            var save=new MenuItem{Header="Export slice as PNG…"};
            var details=new MenuItem{Header="Details   ·   "+part};
            save.Click+=(_,_)=>open(part,true);
            details.Click+=(_,_)=>open(part,false);
            new ContextMenu{ItemsSource=new[]{save,details}}.Open(this);e.Handled=true;
        };
    }
    public override void Render(DrawingContext context)
    {
        context.DrawImage(bitmap,new Rect(Bounds.Size));
        Rect Box(UldSlice s)=>new(s.X*zoom,s.Y*zoom,s.W*zoom,s.H*zoom);
        foreach(var part in Slices)context.DrawRectangle(null,line,Box(part));
        if(hover is not {} current)return;
        var box=Box(current);
        using(context.PushClip(box))
            for(int i=0;i<glow.Length&&i*2<Math.Min(box.Width,box.Height);i++)
                context.DrawRectangle(null,glow[i],box.Deflate(i+.5));
    }
    public void Dispose()=>bitmap.Dispose();
}

sealed class UldAtlas:UserControl,IDisposable
{
    readonly ScrollViewer viewer=new(){HorizontalScrollBarVisibility=ScrollBarVisibility.Auto,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,Background=CanvasBg};
    readonly TextBlock info=Label("",12,Muted);
    readonly ComboBox zoom=Choice(new[]{"1×","2×","4×","8×"});
    readonly Shell shell;
    CancellationTokenSource? request;
    UldCanvas? canvas;
    bool disposed;
    public UldAtlas(Shell owner,UldPage[] pages)
    {
        shell=owner;
        var page=Choice(pages);
        Content=V("Auto,*,Auto",H("*,Auto",page,zoom),viewer,info);
        page.SelectionChanged+=(_,_)=>{if(page.SelectedItem is UldPage p)Load(p);};
        zoom.SelectionChanged+=(_,_)=>canvas?.ScaleTo(1<<zoom.SelectedIndex);
        Load(pages[0]);
    }
    void Clear()
    {
        request?.Cancel();request?.Dispose();request=null;
        viewer.Content=null;canvas?.Dispose();canvas=null;
    }
    public void Dispose(){disposed=true;Clear();}
    async void Load(UldPage page)
    {
        if(disposed)return;
        Clear();info.Text="Loading "+page.Path;
        request=new();var ct=request.Token;
        var packs=shell.Data.Packs;
        try
        {
            var (pixels,path,scale,parts)=await Task.Run(()=>page.LoadTexture(packs,ct),ct);
            if(ct.IsCancellationRequested)return;
            string hint="Double-click to enlarge   ·   Right-click for PNG or details";
            canvas=new(pixels,parts,s=>info.Text=s?.ToString()??hint,(s,save)=>Open(path,page.Id,scale,s,s.Crop(pixels),save));
            canvas.ScaleTo(1<<zoom.SelectedIndex);
            viewer.Content=canvas;viewer.Offset=default;
            if(canvas.Slices.Length!=parts.Length)hint+=$"   ·   {parts.Length-canvas.Slices.Length} outside texture";
            info.Text=hint;
        }
        catch(Exception e){if(!ct.IsCancellationRequested)info.Text=e.Message;}
    }
    void Open(string path,uint texture,int scale,UldSlice s,Pixels crop,bool save)
    {
        void Export()=>shell.Run(async()=>{
            if(await shell.Save($"{Path.GetFileNameWithoutExtension(path)}_{s.Group}_{s.Index}.png") is not {} target)return;
            await Task.Run(()=>Pictures.SavePng(crop,target));
            shell.Status("Saved "+target);
        });
        if(save){Export();return;}
        var bitmap=crop.Bitmap();
        var preview=new Image{Source=bitmap,Stretch=Stretch.Uniform};
        RenderOptions.SetBitmapInterpolationMode(preview,Avalonia.Media.Imaging.BitmapInterpolationMode.None);
        var window=new Window{Title="Godbert  /  "+s,Width=540,Height=480,Background=CanvasBg,
            Content=Card(V("*,Auto,Auto,Auto",preview,Label($"Texture #{texture}   {path}   ({scale}×)"),
                Label($"{s} px    ·    ULD ({s.X/scale}, {s.Y/scale}) {s.W/scale} × {s.H/scale}"),Btn("Export PNG…",Export,true)))};
        window.Closed+=(_,_)=>bitmap.Dispose();
        window.Show(shell);
    }
}
