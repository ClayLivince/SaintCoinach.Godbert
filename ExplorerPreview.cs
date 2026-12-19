using System.Text;
using SaintCoinach.Sound;

namespace Godbert;

sealed partial class ExplorerPage
{
    readonly AudioPreview player=new();
    CancellationTokenSource audio=new();
    ScdFile? sound;
    Button? playing;
    UldAtlas? atlas;
    ModelViewport? model;
    PicturePane? picture;
    PlaybackPanel? motion;
    CancellationTokenSource? preview;
    internal void StopAudio()
    {
        audio.Cancel();player.Dispose();
        if(playing!=null)playing.Content="Play";
        playing=null;
    }
    void ClearPreview()
    {
        preview?.Cancel();preview?.Dispose();preview=null;
        StopAudio();sound=null;
        atlas?.Dispose();atlas=null;
        model?.Dispose();model=null;
        motion?.Dispose();motion=null;
        picture?.Dispose();picture=null;
        display.Content=null;
    }
    async Task Listen(ScdFile source,int index,Button button)
    {
        bool stop=playing==button;
        StopAudio();
        if(stop||source!=sound)return;
        audio.Dispose();
        audio=CancellationTokenSource.CreateLinkedTokenSource(Lifetime.Token);
        var token=audio.Token;
        playing=button;button.Content="Stop";
        try
        {
            var path=await Task.Run(()=>AudioPreview.Decode(source.Entries[index].GetDecoded(),token),token);
            if(token.IsCancellationRequested){File.Delete(path);return;}
            string duration=player.Open(path);
            player.Play();W.Status($"Track {index}   ·   {duration}");
            if(TimeSpan.TryParseExact(duration,@"mm\:ss",null,out var length))
            {
                await Task.Delay(length+TimeSpan.FromSeconds(1),token);
                if(!token.IsCancellationRequested)StopAudio();
            }
        }
        catch { if(!token.IsCancellationRequested)StopAudio();throw; }
    }
    Control AudioTracks(ScdFile source)
    {
        sound=source;
        var rows=Col();
        foreach(var (i,head) in source.EntryHeaders.Index())
        {
            var play=Btn("Play",()=>{},true);
            play.IsEnabled=source.Entries[i]!=null;
            play.Click+=(_,_)=>Run(()=>Listen(source,i,play));
            var detail=new Expander{
                Header=$"Track {i}    ·    {head.Codec}    ·    {head.Frequency:N0} Hz    ·    {head.ChannelCount} ch",
                HorizontalAlignment=HorizontalAlignment.Stretch,
                Content=Col(Label($"Data   {head.DataSize:N0} bytes     ·     Offset   {head.SamplesOffset:N0}"),
                    Label($"Loop   {head.LoopStartSample:N0} – {head.LoopEndSample:N0} samples"),
                    Label($"Auxiliary chunks   {head.AuxChunkCount}"))};
            rows.Children.Add(H("Auto,*",play,detail));
        }
        return V("Auto,*",H("*,Auto",Label(source.Entries.Length==1?"1 track":$"{source.Entries.Length} tracks",13,Muted),Btn("Export audio",()=>Run(ConvertFile))),new ScrollViewer{Content=rows});
    }

    Control HexView(SC.File file,CancellationToken ct)
    {
        const int size=4096;
        long offset=0,length=0;
        int serial=0;
        var data=Output();
        data.TextWrapping=TextWrapping.NoWrap;
        data.FontSize=12;
        ScrollViewer.SetHorizontalScrollBarVisibility(data,Avalonia.Controls.Primitives.ScrollBarVisibility.Auto);
        var position=Input("Hex offset","00000000");
        var label=Label("",12,Muted);
        var text=new CheckBox{Content="UTF-8"};
        byte[]? buffer=null;
        bool initialized=false;
        var previous=new Button{Content="‹"};
        var next=new Button{Content="›"};
        previous.Click+=(_,_)=>Read(offset-size);
        next.Click+=(_,_)=>Read(offset+size);
        void Read(long start)
        {
            if(ct.IsCancellationRequested)return;
            var id=++serial;
            previous.IsEnabled=next.IsEnabled=false;
            Run(async()=>{
                try
                {
                    var block=await Task.Run(()=>{
                        long total;
                        if(file is SC.FileDefault raw)total=raw.UncompressedLength;
                        else {buffer??=AssetData.Extract(file);total=buffer.LongLength;}
                        var first=Math.Clamp(start,0,Math.Max(0,total-1))/size*size;
                        byte[] bytes=file is SC.FileDefault binary?binary.ReadRange(first,size):
                            buffer!.AsSpan((int)first,(int)Math.Min(size,total-first)).ToArray();
                        return (bytes,first,total);
                    },ct);
                    if(ct.IsCancellationRequested||serial!=id)return;
                    offset=block.first;length=block.total;
                    data.Text=text.IsChecked==true?Encoding.UTF8.GetString(block.bytes):Asset.Hex(block.bytes,offset:offset);
                    data.CaretIndex=0;
                    position.Text=offset.ToString("X8");
                    label.Text=$"{length:N0} bytes";
                    previous.IsEnabled=offset>0;next.IsEnabled=offset+size<length;
                }
                catch(Exception ex) when(!ct.IsCancellationRequested){data.Text=Error(ex);}
            });
        }
        Enter(position,()=>{
            if(long.TryParse(position.Text,System.Globalization.NumberStyles.HexNumber,null,out var address))Read(address);
        });
        text.IsCheckedChanged+=(_,_)=>Read(offset);
        data.Loaded+=(_,_)=>{if(!initialized){initialized=true;Read(0);}};
        return V("Auto,*",H("Auto,100,Auto,*,Auto",previous,position,next,label,text),data);
    }
    async Task Preview()
    {
        ClearPreview();
        if(picked is not {} item){info.Text="";return;}
        info.Text=Path.GetFileName(item.Path);
        ToolTip.SetTip(info,item.Path);
        preview=CancellationTokenSource.CreateLinkedTokenSource(Lifetime.Token);
        var ct=preview.Token;
        var tabs=new TabControl();
        var entries=new List<TabItem>();
        void Add(string name,Control content)=>entries.Add(new TabItem{Header=name,Content=content});
        var meta=Output();
        meta.Text=item.Path+"\n\nDAT   "+item.Dat+"\nOffset   0x"+item.Offset.ToString("X")+"\nFile key   "+item.Key.ToString("X8");
        display.Content=Label("Loading…",13,Muted);
        await gate.WaitAsync(ct);
        try
        {
            var file=await Task.Run(item.Open,ct);
            ct.ThrowIfCancellationRequested();
            var ext=Path.GetExtension(item.Path).ToLowerInvariant();
            var header=file.CommonHeader;
            meta.Text+=$"\nPack   {file.Pack.Id.TypeKey:x2}{file.Pack.Id.ExpansionKey:x2}{file.Pack.Id.Number:x2}\nSqPack type   {header.FileType}\nAllocated   {header.Length:N0} bytes\nHeader   {header.GetBuffer().Length:N0} bytes";
            if(file is SC.FileDefault binary)meta.Text+=$"\nDecoded   {binary.UncompressedLength:N0} bytes";
            if(item.Folder!=null)meta.Text+=$"\nFolder hash   {item.Folder:X8}";
            if(!item.Path.StartsWith('~'))meta.Text+=$"\nPath hash   {SC.Hash.Compute(item.Path):X8}";
            string format=ext.Length>1?ext[1..].ToUpperInvariant():header.FileType.ToString();
            AssetNode[]? nodes=null;
            try
            {
                if(file is SaintCoinach.Graphics.ModelFile mdl)
                {
                    format="MDL";
                    model=new ModelViewport(W);
                    Add("3D",model.View);
                    var scene=await Task.Run(()=>Scene.FromModel(mdl,ct),ct);
                    ct.ThrowIfCancellationRequested();
                    await model.Show(scene,false,ct);
                    meta.Text+="\n"+scene.Summary;
                    nodes=await Task.Run(()=>AssetInspector.Model(mdl.GetModelDefinition()),ct);
                }
                else if(await Task.Run(()=>TextureDecoder.Open(file,item.Path),ct) is {} texture)
                {
                    var pic=await Task.Run(()=>TextureDecoder.Decode(texture,1536,ct),ct);
                    ct.ThrowIfCancellationRequested();
                    format=$"Texture   {texture.Format}   {texture.Width} × {texture.Height}";
                    picture=new PicturePane();
                    picture.Show(pic);
                    Add("Image",V("*,Auto",picture.View,Row(Btn("Save PNG",()=>Run(ConvertFile)),Btn("DDS",()=>Run(Dds)))));
                }
                else
                {
                    var kind=file is SC.FileDefault raw?await Task.Run(()=>AssetData.Identify(raw.ReadPrefix(16)),ct):AssetKind.Other;
                    if(kind!=AssetKind.Other)format=kind.ToString().ToUpperInvariant();
                    if(kind==AssetKind.Scd || ext==".scd")
                    {
                        if(header.Length>128L<<20)throw new IOException("Large SCD. Use Extract.");
                        var scd=await Task.Run(()=>new ScdFile(file),ct);
                        ct.ThrowIfCancellationRequested();
                        Add("Audio",AudioTracks(scd));meta.Text+=$"\nTracks   {scd.Entries.Length}";
                    }
                    else if(ext==".exh")
                    {
                        var description=await Task.Run(()=>Asset.HeaderPreview(file,item.Path),ct);
                        var body=Output();body.Text=description;
                        Add("Columns",body);
                    }
                    else if(header.Length<=48L<<20)
                    {
                        var bytes=await Task.Run(()=>Asset.Data(file),ct);
                        ct.ThrowIfCancellationRequested();
                        if(kind==AssetKind.Other)kind=AssetData.Identify(bytes);
                        if(kind==AssetKind.Avfx || kind==AssetKind.Pap && PapFile.CanPlay(bytes))
                        {
                            motion=new PlaybackPanel(S.Packs,bytes,()=>null,path:item.Path,inline:true);
                            Add("3D",motion);
                        }
                        if(kind==AssetKind.Uld)
                        {
                            var pages=await Task.Run(()=>UldPage.Read(bytes),ct);
                            ct.ThrowIfCancellationRequested();
                            if(pages.Length>0){atlas=new UldAtlas(W,pages);Add("Atlas",atlas);}
                        }
                        if(ext is ".txt" or ".xml" or ".json" or ".exl" or ".csv")
                        {
                            var text=Output();text.Text=Encoding.UTF8.GetString(bytes,0,Math.Min(bytes.Length,128*1024));
                            Add("Text",text);
                        }
                        nodes=await Task.Run(()=>AssetInspector.Inspect(item.Path,bytes,ct),ct);
                    }
                }
            }
            catch(Exception ex) when(ex is not (OperationCanceledException or OutOfMemoryException))
            {
                ct.ThrowIfCancellationRequested();
                meta.Text+="\n\nPreview   "+Error(ex);
                if(model!=null){model.Dispose();model=null;entries.Clear();}
            }
            ct.ThrowIfCancellationRequested();
            meta.Text+="\nFormat   "+format;
            if(nodes is {Length:>0})
            {
                var tree=new Outline(row=>{
                    if(row.Link is not {} link)return;
                    if(item.Path.Contains('/')&&!item.Path.StartsWith('~')){references.Push(item.Path);nextReferences.Clear();W.UpdateArrows();}
                    filter.Text=link;OpenPath();
                });
                tree.Reset(nodes.Select(Part.FromNode));Add("Structure",tree);
            }
            Add("HEX",HexView(file,ct));
            Add("Meta",ext is ".exh" or ".exd"?V("Auto,*",Btn("Open sheet",OpenSheet),meta):meta);
            tabs.ItemsSource=entries;
            tabs.SelectedIndex=0;
            tabs.SelectionChanged+=(_,_)=>{if(tabs.SelectedItem is not TabItem {Header:"Audio"})StopAudio();};
            display.Content=tabs;
            W.Status(item.Path);
        }
        catch(Exception ex) when(!ct.IsCancellationRequested && ex is not OutOfMemoryException)
        {
            meta.Text+="\n\n"+Error(ex);
            display.Content=meta;
        }
        finally{gate.Release();}
    }
}
