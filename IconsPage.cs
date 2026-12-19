using Avalonia.Controls.Templates;
using SaintCoinach.Imaging;

namespace Godbert;

sealed partial class IconsPage : Page
{
    internal int SelectedIcon=>picked;
    readonly HashSet<int> marked = [];
    readonly HashSet<Action> highlights=[];
    int anchor=-1;
    void SelectTile(int id,KeyModifiers modifiers)
    {
        bool add=modifiers.HasFlag(KeyModifiers.Control);
        int start=modifiers.HasFlag(KeyModifiers.Shift)?Array.IndexOf(filtered,anchor):-1;
        if(!add)marked.Clear();
        if(start>=0){
            int end=Array.IndexOf(filtered,id);
            if(end<0)return;
            for(int i=Math.Min(start,end);i<=Math.Max(start,end);i++)marked.Add(filtered[i]);
        }else{
            anchor=id;
            if(!marked.Add(id))marked.Remove(id);
        }
        RefreshHighlights();
        Pick(id);
    }
    void RefreshHighlights()
    {
        foreach(var update in highlights)update();
        UpdateCount();
    }
    readonly TextBox find = Input("ID, range, comma-separated IDs or remark");
    readonly ComboBox patches = new() { Width = 168 };
    Dictionary<int, string> versions = [];
    readonly ListBox groups = new();
    readonly TextBox setSearch=Input("Set ID or remark");
    readonly CheckBox showPreview=new(){Content="Preview"};
    string[] sets=[];
    bool refilling;
    void ListSets()
    {
        string? selected=groups.SelectedItem as string;
        var q=setSearch.Text?.Trim()??"";
        refilling=true;
        groups.ItemsSource=new[]{"All sets"}.Concat(sets.Where(k=>(!onlyStars||W.Pref.StarredIconSets.Contains(k))&&(k.Contains(q) ||
            Remark(k).Contains(q,StringComparison.OrdinalIgnoreCase)))).OrderByDescending(W.Pref.StarredIconSets.Contains).ToArray();
        groups.SelectedItem=selected;
        if(groups.SelectedIndex<0)groups.SelectedItem="All sets";
        refilling=false;
        if(selected!=groups.SelectedItem as string)ChangeSet();
    }
    string Remark(string? key)=>int.TryParse(key,out int n)?W.Pref.Notes.GetValueOrDefault((n/1000).ToString())??"":"";
    void ChangeSet()
    {
        picked=-1;request.Cancel();pane.Dispose();heading.Text="Select an icon";

        Filter();
    }
    readonly CheckBox high = new() { Content = "HR1" }, hq = new() { Content = "HQ" };
    readonly ItemsControl list = new(){Classes={"icons"}};
    readonly PicturePane pane = new();
    readonly TextBlock heading = Label("Select an icon", 17, Accent);
    readonly Dictionary<(int, bool, bool,Language), Pixels> cache = [];
    readonly Queue<(int, bool, bool,Language)> eviction = [];
    readonly SemaphoreSlim workers = new(2, 2);
    readonly SemaphoreSlim preview = new(1, 1);
    readonly TextBlock number = Label("", 12, Muted);
    int[] ids = [], filtered = [], visibleIds=[];
    HashSet<int>? allowed;
    int picked = -1, columns = 5, version;
    CancellationTokenSource request = new();
    public IconsPage(Shell w, string? target) : base(w)
    {
        high.IsChecked = W.Pref.HighRes; hq.IsChecked = W.Pref.Hq;
        list.ItemTemplate = new FuncDataTemplate<int[]>((items, _) =>
        {
            var line = new Grid{Height=109,ColumnSpacing=6};
            for(int i=0;i<columns;i++)line.ColumnDefinitions.Add(new ColumnDefinition(1,GridUnitType.Star));
            if (items != null) foreach (var id in items){
                var tile=Tile(id);
                Grid.SetColumn(tile,line.Children.Count);
                line.Children.Add(tile);
            }
            return line;
        });
        list.SizeChanged += (_, e) =>
        {
            int n = Math.Max(1,(int)((e.NewSize.Width - 16 + 6) / 98));
            if (n != columns) { columns = n; Reflow(); }
        };
        var left=SetPanel();
        var tools=H("*,Auto,Auto,Auto,Auto",find,patches,high,hq,showPreview);
        var languages=Row(iconLanguage,localized,Btn("Export filtered",()=>Run(()=>Export(true))));
        pane.ImageFrame.DoubleTapped+=(_,e)=>{
            if(picked<0)return;
            e.Handled=true;Run(()=>OpenPreview(picked));
        };
        var previewPanel=Card(V("Auto,*,Auto",heading,pane.View,
            Row(Btn("Save PNG",()=>Run(()=>Export(false)),true),Btn("Copy ID",()=>W.Copy(picked.ToString())))));
        var selection=Row(Btn("Export selected",()=>Run(()=>Export(true,true))),Btn("Clear",()=>{marked.Clear();anchor=-1;RefreshHighlights();}));
        GridSplitter Divider()=>new(){ResizeDirection=GridResizeDirection.Columns,ResizeBehavior=GridResizeBehavior.PreviousAndNext,
            Background=PanelBg,HorizontalAlignment=HorizontalAlignment.Stretch};
        var start=Divider();
        var end=Divider();
        var grid=H("230,6,*,6,300",left,start,V("Auto,Auto,*,Auto",languages,number,list,selection),end,previewPanel);
        grid.ColumnSpacing=2;
        var cols=grid.ColumnDefinitions;
        cols[0].MinWidth=175;
        cols[2].MinWidth=355;
        void ApplyWidths(){
            bool visible=previewPanel.IsVisible;
            double room=grid.Bounds.Width>0?Math.Max(175,grid.Bounds.Width-375):double.MaxValue;
            double l=Math.Clamp(W.Pref.IconSetsWidth,175,Math.Max(175,room-(visible?200:0)));
            cols[0].Width=new GridLength(l);
            cols[3].Width=new GridLength(visible?6:0);
            cols[4].MinWidth=visible?200:0;
            cols[4].Width=new GridLength(visible?Math.Clamp(W.Pref.IconPreviewWidth,200,Math.Max(200,room-l)):0);
            end.IsVisible=visible;
        }
        start.DragCompleted+=(_,_)=>{W.Pref.IconSetsWidth=cols[0].Width.Value;W.Pref.Save();};
        end.DragCompleted+=(_,_)=>{W.Pref.IconPreviewWidth=cols[4].Width.Value;W.Pref.Save();};
        void Resize()
        {
            previewPanel.IsVisible=showPreview.IsChecked==true;
            ApplyWidths();
            if(previewPanel.IsVisible && picked>=0)Pick(picked);
            if(!previewPanel.IsVisible){request.Cancel();pane.Dispose();}
        }
        showPreview.IsCheckedChanged+=(_,_)=>Resize();
        bool? wide=null;
        grid.SizeChanged+=(_,e)=>{
            bool next=e.NewSize.Width>=1050;
            ApplyWidths();
            if(next==wide)return;
            wide=next;showPreview.IsChecked=next;
        };
        Resize();
        diff=new InlineDiff(w,"icons","All icons","New icons","New sets");
        View=V("Auto,*",tools,grid);
        diff.Changed+=()=>Run(Compare);
        ToolTip.SetTip(iconLanguage,"Icon language · uses the shared texture when no translation exists");
        ToolTip.SetTip(localized,"Only IDs with a texture in this language folder");
        iconLanguage.SelectionChanged+=(_,_)=>{if(!indexing)Run(Compare);};
        localized.IsCheckedChanged+=(_,_)=>Run(Compare);
        find.Text=target??"";
        setSearch.TextChanged+=(_,_)=>ListSets();
        find.TextChanged+=(_,_)=>Filter();
        groups.SelectionChanged+=(_,_)=>{if(!refilling)ChangeSet();};
        patches.SelectionChanged+=(_,_)=>Filter();
        void Update()
        {
            W.Pref.HighRes = high.IsChecked == true; W.Pref.Hq = hq.IsChecked == true; W.Pref.Save();
            Reflow(); if (picked >= 0) Pick(picked);
        }
        high.IsCheckedChanged += (_, _) => Update(); hq.IsCheckedChanged += (_, _) => Update();
        Run(async () =>
        {
            var token = Begin("Indexing UI icon folders…");
            catalog=await Task.Run(()=>IconHelper.ScanLanguages(S.Packs,token),token);
            token.ThrowIfCancellationRequested();
            ids=catalog.Values.SelectMany(set=>set).Distinct().Order().ToArray();
            var choices=catalog.Keys.Where(k=>k!=Language.None).Order().Prepend(S.Lang).Distinct().ToArray();
            iconLanguage.ItemsSource=choices;
            iconLanguage.SelectedItem=S.Lang;
            indexing=false;
            try { versions = await Task.Run(() => History.Read(S, ids, false, W.Pref.VersionDirectory), token); }
            catch (Exception e) when (e is not OperationCanceledException) { Settings.Log(e.Message); }
            token.ThrowIfCancellationRequested();
            patches.ItemsSource = new[] { "All versions" }.Concat(versions.Values.Distinct().OrderDescending()).ToArray(); patches.SelectedIndex = 0;
            await Compare();
            token.ThrowIfCancellationRequested();
            if(Initial is {Kind:"Icon sets"} set && VersionFilter==null){groups.SelectedItem=set.Id;groups.ScrollIntoView(set.Id);}
            Filter();
            if(Initial is {Kind:"Icons"} icon && int.TryParse(icon.Id,out int versionId))
            {
                Pick(versionId);
                var line=list.Items.Cast<int[]>().FirstOrDefault(a=>a.Contains(versionId));
                if(line!=null)list.ScrollIntoView(line);
            }
            if (int.TryParse(target, out int id)) Pick(id);
            W.Status($"Indexed {ids.Length:N0} icons. HR1 and HQ fall back to the standard texture when unavailable.");
        });
    }
    internal override Task<VersionKey?> VersionItem()=>Task.FromResult<VersionKey?>(picked>=0 ?
        new("Icons","Icon",picked.ToString()) : groups.SelectedItem is string setKey&&setKey!="All sets" ? new("Icon sets","Set",setKey) : new("Icons","Icon",""));
    void Filter()
    {
        string q = find.Text?.Trim() ?? "";
        var range = q.Split('-'); int lo = 0, hi = 0;
        bool between = range.Length == 2 && int.TryParse(range[0], out lo) && int.TryParse(range[1], out hi);
        int set = int.TryParse(groups.SelectedItem?.ToString(), out int g) ? g / 1000 : -1;
        string? patch = patches.SelectedIndex > 0 ? patches.SelectedItem?.ToString() : null;
        var source = visibleIds;
        if (q.Contains(','))
        {
            source = q.Split(',').Select(x => int.TryParse(x, out int id) ? id : -1)
                .Where(id => Array.BinarySearch(ids, id) >= 0 && allowed?.Contains(id)!=false).Distinct().ToArray();
            q = "";
        }
        if(onlyStars)source=source.Where(i=>W.Pref.StarredIconSets.Contains(SetOf(i))).ToArray();
        filtered = source.Where(i => (VersionFilter==null || Included("Icons","Icon",i.ToString()) && Included("Icon sets","Set",$"{i/1000:D3}000")) && (patch == null || versions.GetValueOrDefault(i) == patch) && (set < 0 || i / 1000 == set) && (q == "" || (between ? i >= lo && i <= hi : i.ToString().Contains(q) ||
            (W.Pref.Notes.GetValueOrDefault((i / 1000).ToString()) ?? "").Contains(q, StringComparison.OrdinalIgnoreCase)))).ToArray();
        if(marked.Count>0)marked.IntersectWith(filtered);
        if(Array.IndexOf(filtered,anchor)<0)anchor=-1;
        UpdateCount(); Reflow();
    }
    void UpdateCount()
    {
        number.Text = $"{filtered.Length:N0} icons    /    {ids.Length:N0} total    ·    Ctrl to toggle, Shift for range    ·    {marked.Count} selected";
    }
    void Reflow() { version++; list.ItemsSource = filtered.Chunk(columns).ToArray(); }
    Control Tile(int id)
    {
        var img = new Image { Width = 74, Height = 74, Stretch = Stretch.Uniform };
        var caption = Label(id.ToString(), 12, Muted); caption.HorizontalAlignment = HorizontalAlignment.Center;
        var tile = Card(Col(img, caption), 4); tile.Classes.Add("iconTile"); tile.Height = 108;
        tile.Tag=id;
        void Highlight(){
            bool selected=marked.Contains(id);
            caption.Foreground=selected?Gold:Muted;
            tile.Background=selected?NavActive:IsNew(id)?Added:PanelBg;
        }
        tile.AttachedToVisualTree+=(_,_)=>{highlights.Add(Highlight);Highlight();};
        tile.DetachedFromVisualTree+=(_,_)=>highlights.Remove(Highlight);
        tile.PointerPressed+=(_,e)=>{
            var point=e.GetCurrentPoint(tile);
            if(point.Properties.IsRightButtonPressed&&!marked.Contains(id))SelectTile(id,KeyModifiers.None);
            if(!point.Properties.IsLeftButtonPressed)return;
            SelectTile(id,e.KeyModifiers);
            e.Handled=true;
        };
        tile.DoubleTapped+=(_,e)=>{
            if((e.KeyModifiers&(KeyModifiers.Control|KeyModifiers.Shift))!=0)return;
            e.Handled=true;
            Run(()=>OpenPreview(id));
        };
        var normal=new MenuItem{Header="Export selected PNGs (current)"};
        var large=new MenuItem{Header="Export selected HR1 PNGs"};
        normal.Click+=(_,_)=>Run(()=>Export(true,true));
        large.Click+=(_,_)=>Run(()=>Export(true,true,true));
        tile.ContextMenu=new ContextMenu{ItemsSource=new[]{normal,large}};
        tile.ContextRequested+=(_,_)=>{if(!marked.Contains(id))SelectTile(id,KeyModifiers.None);};
        CancellationTokenSource? attached = null;
        Bitmap? visible = null;
        tile.DetachedFromVisualTree += (_, _) => { attached?.Cancel(); img.Source = null; visible?.Dispose(); visible = null; };
        tile.AttachedToVisualTree += async (_, _) =>
        {
            var own = attached = CancellationTokenSource.CreateLinkedTokenSource(Lifetime.Token);
            var ct = attached.Token; int batch = version;
            var key = (id, high.IsChecked == true, hq.IsChecked == true,SelectedLanguage);
            try
            {
                if (!cache.TryGetValue(key, out var pixels))
                {
                    await Task.Delay(45, ct);
                    await workers.WaitAsync(ct);
                    try
                    {
                        pixels = await Task.Run(() => IconHelper.LoadIcon(S.Packs,key.Item4,id,key.Item2,key.Item3,108,ct), ct);
                        if (ct.IsCancellationRequested || batch != version) return;
                        if (cache.TryAdd(key, pixels)) eviction.Enqueue(key);
                        while (eviction.Count > 320) cache.Remove(eviction.Dequeue());
                    }
                    finally { workers.Release(); }
                }
                if (!ct.IsCancellationRequested && batch == version) img.Source = visible = pixels.Bitmap();
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { if (!ct.IsCancellationRequested) { caption.Text = id + "  !"; ToolTip.SetTip(tile, Error(ex)); } }
            finally { if (ReferenceEquals(attached, own)) attached = null; own.Dispose(); }
        };
        return tile;
    }
    void Pick(int id)
    {
        request.Cancel(); request.Dispose(); request = CancellationTokenSource.CreateLinkedTokenSource(Lifetime.Token);
        var ct = request.Token; bool hr = high.IsChecked == true, quality = hq.IsChecked == true;
        var language=SelectedLanguage;
        picked = id; heading.Text = $"Icon  {id}";
        pane.Dispose();
        if(showPreview.IsChecked!=true)return;
        Run(async () =>
        {
            await preview.WaitAsync(ct);
            try
            {
                var pixels = await Task.Run(() => IconHelper.LoadIcon(S.Packs,language,id,hr,quality,0,ct), ct);
                ct.ThrowIfCancellationRequested(); pane.Show(pixels); W.Status(pixels.Info + "    ·    " + versions.GetValueOrDefault(id));
            }
            finally { preview.Release(); }
        });
    }
    async Task Export(bool all, bool selection = false,bool? resolution=null,string? scope=null)
    {
        int[] chosen = scope!=null ? CatalogIds(SelectedLanguage,false,scope) : selection ? marked.Order().ToArray() : all ? filtered : picked >= 0 ? [picked] : [];
        if (chosen.Length == 0) { W.Status("No matching icons.");return; }
        var language=SelectedLanguage;
        bool hr = resolution??(high.IsChecked == true), quality = hq.IsChecked == true;
        string? path = all ? await W.Folder("Export icons into a new folder") : await W.Save($"{chosen[0]:D6}.png");
        if (path == null) return;
        if (all) { path = Path.Combine(path, "Icons-" + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff")); Directory.CreateDirectory(path); }
        var token = Begin("Exporting textures…"); int failures = 0;
        await Task.Run(() =>
        {
            foreach (var (i, id) in chosen.Index())
            {
                token.ThrowIfCancellationRequested();
                try {
                    var pixels=IconHelper.LoadIcon(S.Packs,language,id,hr,quality,0,token,out bool loadedHigh);
                    var suffix=resolution==true&&loadedHigh?"_hr1":"";
                    Pictures.SavePng(pixels,all?Path.Combine(path,$"{id:D6}{suffix}.png"):path);
                }
                catch (Exception e) when (all && e is not OperationCanceledException) { failures++; Settings.Log($"{id}: {e.Message}"); }
                if (i % 50 == 0) Dispatcher.UIThread.Post(() => { if (!token.IsCancellationRequested) W.Status($"Exported {i + 1} / {chosen.Length}"); });
            }
        }, token);
        W.Status($"Saved {chosen.Length - failures} icons · {failures} failures · {path}");
    }
    internal void RefreshHistory()=>diff.Refresh(W);
    public override void Cancel() { request.Cancel(); base.Cancel(); }
    public override void Dispose() { base.Dispose(); request.Cancel(); request.Dispose(); pane.Dispose(); cache.Clear(); }
}
