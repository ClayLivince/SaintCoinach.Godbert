using SaintCoinach.Schema.GameData;
using SaintCoinach.Schema.Layout;
using SaintCoinach.Schema.Migration;

namespace Godbert;

static partial class VersionStore
{
    internal static SheetLayout Layout(Session session,string name)
    {
        var h=session.Excel.GetHeader(name);
        return new SheetLayout(name,h.Variant==2,h.Columns.Select(c=>
            new ExcelColumn(c.Index,(ColumnType)c.Type,checked((ushort)c.Offset))).ToArray())
            {FixedRowSize=checked((ushort)h.FixedSizeDataLength)};
    }
    internal static byte[] EncodeLayout(SheetLayout layout)
    {
        using var stream=new MemoryStream();
        using var writer=new BinaryWriter(stream);
        writer.Write(layout.IsSubrow);writer.Write(layout.FixedRowSize.GetValueOrDefault());
        foreach(var col in layout.Columns){writer.Write((ushort)col.Type);writer.Write((ushort)col.Offset);}
        return stream.ToArray();
    }
    internal static SheetLayout DecodeLayout(string name,byte[] bytes)
    {
        if(bytes.Length<3||bytes.Length%4!=3||bytes.Length>262143)throw new InvalidDataException("Invalid EXH layout");
        using var reader=new BinaryReader(new MemoryStream(bytes));
        bool sub=reader.ReadBoolean();var size=reader.ReadUInt16();
        return new SheetLayout(name,sub,Enumerable.Range(0,bytes.Length/4)
            .Select(i=>new ExcelColumn(i,(ColumnType)reader.ReadUInt16(),reader.ReadUInt16())).ToArray()){FixedRowSize=size};
    }
    internal static SheetLayout? ReadLayout(Snapshot baseline,string name)
    {
        using var db=Open(baseline.File);
        using var exists=Sql(db,"SELECT 1 FROM sqlite_master WHERE type='table' AND name='exh_layouts'");
        if(exists.ExecuteScalar()==null)return null;
        using var cmd=Sql(db,"SELECT layout FROM exh_layouts WHERE name=$p0",name);
        return cmd.ExecuteScalar() is byte[] bytes?DecodeLayout(name,bytes):null;
    }
}

sealed partial class TablesPage
{
    static readonly IBrush Added=ColorOf("#2446CA85"),NewField=ColorOf("#47FFDB62"),BrokenField=ColorOf("#59FF7979");
    enum Change { Added, Incompatible }
    Dictionary<int,Change> changes=new();
    readonly Dictionary<string,Dictionary<string,SheetLayout>> legacy=new();
    SheetLayout? PreviousLayout(Snapshot baseline,string name,string[] clients,CancellationToken token)
    {
        if(VersionStore.ReadLayout(baseline,name) is {} layout)return layout;
        if(baseline.Shared||!Enum.TryParse<Language>(baseline.Info.Language,out var language))return null;
        lock(legacy)
        {
            if(legacy.TryGetValue(baseline.Info.Stamp,out var found))return found.GetValueOrDefault(name);
            var result=new Dictionary<string,SheetLayout>();
            foreach(var path in clients.Where(p=>string.Equals(Path.GetFileName(Path.TrimEndingDirectorySeparator(p)),baseline.Info.Client,StringComparison.OrdinalIgnoreCase)))
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    using var client=new Session(path,"",language);
                    if(VersionStore.Stamp(client)!=baseline.Info.Stamp)continue;
                    foreach(var key in client.Excel.InstalledSheets){
                        token.ThrowIfCancellationRequested();
                        try{result[key]=VersionStore.Layout(client,key);}
                        catch(Exception ex) when(ex is not (OperationCanceledException or OutOfMemoryException)){Settings.Log(ex.Message);}
                    }
                    break;
                }
                catch(Exception ex) when(ex is not (OperationCanceledException or OutOfMemoryException)){Settings.Log(ex.Message);}
            }
            legacy[baseline.Info.Stamp]=result;
            return result.GetValueOrDefault(name);
        }
    }

    Dictionary<int,Change> CompareColumns(Snapshot baseline,Sheet model,string[] clients,CancellationToken token)
    {
        var result=new Dictionary<int,Change>();
        try{
            var old=PreviousLayout(baseline,model.Name,clients,token);
            if(old==null)return result;
            var now=VersionStore.Layout(S,model.Name);
            if(old.Fingerprint==now.Fingerprint||old.IsSubrow!=now.IsSubrow)return result;
            var map=ColumnAligner.Align(old,now).OldOf(now.Columns.Count);
            for(int i=0;i<map.Length;){
                if(map[i]>=0){
                    if(old.Columns[map[i]].Type!=now.Columns[i].Type)result[i]=Change.Incompatible;
                    i++;continue;
                }
                // Equal gaps between two aligned fields are replacements, not insertions.
                int first=i;
                while(i<map.Length&&map[i]<0)i++;
                int from=first==0?0:map[first-1]+1;
                int end=i==map.Length?old.Columns.Count:map[i];
                for(int j=first;j<i;j++){
                    if(end-from!=i-first)result[j]=Change.Added;
                    else if(old.Columns[from+j-first].Type!=now.Columns[j].Type)result[j]=Change.Incompatible;
                }
            }
        }
        catch(Exception ex) when(ex is not (OperationCanceledException or OutOfMemoryException)){Settings.Log(ex.Message);}
        return result;
    }

    internal int[] AddedColumns=>changes.Where(p=>p.Value==Change.Added).Select(p=>p.Key).ToArray();
    bool NewRow(GridRow row)=>oldRows!=null&&!oldRows.Contains(row.Key.ToString());
    IBrush Tint(Field? field)=>field!=null&&changes.TryGetValue(field.Column,out var change)?
        change==Change.Added?NewField:BrokenField:Brushes.Transparent;

    HashSet<int>? chosen;
    readonly Button choose=new();

    async Task ChooseColumns()
    {
        if(sheet is not {} model)return;
        var picked=chosen==null?model.Fields.Select(f=>f.Column).ToHashSet():new HashSet<int>(chosen);
        var dialog=new Window{Title=model.Name+"  /  Columns",Background=CanvasBg,Width=510,Height=620,
            MinHeight=300,MinWidth=350,WindowStartupLocation=WindowStartupLocation.CenterOwner};
        var find=Input("Find column");
        var box=new ListBox();
        var total=Label("",13,Muted);
        var apply=Btn("Apply",()=>dialog.Close(true),true);
        void Count(){total.Text=$"{picked.Count} / {model.Fields.Length}";apply.IsEnabled=picked.Count>0;}
        box.ItemTemplate=new Avalonia.Controls.Templates.FuncDataTemplate<Field>((f,_)=>{
            if(f==null)return null;
            var check=new CheckBox{Content=f.Name,IsChecked=picked.Contains(f.Column),HorizontalAlignment=HorizontalAlignment.Stretch};
            check.IsCheckedChanged+=(_,_)=>{if(check.IsChecked==true)picked.Add(f.Column);else picked.Remove(f.Column);Count();};
            return check;
        });
        Field[] matches=[];
        void Refresh(){
            matches=model.Fields.Where(f=>f.Name.Contains(find.Text?.Trim()??"",StringComparison.OrdinalIgnoreCase)).ToArray();
            box.ItemsSource=null;box.ItemsSource=matches;Count();
        }
        void Mark(bool add){
            foreach(var f in matches)if(add)picked.Add(f.Column);else picked.Remove(f.Column);
            Refresh();
        }
        find.TextChanged+=(_,_)=>Refresh();Refresh();
        dialog.Content=Card(V("Auto,Auto,*,Auto",find,Row(Btn("Select visible",()=>Mark(true)),Btn("Clear visible",()=>Mark(false)),total),
            box,Row(apply,Btn("Cancel",()=>dialog.Close(false)))));
        if(await dialog.ShowDialog<bool>(W)&&sheet==model)await ApplyColumns(model,picked);
    }
    async Task ApplyColumns(Sheet model,HashSet<int> picked)
    {
        var position=CaptureView();
        chosen=picked.Count==model.Fields.Length?null:picked;
        SaveLayout();
        if(string.IsNullOrWhiteSpace(position.Query)){
            filtered=VisibleFields(model);
            rows=Restrict(model.Name,model.Keys);
            await Show(-1,position with{Area=null,Value="",Current=0});
        }else await Search();
    }
}
