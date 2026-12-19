using Avalonia.OpenGL;
using Avalonia.OpenGL.Controls;
using Avalonia.Platform;
using Avalonia.Media.Imaging;
namespace Godbert;

sealed partial class GpuView
{
    sealed class GlView(GpuView owner):OpenGlControlBase
    {
        protected override void OnOpenGlInit(GlInterface gl)=>owner.OnOpenGlInit(gl);
        protected override void OnOpenGlDeinit(GlInterface gl)=>owner.OnOpenGlDeinit(gl);
        protected override void OnOpenGlLost()=>owner.OnOpenGlLost();
        protected override void OnOpenGlRender(GlInterface gl,int fb)=>owner.OnOpenGlRender(gl,fb);
    }
    GlView? glView;
    DirectRenderer? dx;
    WriteableBitmap? bitmap;
    readonly Image output=new(){Stretch=Avalonia.Media.Stretch.Fill};
    bool queued;
    internal int MaterialDraws=>dx?.MaterialDraws??0;
    internal int NativeHairPasses=>dx?.HairPasses??0;
    internal int NativeCopies=>dx?.CopyPasses??0;
    internal string? DirectError;
    internal string Backend {get;private set;}="";
    public GpuView(bool forceGl=false)
    {
        if(!forceGl&&OperatingSystem.IsWindows())Children.Add(output);
        else UseGl();
        Loaded+=(_,_)=>RequestNextFrameRendering();
        SizeChanged+=(_,_)=>RequestNextFrameRendering();
        DetachedFromVisualTree+=(_,_)=>{
            dx?.Dispose();dx=null;output.Source=null;bitmap?.Dispose();bitmap=null;
            capture?.TrySetCanceled();capture=null;
        };
    }
    void UseGl()
    {
        Backend="OpenGL";
        Children.Clear();Children.Add(glView=new GlView(this));
    }
    public void RequestNextFrameRendering()
    {
        if(glView!=null){glView.RequestNextFrameRendering();return;}
        if(queued)return;
        queued=true;
        Dispatcher.UIThread.Post(RenderDirect,DispatcherPriority.Render);
    }
    unsafe void RenderDirect()
    {
        queued=false;
        if(TopLevel.GetTopLevel(this) is not {} top||Bounds.Width<=0||Bounds.Height<=0)return;
        try
        {
            if(dx==null)
            {
                dx=new DirectRenderer();dx.Init();DepthBits=32;
                Backend="Direct3D 11";Ready?.Invoke(Backend);
            }
            var size=PixelSize.FromSize(Bounds.Size,top.RenderScaling);
            if(bitmap?.PixelSize!=size)
            {
                output.Source=null;bitmap?.Dispose();
                bitmap=new WriteableBitmap(size,new Vector(96,96),PixelFormat.Bgra8888,AlphaFormat.Opaque);
                output.Source=bitmap;
            }
            using(var target=bitmap.Lock())
            {
                dx.Render(this,target,dirty);
                dirty=false;
                if(capture!=null&&Model!=null)
                {
                    var data=new byte[checked(size.Width*size.Height*4)];
                    for(int y=0;y<size.Height;y++)
                        System.Runtime.InteropServices.Marshal.Copy(target.Address+y*target.RowBytes,data,y*size.Width*4,size.Width*4);
                    capture.TrySetResult(new(size.Width,size.Height,data));capture=null;
                }
            }
            output.InvalidateVisual();
        }
        catch(Exception e)
        {
            DirectError=e.ToString();Settings.Log("Direct3D 11 fallback: "+e);
            dx?.Dispose();dx=null;output.Source=null;bitmap?.Dispose();bitmap=null;
            UseGl();RequestNextFrameRendering();
        }
    }
}
