using System.Text;
using Avalonia.Controls.Templates;
using ParentRow = SaintCoinach.Ex.Variant2.DataRow;

namespace Godbert;

readonly record struct RowKey(int Row, int? Sub)
{
    public override string ToString() => Sub == null ? Row.ToString() : $"{Row}.{Sub}";
}
sealed record Field(int Column, string Name, int Offset, string Type,bool IsIcon=false,bool ReserveIcon=false);
sealed record Cell(string Text, string Raw, string? Target = null, int? Id = null, IconReference? Icon = null,int? Badge=null,bool Failed=false);
sealed record GridRow(RowKey Key,int Index);

sealed partial class Sheet
{
    readonly IDataSheet<IDataRow> data;
    readonly DefinedSheet? defined;
    public readonly string Name;
    public readonly string Status;
    public readonly Field[] Fields;
    public readonly RowKey[] Keys;
    internal static (IDataSheet<IDataRow> Data,DefinedSheet? Definition,Dictionary<int,string> Names,string Status) Bind(Session s,string name)
        => DefinedSheet.Bind(s.Game,s.Lang,name,Settings.Log);
    public Sheet(Session s, string name, CancellationToken ct)
    {
        Name = name;
        var binding=Bind(s,name);
        data=binding.Data;
        defined=binding.Definition;
        Status=binding.Status;
        var names=binding.Names;
        var pages = data.Header.DataFileRanges.ToArray();
        int present = pages.Length - data.Header.MissingPages(s.Packs, data.Language);
        if (present < pages.Length) Status += $" · Partial ({present}/{pages.Length} EXD pages)";
        Fields = data.Header.Columns.Select(c => {
            var name=names.GetValueOrDefault(c.Index);
            return new Field(c.Index,name==null?$"#{c.Index}":(defined?.IsInferred==true?"~":"")+name,c.Offset,c.ValueType,
                name!=null&&defined?.IsIcon(name)==true,name!=null&&HasIcon(defined?.LinkTarget(name)));
        }).ToArray();
        Keys = ClientInventory.Keys(data,ct).OrderBy(k=>k.Row).Select(k=>new RowKey(k.Row,k.Sub)).ToArray();
    }
    static bool HasIcon(string? name)=>name is "Item" or "Action" or "Quest" or "Status";
    static int? Badge(DefinedValue link)
    {
        try
        {
            if(link.Sheet.Name=="Quest")return Xiv.Quest.EventIconId(link);
            if(HasIcon(link.Sheet.Name))return Convert.ToInt32(link["Icon"].Raw);
        }
        catch(Exception e) when(e is not (OutOfMemoryException or OperationCanceledException)){}
        return null;
    }
    static string LinkText(DefinedValue link)
    {
        try
        {
            var name=link.DefaultField?.Raw?.ToString();
            if(!string.IsNullOrWhiteSpace(name))return name;
        }
        catch(Exception e) when(e is not (OutOfMemoryException or OperationCanceledException)){}
        return $"#{link.Sheet.Name} {link.RowId}";
    }
    static string Display(object? o) => o switch
    {
        null => "",
        IconReference ic => $"Icon {ic.Id}",
        DefinedValue v => LinkText(v),
        _ => o.ToString() ?? ""
    };
    public Cell Read(RowKey k, Field f, bool raw, bool decorate=false)
    {
        string source = "";
        try
        {
            var row = data[k.Row];
            if (k.Sub is int sub) row = ((ParentRow)row).GetSubRow(sub);
            source = Display(row.GetRaw(f.Column));
            if (defined == null || f.Name.StartsWith('#')) return new(source, source);
            if(raw)return new(source,source);
            var value = (k.Sub is int i ? defined[k.Row, i] : defined[k.Row])[defined.IsInferred ? f.Name[1..] : f.Name].Value;
            string txt = Display(value);
            return value switch
            {
                DefinedValue v => new(txt, source, v.Sheet.Name, v.RowId,Badge:decorate?Badge(v):null),
                IconReference ic => new(txt, source, Icon: ic),
                _ => new(txt, source)
            };
        }
        catch (Exception e) { return new(source + "  ⚠ " + Error(e), source,Failed:true); }
    }
    public RowKey[] Search(string q, Field[] fields, bool raw, CancellationToken ct)
    {
        if (q.Length == 0) return Keys;
        if (q[0] == '#' && q[1..].Split('.') is [var parent, var child] &&
            int.TryParse(parent, out int rowId) && int.TryParse(child, out int subId))
            return Keys.Where(k => k.Row == rowId && k.Sub == subId).ToArray();
        if (q[0] == '#' && int.TryParse(q[1..], out int key)) return Keys.Where(k => k.Row == key).ToArray();
        var found = new List<RowKey>();
        foreach (var k in Keys)
        {
            ct.ThrowIfCancellationRequested();
            if (k.ToString() == q || fields.Any(f => Read(k, f, raw).Text.Contains(q, StringComparison.OrdinalIgnoreCase))) found.Add(k);
        }
        return found.ToArray();
    }
    public void Export(string file, RowKey[] rows, Field[] fields, bool raw, CancellationToken ct)
    {
        static string Quote(string text) => "\"" + text.Replace("\"", "\"\"") + "\"";
        string temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var writer = new StreamWriter(temp, false, new UTF8Encoding(true)))
            {
                writer.WriteLine("Key," + string.Join(',', fields.Select(f => Quote(f.Name))));
                foreach (var k in rows)
                {
                    ct.ThrowIfCancellationRequested();
                    writer.WriteLine(k + "," + string.Join(',', fields.Select(f => Quote(Read(k, f, raw).Text))));
                }
            }
            File.Move(temp, file, true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}

sealed partial class TablesPage : Page
{
    const int Rows = 128, Columns = 32;
    readonly ListBox list = new();
    readonly DataGrid grid = new() { IsReadOnly = true, AutoGenerateColumns = false, CanUserResizeColumns = true, CanUserSortColumns = false, RowHeight = 33, FrozenColumnCount = 0 };
    readonly TextBox query = Input("Find value or #row"), sheets = Input("Find sheet");
    readonly CheckBox raw = new() { Content = "Raw" }, offsets = new() { Content = "Offsets" }, sorted = new() { Content = "By offset" };
    readonly TextBlock count = Label("", 13, Muted), fieldCount = Label("", 13, Muted);
    readonly TextBox inspect = Output();
    readonly string[] names;
    readonly InlineDiff diff;
    HashSet<string>? oldSheets,oldRows;
    bool relisting;

    Sheet? sheet;
    RowKey[] rows = [];
    Field[] filtered = [];

    public (string, int?) Location => (sheet?.Name ?? "Item", (grid.SelectedItem as GridRow)?.Key.Row);
    public TablesPage(Shell w, string target, int? key,TableView? previousView=null) : base(w)
    {
        resume=previousView;
        diff=new InlineDiff(w,"data","All data","New sheets","New rows");
        if(key!=null&&diff.Mode is 1 or 2&&!w.Travelling)diff.ShowAll();
        names = S.Excel.InstalledSheets.OrderBy(n=>n.Contains('/')||n.Contains('\\')).ThenBy(n=>n,StringComparer.OrdinalIgnoreCase).ToArray();
        if (!names.Contains(target)) { target = names.FirstOrDefault() ?? ""; key = null; }
        bool starOnly=false;
        Dictionary<string,long> additions=new();
        void List(){
            relisting=true;
            try{
                var active=list.SelectedItem as string??sheet?.Name??target;
                var stars=W.Pref.Bookmarks.ToHashSet(StringComparer.OrdinalIgnoreCase);
                list.ItemsSource=names.Where(n=>(diff.Mode switch{
                    1=>oldSheets!=null&&!oldSheets.Contains(n),
                    2=>additions.GetValueOrDefault(n)>0,
                    _=>true
                })&&Included("Sheets","EXH",n)&&(!starOnly||stars.Contains(n))
                    &&n.Contains(sheets.Text??"",StringComparison.OrdinalIgnoreCase)).OrderByDescending(stars.Contains).ToArray();
                if(list.Items.Contains(active))list.SelectedItem=active;
            }finally{relisting=false;}
        }
        var favorites=new Button();
        Glyph.Set(favorites,"\uF005","Show starred sheets");
        favorites.Foreground=Muted;
        favorites.Click+=(_,_)=>{
            starOnly=!starOnly;
            favorites.Foreground=starOnly?Gold:Muted;
            favorites.Background=starOnly?NavActive:Brushes.Transparent;
            ToolTip.SetTip(favorites,starOnly?"Show all sheets":"Show starred sheets");
            List();
        };
        sheets.TextChanged+=(_,_)=>List();
        list.SelectionChanged+=(_,_)=>{if(!relisting&&list.SelectedItem is string name)Run(()=>Load(name,null));};
        list.Classes.Add("sheets");
        ScrollViewer.SetAllowAutoHide(list,false);
        list.ItemTemplate=new FuncDataTemplate<string>((name,_)=>{
            if(name==null)return null;
            bool saved=W.Pref.Bookmarks.Contains(name);
            var star=new Button();
            void UpdateStar(){
                Glyph.Set(star,"\uF005",saved?"Remove star":"Star sheet");
                star.Content=Glyph.Symbol("\uF005",12);
                star.Width=18;star.Height=20;star.MinHeight=star.MinWidth=0;star.Background=Brushes.Transparent;
                star.Foreground=saved?Gold:Muted;
                star.IsVisible=saved;
            }
            UpdateStar();
            var n=additions.GetValueOrDefault(name);
            bool fresh=oldSheets!=null&&!oldSheets.Contains(name);
            var line=H("Auto,*,Auto",star,Label(name,13),Label(n>0?$"+{n:N0}":"",12,ColorOf("#77E5AC")));
            line.ColumnSpacing=4;
            var bg=new Border{Child=line,Padding=new(4,0,6,0),Background=fresh?Added:Brushes.Transparent};
            bg.PointerEntered+=(_,_)=>star.IsVisible=true;
            bg.PointerExited+=(_,_)=>star.IsVisible=saved;
            star.Click+=(_,e)=>{
                e.Handled=true;
                if(!W.Pref.Bookmarks.Remove(name))W.Pref.Bookmarks.Add(name);
                W.Pref.Save();saved=W.Pref.Bookmarks.Contains(name);
                UpdateStar();star.IsVisible=true;
                List();
            };
            ToolTip.SetTip(line.Children[1],name+(fresh?" \u00b7 New sheet":"")+(n>0?$" \u00b7 +{n:N0} rows":""));
            return bg;
        });
        var left=Card(V("Auto,*",H("*,Auto",sheets,favorites),list),8);
        ToolTip.SetTip(query,"Search values in the displayed columns, or jump to #row or #row.subrow");
        Glyph.Set(choose,"\uF06E","Choose columns to display and search");
        Enter(query, () => Run(Search)); choose.Click+=(_,_)=>Run(ChooseColumns);
        void Refresh() {if(!restoring)Run(Search);}
        raw.IsCheckedChanged += (_, _) => Refresh(); sorted.IsCheckedChanged += (_, _) => Refresh(); offsets.IsCheckedChanged += (_, _) => {if(!restoring)Run(() => Show());};
        var actions=Actions("Table",("Inspect row",()=>Run(InspectRow)),("Edit schema",()=>W.OpenEditor(sheet?.Name)),
            ("Export CSV (filtered)",()=>Run(Export)),("Export all CSV",()=>{if(sheet is {} m)Run(()=>SaveCsv(m));}),
            ("Export all JSON",()=>{if(sheet is {} m)Run(()=>SaveJson(m));}));
        var tools=H("*,Auto,Auto,Auto",query,choose,Glyph.Button("\uF002","Search",Refresh),actions);
        var options=H("*,Auto",Row(raw,offsets,sorted),Row(count,fieldCount));
        var copy=Glyph.Button("\uF0C5","Copy cell value",()=>W.Copy(inspect.Text));
        var info=H("*,Auto",inspect,copy);
        var side=new GridSplitter{ResizeDirection=GridResizeDirection.Columns,Width=5,Background=PanelBg,HorizontalAlignment=HorizontalAlignment.Stretch};
        var bottom=new GridSplitter{ResizeDirection=GridResizeDirection.Rows,Height=5,Background=PanelBg,VerticalAlignment=VerticalAlignment.Stretch};
        var right=V("Auto,Auto,*,5,55",tools,options,V("Auto,*",groups,grid),bottom,info);
        right.RowSpacing=3;right.RowDefinitions[2].MinHeight=100;right.RowDefinitions[4].MinHeight=36;
        var body=H("218,5,*",left,side,right);
        body.ColumnSpacing=4;body.ColumnDefinitions[0].MinWidth=165;body.ColumnDefinitions[2].MinWidth=420;
        View=body;
        InitializeGrid();
        string? countingFile=null;
        string lastTarget=target;
        bool pendingCounts=false;
        CancellationTokenSource? counting=null;
        void Compare(){
            var previous=sheet?.Name??list.SelectedItem as string??lastTarget;
            var before=diff.Baseline;
            if(before!=null&&before.File!=countingFile){
                countingFile=before.File;
                counting?.Cancel();counting?.Dispose();
                counting=CancellationTokenSource.CreateLinkedTokenSource(Lifetime.Token);
                var token=counting.Token;
                additions=new();
                oldSheets=VersionStore.Ids(before,"Sheets","EXH",token,out _);
                if(W.RowCounts is {} cached&&cached.Current==diff.Current?.File&&cached.Prior==before.File){
                    additions=cached.Counts;
                    pendingCounts=false;
                }else{
                    pendingCounts=true;
                    Run(CountRows);
                }
                async Task CountRows(){
                    Dictionary<string,long> result;
                    try{
                        result=await Task.Run(()=>diff.Current is {} current
                            ?VersionStore.Counts(current,before,"Rows",token):LiveCounts(before,token),token);
                    }catch(Exception) when(token.IsCancellationRequested){return;}
                    if(token.IsCancellationRequested)return;
                    if(diff.Current is {} source)W.RowCounts=(source.File,before.File,result);
                    pendingCounts=false;
                    additions=result;
                    if(diff.Mode==2)Compare();
                    else List();
                    if(list.SelectedItem is {} active)list.ScrollIntoView(active);
                }
            }
            if(diff.Mode==2&&pendingCounts){
                lastTarget=previous;
                List();
                W.Status("Counting new rows...");
                return;
            }
            List();
            relisting=true;
            try{
                list.SelectedItem=list.Items.Contains(previous)?previous:list.Items.Cast<string>().FirstOrDefault();
                if(list.SelectedItem is {} active)list.ScrollIntoView(active);
            }finally{relisting=false;}
            if(list.SelectedItem is not string name){
                SaveLayout();Work.Cancel();sheet=null;grid.ItemsSource=null;grid.Columns.Clear();count.Text=fieldCount.Text="";
                inspect.Text="";groups.Children.Clear();groups.Height=0;
                return;
            }
            lastTarget=name;
            var focus=name==target?key:null;
            key=null;
            if(sheet?.Name==name){
                if(compared?.File!=before?.File)Run(Search);
                else W.Status(name+"   ·   "+sheet.Status);
            }
            else Run(()=>Load(name,focus));
        }
        diff.Changed+=Compare;
        Compare();
    }
    Dictionary<string,long> LiveCounts(Snapshot before,CancellationToken token)
    {
        var result=new Dictionary<string,long>();
        foreach(var name in names){
            token.ThrowIfCancellationRequested();
            try{
                var prior=VersionStore.Ids(before,"Rows",name,token,out _);
                var lang=S.Excel.AvailableLanguage(S.Excel.GetHeader(name),S.Lang);
                result[name]=ClientInventory.Keys(S.Excel.GetSheet(name,lang),token)
                    .LongCount(k=>!prior.Contains(new RowKey(k.Row,k.Sub).ToString()));
            }catch(Exception ex) when(ex is not (OperationCanceledException or OutOfMemoryException)){Settings.Log($"{name}: {ex.Message}");}
        }
        return result;
    }
    (string File,string Name)? compared;
    async Task CompareRows(Sheet model,CancellationToken ct)
    {
        if(diff.Baseline is not {} before){oldRows=null;compared=null;changes.Clear();return;}
        if(compared==(before.File,model.Name))return;
        bool incomplete=false;
        var clients=W.Pref.Clients.ToArray();
        var (keys,fields)=await Task.Run(()=>(VersionStore.Ids(before,"Rows",model.Name,ct,out incomplete),
            CompareColumns(before,model,clients,ct)),ct);
        ct.ThrowIfCancellationRequested();
        compared=(before.File,model.Name);
        oldRows=keys;changes=fields;
        diff.Status(model.Name,incomplete);
    }
    async Task Load(string name, int? id)
    {
        var ct = Begin("Opening " + name);
        SaveLayout();
        sheet = null; grid.ItemsSource = null;inspect.Text="";
        var model = await Task.Run(() => new Sheet(S, name, ct), ct);
        ct.ThrowIfCancellationRequested(); await CompareRows(model,ct); ct.ThrowIfCancellationRequested(); sheet = model; rows = Restrict(model.Name,model.Keys); filtered = model.Fields;
        var view=resume;resume=null;
        LoadLayout(model);
        query.Text=view?.Query??"";
        if(view!=null){
            restoring=true;
            try{raw.IsChecked=view.Raw;offsets.IsChecked=view.Offsets;sorted.IsChecked=view.Sorted;}
            finally{restoring=false;}
        }
        filtered=VisibleFields(model);
        if(view!=null&&view.Query.Length>0){
            var fs=filtered;
            var matches=await Task.Run(()=>model.Search(view.Query,fs,view.Raw,ct),ct);
            ct.ThrowIfCancellationRequested();
            rows=Restrict(name,matches);
        }
        int index = Initial is {Kind:"Rows"} row && row.Scope==name ? Array.FindIndex(rows,r=>r.ToString()==row.Id)
            : id == null ? -1 : Array.FindIndex(rows, r => r.Row == id);

        await Show(index,view);
    }
    RowKey[] Restrict(string sheetName,RowKey[] keys) => VersionFilter is {Kind:"Rows"} f && f.Scope==sheetName ?
        keys.Where(k=>f.Keys.Contains(k.ToString())).ToArray() : keys;
    internal override Task<VersionKey?> VersionItem()=>Task.FromResult<VersionKey?>(sheet==null?null:
        grid.SelectedItem is GridRow row ? new("Rows",sheet.Name,row.Key.ToString()) : new("Sheets","EXH",sheet.Name));
    async Task Search()
    {
        if (sheet is not { } model) return;
        var ct = Begin("Searching " + model.Name);
        string q = query.Text?.Trim() ?? "";
        var fs=VisibleFields(model);
        bool physical = raw.IsChecked == true;
        await CompareRows(model,ct);
        ct.ThrowIfCancellationRequested();
        var result = await Task.Run(() => Restrict(model.Name,model.Search(q, fs, physical, ct)), ct);
        ct.ThrowIfCancellationRequested();
        filtered = fs; rows = result; await Show();
    }
    readonly SemaphoreSlim thumbs = new(2, 2);
    Image Thumbnail(int id)
    {
        var img = new Image { Width = 27, Height = 27, Stretch = Stretch.Uniform, Margin = new(4, 0) };
        Bitmap? visible = null;
        CancellationTokenSource? work = null;
        img.DetachedFromVisualTree += (_, _) =>
        {
            work?.Cancel(); img.Source = null; visible?.Dispose(); visible = null;
        };
        img.AttachedToVisualTree += async (_, _) =>
        {
            using var own = work = CancellationTokenSource.CreateLinkedTokenSource(Lifetime.Token);
            var token = own.Token;
            try
            {
                await Task.Delay(90, token);
                await thumbs.WaitAsync(token);
                try
                {
                    bool hr = W.Pref.HighRes, hq = W.Pref.Hq;
                    var p = await Task.Run(() => Pictures.LoadIcon(S, id, hr, hq, 40, token), token);
                    if (!token.IsCancellationRequested) img.Source = visible = p.Bitmap();
                }
                finally { thumbs.Release(); }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) when(ex is not OutOfMemoryException) { /* Leave missing icons blank. */ }
            finally { if (ReferenceEquals(work, own)) work = null; }
        };
        return img;
    }
    sealed record Entry(Field Field, Cell Value);
    async Task InspectRow()
    {
        if (sheet is not { } model || grid.SelectedItem is not GridRow row)
        {
            W.Status("Select a row first.");
            return;
        }
        var ct = Begin("Resolving all fields…");
        var entries = await Task.Run(() => model.Fields.Select(f =>
        {
            ct.ThrowIfCancellationRequested();
            return new Entry(f, model.Read(row.Key, f, false));
        }).ToArray(), ct);
        ct.ThrowIfCancellationRequested();
        var search = Input("Filter by field, raw value or resolved text");
        var details = Output();
        var values = new ListBox
        {
            ItemTemplate = new FuncDataTemplate<Entry>((e, _) => e == null ? null :
                H("78,2*,*,2*", Label($"{e.Field.Column}  +{e.Field.Offset:X}", 12, Muted),
                    Label(e.Field.Name, 13), Label(Short(e.Value.Raw, 120), 13, Muted),
                    Label(Short(e.Value.Text, 180), 13, e.Value.Target != null || e.Value.Icon != null ? Accent : Ink)))
        };
        var dialog = new Window { Title = $"{model.Name}   #{row.Key}   /   {entries.Length} fields",
            Width = 990, Height = 720, MinWidth = 650, MinHeight = 420, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        void Follow()
        {
            if (values.SelectedItem is not Entry e) return;
            if (e.Value.Target is string name) { dialog.Close(); W.Jump(name, e.Value.Id); }
            else if (e.Value.Icon is { } ic) { dialog.Close(); W.Navigate(1, ic.Id.ToString()); }
        }
        values.DoubleTapped += (_, _) => Follow();
        values.SelectionChanged += (_, _) =>
        {
            details.Text = values.SelectedItem is Entry e ?
                $"{e.Field.Name}   {e.Field.Type}   #{e.Field.Column}   +{e.Field.Offset:X}\nRaw   {e.Value.Raw}\nResolved   {e.Value.Text}" : "";
        };
        search.TextChanged += (_, _) =>
        {
            bool Match(string text) => text.Contains(search.Text ?? "", StringComparison.OrdinalIgnoreCase);
            values.ItemsSource = entries.Where(e => Match(e.Field.Name) || Match(e.Value.Raw) || Match(e.Value.Text)).ToArray();
        };
        values.ItemsSource = entries;
        dialog.Content = Card(V("Auto,Auto,*,108", H("*,Auto,Auto", search,
            Btn("Copy raw", () => W.Copy((values.SelectedItem as Entry)?.Value.Raw)),
            Btn("Copy resolved", () => W.Copy((values.SelectedItem as Entry)?.Value.Text))),
            H("78,2*,*,2*", Label("Col / Hex", 12, Accent), Label("Field"), Label("Raw"), Label("Resolved")), values, details));
        W.Status($"{model.Name}   #{row.Key}");
        await dialog.ShowDialog(W);
    }
    async Task Export()
    {
        if (sheet is not { } model || await W.Save(model.Name + ".csv") is not string path) return;
        var ct = Begin("Exporting filtered rows and fields…"); bool physical = raw.IsChecked == true;
        var keys = rows; var fs = filtered;
        await Task.Run(() => model.Export(path, keys, fs, physical, ct), ct); W.Status("Saved " + path);
    }
    public override void Dispose() { SaveLayout();resetGesture?.Invoke();base.Dispose();grid.ItemsSource=null; }
}
