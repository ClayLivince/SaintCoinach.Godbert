using Avalonia.Platform;
using SaintCoinach.Imaging;
using System.Runtime.InteropServices;

namespace Godbert;

static class Pictures
{
    public static unsafe Bitmap Bitmap(this Pixels pixels)
    {
        var (Width, Height, Bgra, _) = pixels;
        if (Width <= 0 || Height <= 0 || Bgra.LongLength < 4L * Width * Height) throw new InvalidDataException("Invalid pixels");
        fixed (byte* p = Bgra) return new Bitmap(PixelFormat.Bgra8888, AlphaFormat.Unpremul, (IntPtr)p,
            new PixelSize(Width, Height), new Vector(96, 96), Width * 4);
    }

    public static Pixels LoadIcon(Session s, int id, bool high, bool hq, int bound, CancellationToken ct) =>
        IconHelper.LoadIcon(s.Packs,s.Lang,id,high,hq,bound,ct);
    public static int[] Scan(Session s, CancellationToken ct) => IconHelper.Scan(s.Packs,s.Lang,ct);
    public static void SavePng(Pixels p, string path)
    {
        using var b = p.Bitmap();
        b.Save(path, new PngBitmapEncoderOptions());
    }
}

// At 100%, each source pixel occupies one physical display pixel.
sealed class PictureViewport : Canvas, IDisposable
{
    readonly Image image = new() { IsHitTestVisible=false };
    readonly bool limitInitial;
    Bitmap? bitmap;
    Vector pan;
    Point? drag;
    bool autoFit=true;
    public double Zoom { get; private set; }=1;
    public event Action<double>? ZoomChanged;

    public PictureViewport(bool limitInitial=false)
    {
        this.limitInitial=limitInitial;
        Background=Brushes.Transparent;
        ClipToBounds=true;
        Cursor=new Cursor(StandardCursorType.Hand);
        Children.Add(image);
        SizeChanged+=(_,_)=>ArrangeImage();
        PointerPressed+=(_,e)=>{
            if(bitmap==null||!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)return;
            drag=e.GetPosition(this);
            e.Pointer.Capture(this);
        };
        PointerMoved+=(_,e)=>{
            if(drag is not Point start)return;
            var now=e.GetPosition(this);
            pan+=now-start;
            drag=now;
            ArrangeImage();
            e.Handled=true;
        };
        PointerReleased+=(_,e)=>{if(drag!=null){drag=null;e.Pointer.Capture(null);}};
        PointerCaptureLost+=(_,_)=>drag=null;
        PointerWheelChanged+=(_,e)=>{
            if(bitmap==null||e.Delta.Y==0)return;
            Scale(Math.Pow(1.25,e.Delta.Y),e.GetPosition(this));
            e.Handled=true;
        };
    }

    public void Show(Pixels pixels)
    {
        var next=pixels.Bitmap();
        image.Source=next;
        bitmap?.Dispose();
        bitmap=next;
        Reset();
    }
    public void Reset(bool actual=false)
    {
        pan=default;
        autoFit=!actual;
        Zoom=1;
        ArrangeImage();
    }
    public void Scale(double factor,Point? anchor=null)
    {
        if(bitmap==null)return;
        autoFit=false;
        var value=Math.Clamp(Zoom*factor,.001,16);
        var offset=anchor is Point p?p-new Point(Bounds.Width/2,Bounds.Height/2):default;
        pan=offset+(pan-offset)*(value/Zoom);
        Zoom=value;
        ArrangeImage();
    }
    void ArrangeImage()
    {
        if(bitmap==null||Bounds.Width<=0||Bounds.Height<=0)return;
        var dpi=TopLevel.GetTopLevel(this)?.RenderScaling??1;
        double w=Bounds.Width,h=Bounds.Height;
        var size=bitmap.PixelSize;
        if(autoFit){
            Zoom=Math.Min(w/size.Width,h/size.Height)*dpi;
            if(limitInitial)Zoom=Math.Min(1,Zoom);
        }
        image.Width=size.Width*Zoom/dpi;
        image.Height=size.Height*Zoom/dpi;
        double x=(w+image.Width)/2-Math.Min(24,image.Width/2);
        double y=(h+image.Height)/2-Math.Min(24,image.Height/2);
        pan=new(Math.Clamp(pan.X,-x,x),Math.Clamp(pan.Y,-y,y));
        SetLeft(image,(w-image.Width)/2+pan.X);
        SetTop(image,(h-image.Height)/2+pan.Y);
        ZoomChanged?.Invoke(Zoom);
    }
    public void Dispose()
    {
        drag=null;
        image.Source=null;
        bitmap?.Dispose();
        bitmap=null;
    }
}

sealed class PicturePane : IDisposable
{
    readonly TextBlock info = Label("", 12, Muted);
    public Control View { get; }
    internal PictureViewport ImageFrame { get; }=new();
    public PicturePane()
    {
        var frame=ImageFrame;
        View=V("*,Auto,Auto",frame,info,Row(Btn("-",()=>frame.Scale(.8)),Btn("Fit",()=>frame.Reset()),
            Btn("1:1",()=>frame.Reset(true)),Btn("+",()=>frame.Scale(1.25))));
    }
    public void Show(Pixels p)
    {
        ImageFrame.Show(p);
        info.Text=p.Info;
        ToolTip.SetTip(info,p.Info);
    }
    public void Dispose(){ImageFrame.Dispose();info.Text="";}
}
