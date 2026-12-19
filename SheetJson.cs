using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Encodings.Web;

namespace Godbert;

sealed partial class Sheet
{
    static readonly JsonSerializerOptions Pretty=new(){WriteIndented=true,Encoder=JavaScriptEncoder.UnsafeRelaxedJsonEscaping};
    SheetJson? json;
    JsonObject JsonRow(RowKey key,CancellationToken ct) =>
        (json ??= new SheetJson(Fields.Select(f => (f.Column, f.Name)))).Row(data, (key.Row,key.Sub), ct);
    public string Json(RowKey key,CancellationToken ct)=>JsonRow(key,ct).ToJsonString(Pretty);
    public void ExportJson(string file,RowKey? single,CancellationToken ct)
    {
        string temp=file+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            using(var stream=File.Create(temp))
            using(var writer=new Utf8JsonWriter(stream,new(){Indented=single.HasValue,Encoder=Pretty.Encoder}))
            {
                if(single is {} key)JsonRow(key,ct).WriteTo(writer);
                else
                {
                    writer.WriteStartArray();
                    foreach(var k in Keys){
                        ct.ThrowIfCancellationRequested();
                        JsonRow(k,ct).WriteTo(writer);
                        if(writer.BytesPending>=65536)writer.Flush();
                    }
                    writer.WriteEndArray();
                }
            }
            ct.ThrowIfCancellationRequested();
            File.Move(temp,file,true);
        }
        finally{File.Delete(temp);}
    }
}

sealed partial class TablesPage
{
    async Task RowJson(Sheet model,RowKey key,bool view)
    {
        var token=Lifetime.Token;
        var json=await Task.Run(()=>model.Json(key,token),token);
        token.ThrowIfCancellationRequested();
        if(!view){W.Copy(json);return;}
        using var doc=JsonDocument.Parse(json);
        var dialog=new Window{Title=$"{model.Name}  #{key}   /   JSON",Width=820,Height=680,MinHeight=300,MinWidth=380,
            Background=CanvasBg,WindowStartupLocation=WindowStartupLocation.CenterOwner};
        var content=JsonTree(doc.RootElement);
        dialog.Content=Card(V("Auto,*",Row(Btn("Copy JSON",()=>W.Copy(json)),Btn("Close",dialog.Close)),
            new ScrollViewer{Content=content,HorizontalScrollBarVisibility=Avalonia.Controls.Primitives.ScrollBarVisibility.Auto}));
        await dialog.ShowDialog(W);
    }

    static readonly JsonSerializerOptions KeyOptions=new(){Encoder=JavaScriptEncoder.UnsafeRelaxedJsonEscaping};
    internal static Control JsonTree(JsonElement node,string? name=null,int depth=0,bool comma=false)
    {
        TextBlock Text(string value,string color){
            var t=Label(value,14,ColorOf(color));
            t.FontFamily=new FontFamily("Consolas, monospace");t.TextTrimming=TextTrimming.None;
            return t;
        }
        var line=new StackPanel{Orientation=Orientation.Horizontal,MinHeight=24};
        void Key(){if(name!=null)line.Children.Add(Text(JsonSerializer.Serialize(name,KeyOptions)+": ","#93C5FD"));}
        var tail=comma?",":"";
        bool array=node.ValueKind==JsonValueKind.Array;
        if(!array&&node.ValueKind!=JsonValueKind.Object)
        {
            line.Margin=new(25,0,0,0);Key();
            line.Children.Add(Text(node.GetRawText(),node.ValueKind switch{
                JsonValueKind.String=>"#86E0C2", JsonValueKind.Number=>"#FBC783",_=>"#CE9AF7"}));
            if(comma)line.Children.Add(Text(",","#93A5B8"));
            return line;
        }
        var children=new StackPanel{Margin=new(20,0,0,0)};
        var marker=Text("","#B8C7D7");
        var close=Text((array?"]":"}")+tail,"#B8C7D7");close.Margin=new(25,0,0,0);
        bool expanded=depth<2,filled=false;
        var toggle=new Button();toggle.Click+=(_,_)=>{expanded=!expanded;Update();};
        toggle.Padding=new(3,0);toggle.Width=25;toggle.Height=23;toggle.Background=Brushes.Transparent;
        line.Children.Add(toggle);Key();line.Children.Add(marker);
        void Update(){
            toggle.Content=expanded?"▾":"▸";
            children.IsVisible=close.IsVisible=expanded;
            marker.Text=expanded?(array?"[":"{"):(array?"[ … ]":"{ … }")+tail;
            if(filled||!expanded)return;
            filled=true;
            var entries=array?node.EnumerateArray().Select(e=>((string?)null,e)).ToArray():
                node.EnumerateObject().Select(p=>((string?)p.Name,p.Value)).ToArray();
            for(int i=0;i<entries.Length;i++)
                children.Children.Add(JsonTree(entries[i].Item2,entries[i].Item1,depth+1,i+1<entries.Length));
        }
        Update();
        return new StackPanel{Children={line,children,close}};
    }

    async Task SaveJson(Sheet model,RowKey? key=null)
    {
        if(await W.Save(model.Name+(key==null?"":"-"+key)+".json") is not string file)return;
        var ct=Begin("Exporting JSON");
        await Task.Run(()=>model.ExportJson(file,key,ct),ct);
        W.Status("Saved "+file);
    }
    async Task SaveCsv(Sheet model)
    {
        if(await W.Save(model.Name+".csv") is not string file)return;
        var ct=Begin("Exporting CSV");
        bool physical=rawMode;
        await Task.Run(()=>model.Export(file,model.Keys,model.Fields,physical,ct),ct);
        W.Status("Saved "+file);
    }
    ContextMenu RowMenu(Sheet model,RowKey key)
    {
        MenuItem Item(string text,Func<Task> action){
            var option=new MenuItem{Header=text};
            option.Click+=(_,_)=>Run(action);
            return option;
        }
        return new ContextMenu{ItemsSource=new Control[]{
            Item("View as JSON",()=>RowJson(model,key,true)),Item("Copy row as JSON",()=>RowJson(model,key,false)),
            Item("Save row as JSON…",()=>SaveJson(model,key)),new Separator(),
            Item("Export all JSON…",()=>SaveJson(model)),Item("Export all CSV…",()=>SaveCsv(model))}};
    }
}
