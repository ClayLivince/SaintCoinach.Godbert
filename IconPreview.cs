using Avalonia.Input.Platform;
using SaintCoinach.Imaging;
using Avalonia.Interactivity;

namespace Godbert;

abstract partial class Page
{
    protected async Task ShowIcon(int id,bool hq=false,int[]? context=null,Language? language=null,Action<int>? selected=null)
    {
        var ids=context??[id];
        int index=Array.IndexOf(ids,id);
        if(index<0)return;
        var hr=new CheckBox{Content="Hr1",IsChecked=W.Pref.DataIconHighRes};
        using var viewport=new PictureViewport(limitInitial:true);
        var note=Label("",12,Muted);
        var counter=Label("",13);
        var zoom=new Slider{Minimum=.1,Maximum=1600,Value=100};
        var percent=Label("100%",12,Muted);
        var dialog=new Window{Title="Icon "+id,Width=W.Pref.IconWindowWidth,Height=W.Pref.IconWindowHeight,MinWidth=490,MinHeight=350,
            Background=CanvasBg,WindowStartupLocation=WindowStartupLocation.CenterOwner};
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(Lifetime.Token);
        int request=0;
        var lang=language??S.Lang;
        Pixels? displayed=null;
        bool updating=false;
        viewport.ZoomChanged+=value=>{
            updating=true;
            zoom.Value=value*100;
            percent.Text=$"{value*100:0.#}%";
            updating=false;
        };
        zoom.ValueChanged+=(_,_)=>{if(!updating)viewport.Scale(zoom.Value/100/viewport.Zoom);};
        var screen=W.Screens.ScreenFromVisual(W);
        if(screen!=null){
            dialog.Width=Math.Min(dialog.Width,screen.WorkingArea.Width/screen.Scaling-32);
            dialog.Height=Math.Min(dialog.Height,screen.WorkingArea.Height/screen.Scaling-80);
        }
        dialog.SizeChanged+=(_,e)=>{
            if(dialog.WindowState!=WindowState.Normal||e.NewSize.Width<dialog.MinWidth||e.NewSize.Height<dialog.MinHeight)return;
            W.Pref.IconWindowWidth=e.NewSize.Width;
            W.Pref.IconWindowHeight=e.NewSize.Height;
        };
        var copy=Btn("Copy image",()=>Run(CopyImage));
        async Task CopyImage(){
            if(displayed is not {} pixels||dialog.Clipboard is not {} clipboard)return;
            await clipboard.SetBitmapAsync(pixels.Bitmap());
            if(OperatingSystem.IsWindows())await clipboard.FlushAsync();
            if(displayed==pixels)note.Text="Copied   "+pixels.Info.Split("    ")[0];
        }
        var prev=new Button();var next=new Button();
        var export=Btn("Export PNG",()=>Run(Export));
        Glyph.Set(prev,"\uF053","Previous icon");
        Glyph.Set(next,"\uF054","Next icon");
        prev.Click+=(_,_)=>Move(-1);next.Click+=(_,_)=>Move(1);
        var nav=Row(prev,next);nav.IsVisible=ids.Length>1;
        dialog.Content=Card(V("Auto,*,Auto,Auto",H("Auto,*,Auto",nav,counter,Row(hr,export,copy)),viewport,
            H("*,50",zoom,percent),note));
        void Move(int step){
            if(index+step<0||index+step>=ids.Length)return;
            index+=step;id=ids[index];selected?.Invoke(id);Run(Refresh);
        }
        dialog.AddHandler(InputElement.KeyDownEvent,(_,e)=>{
            if(e.Key==Key.Escape){dialog.Close();e.Handled=true;return;}
            if(e.Key is not (Key.Left or Key.Right))return;
            Move(e.Key==Key.Left?-1:1);e.Handled=true;
        },RoutingStrategies.Tunnel,true);
        async Task Export(){
            if(displayed is not {} pixels)return;
            int current=id;
            var file=await dialog.StorageProvider.SaveFilePickerAsync(new(){SuggestedFileName=$"{current:D6}.png",ShowOverwritePrompt=true});
            if(file?.TryGetLocalPath() is not string path)return;
            var ct=stop.Token;
            await Task.Run(()=>Pictures.SavePng(pixels,path),ct);
        }
        async Task Refresh(){
            int ticket=++request,current=id;
            bool high=hr.IsChecked==true;
            dialog.Title="Icon "+current;
            prev.IsEnabled=index>0;next.IsEnabled=index<ids.Length-1;
            counter.Text=ids.Length>1?$"{current:D6}   {index+1:N0} / {ids.Length:N0}":$"{current:D6}";
            viewport.Dispose();displayed=null;copy.IsEnabled=export.IsEnabled=false;note.Text="Loading…";
            var ct=stop.Token;
            try{
                var pixels=await Task.Run(()=>IconHelper.LoadIcon(S.Packs,lang,current,high,hq,0,ct),ct);
                if(ct.IsCancellationRequested||ticket!=request)return;
                viewport.Show(pixels);displayed=pixels;copy.IsEnabled=export.IsEnabled=true;
                note.Text=pixels.Info.Split("    ")[0];
                ToolTip.SetTip(note,pixels.Info);
            }
            catch(Exception e) when(e is not OutOfMemoryException){if(!ct.IsCancellationRequested&&ticket==request)note.Text=Error(e);}
        }
        hr.IsCheckedChanged+=(_,_)=>{W.Pref.DataIconHighRes=hr.IsChecked==true;W.Pref.Save();Run(Refresh);};
        Run(Refresh);
        try{await dialog.ShowDialog(W);}
        finally{stop.Cancel();W.Pref.Save();}
    }
}
