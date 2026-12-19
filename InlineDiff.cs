namespace Godbert;

sealed partial class Shell
{
    internal string? CompareFile;
    // Snapshots are immutable. Keep just the last pair while navigating between sheets.
    internal (string Current,string Prior,Dictionary<string,long> Counts)? RowCounts;
    internal readonly Dictionary<string,int> CompareModes=new();
}

// The active game is always the target. Only the baseline needs a snapshot.
sealed class InlineDiff
{
    readonly ComboBox mode,prior;

    readonly bool partial,always;
    bool refreshing;
    readonly string language;
    public Snapshot? Current { get; }
    public void ShowAll()=>mode.SelectedIndex=0;
    public Grid View {get;}
    public int Mode=>prior.SelectedItem!=null?mode.SelectedIndex:0;
    public Snapshot? Baseline=>always||Mode>0?prior.SelectedItem as Snapshot:null;
    public event Action? Changed;
    public InlineDiff(Shell w,string page,params string[] choices)
    {
        always=page is "data" or "icons";
        var stamp=VersionStore.Stamp(w.Data);
        language=w.Data.Lang.ToString();
        partial=w.Data.Partial||w.Data.TablesOnly;
        var snapshots=VersionStore.Read(w.Pref.VersionDirectory);
        var all=snapshots.Where(s=>s.Info.Stamp!=stamp).ToArray();
        var here=Current=snapshots.FirstOrDefault(s=>s.Info.Stamp==stamp);
        var client=Path.GetFileName(w.Pref.Root);
        var first=all.FirstOrDefault(s=>s.File==w.CompareFile)
            ??all.FirstOrDefault(s=>s.Info.Client==client && s.Info.Language==language && (here==null||s.Info.Captured<here.Info.Captured))
            ??all.FirstOrDefault(s=>s.Info.Language==language && !s.Info.Partial && !s.Info.TablesOnly)
            ??all.FirstOrDefault(s=>s.Info.Language==language)??all.FirstOrDefault();
        prior=new ComboBox{ItemsSource=all,SelectedItem=first,HorizontalAlignment=HorizontalAlignment.Stretch,PlaceholderText="No other snapshot"};
        bool direct=w.Selection!=null || w.FocusItem!=null;
        mode=Choice(choices,direct || first==null?0:w.CompareModes.GetValueOrDefault(page));
        Compact(prior,w.Data.Lang);
        View=H("Auto,*",mode,prior);
        View.MaxWidth=388;
        w.Comparison.HorizontalContentAlignment=HorizontalAlignment.Stretch;
        w.Comparison.Content=View;
        View.HorizontalAlignment=HorizontalAlignment.Right;
        prior.MaxDropDownHeight=380;
        prior.MaxWidth=215;prior.MinWidth=110;
        View.Width=350;
        mode.IsEnabled=prior.IsEnabled=all.Length>0;
        View.IsVisible=w.Selection==null;
        void Update()
        {
            if(refreshing)return;
            ToolTip.SetTip(prior,prior.SelectedItem?.ToString());
            Status("");
            w.CompareModes[page]=Mode;
            w.CompareFile=(prior.SelectedItem as Snapshot)?.File;
            Changed?.Invoke();
        }
        Status("");
        prior.SelectionChanged+=(_,_)=>Update();
        mode.SelectionChanged+=(_,_)=>Update();
    }
    internal void Refresh(Shell owner)
    {
        var stamp=VersionStore.Stamp(owner.Data);
        var all=VersionStore.Read(owner.Pref.VersionDirectory).Where(s=>s.Info.Stamp!=stamp).ToArray();
        if(prior.Items.OfType<Snapshot>().Select(s=>s.File).SequenceEqual(all.Select(s=>s.File)))return;
        string? file=(prior.SelectedItem as Snapshot)?.File;
        refreshing=true;
        try{
            prior.ItemsSource=all;
            prior.SelectedItem=all.FirstOrDefault(s=>s.File==file)
                ??all.FirstOrDefault(s=>s.Info.Language==language&&!s.Info.TablesOnly)??all.FirstOrDefault();
            mode.IsEnabled=prior.IsEnabled=all.Length>0;
            if(all.Length==0)mode.SelectedIndex=0;
        }finally{refreshing=false;}
        Status("");
        if((prior.SelectedItem as Snapshot)?.File!=file)Changed?.Invoke();
    }
    internal static void Compact(ComboBox combo,Language language)
    {
        combo.ItemTemplate=new Avalonia.Controls.Templates.FuncDataTemplate<Snapshot>((s,_)=>{
            if(s==null)return null;
            var info=s.Info;
            var label=info.Label;
            if(label.Length>10&&label[4]=='.'&&label[7]=='.'&&label.EndsWith(".0000.0000"))label=label[..10];
            var lang=info.Language==language.ToString()?"":" · "+info.Language;
            var time=combo.Items.OfType<Snapshot>().Count(other=>other.Info.Label==info.Label&&other.Info.Language==info.Language)>1
                ? $" · {info.Captured.ToLocalTime():MM-dd HH:mm}":"";
            var line=Label(label+lang+time,13);
            ToolTip.SetTip(line,s.ToString());return line;
        });
    }
    public void Status(string message,bool incomplete=false)
    {
        var s=Baseline;
        bool warn=s!=null && (incomplete||partial||s.Info.Partial||s.Info.TablesOnly||language!=s.Info.Language);
        ToolTip.SetTip(prior,!mode.IsEnabled?"Scan another client in Versions":
            prior.SelectedItem+(warn?"\nPartial comparison. Missing entries may reflect incomplete data.":""));
    }
}

static partial class VersionStore
{
    internal static HashSet<string> Ids(Snapshot source,string kind,string scope,CancellationToken ct,out bool incomplete)
    {
        using var db=Open(source.File);
        using var group=Sql(db,"SELECT warning FROM coverage WHERE kind=$p0 AND scope=$p1",kind,scope);
        incomplete=group.ExecuteScalar() is string warning && warning!="";
        using var query=Sql(db,"SELECT id FROM items WHERE kind=$p0 AND scope=$p1",kind,scope);
        using var reader=query.ExecuteReader();
        var result=new HashSet<string>(StringComparer.Ordinal);
        while(reader.Read()){ct.ThrowIfCancellationRequested();result.Add(reader.GetString(0));}
        return result;
    }
    internal static string StudioCompareKey(Snapshot baseline,Subject item)
    {
        var id=VersionKey.StudioId(item);
        return baseline.Shared?PathKey(id):id;
    }
}