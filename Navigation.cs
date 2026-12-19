namespace Godbert;

static class Glyph
{
    static readonly FontFamily Icons=new("avares://Godbert/Assets#Font Awesome 6 Free Solid");
    public static TextBlock Symbol(string code,int size=16)
    {
        var text=new TextBlock{Text=code,FontWeight=FontWeight.Black,FontSize=size,
            VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=HorizontalAlignment.Center};
        text.FontFamily=Icons;
        return text;
    }
    public static void Set(Button button,string code,string hint)
    {
        button.Content=Symbol(code);
        button.Width=button.Height=32;
        button.Padding=new(0);
        button.HorizontalContentAlignment=HorizontalAlignment.Center;
        button.VerticalContentAlignment=VerticalAlignment.Center;
        ToolTip.SetTip(button,hint);
        Avalonia.Automation.AutomationProperties.SetName(button,hint);
    }
    public static Button Button(string code,string hint,Action click)
    {
        var button=Btn("",click);
        Set(button,code,hint);
        return button;
    }
}

sealed partial class Shell
{
    internal readonly ContentControl Comparison=new(){HorizontalContentAlignment=HorizontalAlignment.Right};
    readonly string[] captions=["Data","Icons","Maps","3D studio","Explorer","Definitions","Workspace","","Review Center","Versions"];
    readonly string[] symbols=["\uF0CE","\uF03E","\uF279","\uF1B2","\uF07C","\uF121","\uF013","","\uF0AE","\uF1DA"];
    sealed record Route(int Id,string? Target,int? Key,Asset? Asset,VersionKey? Focus,VersionSelection? Filter,TableView? View=null);
    sealed record SavedPage(Route Route,Page Page,object? Comparison,object? Tools,string? Status);
    readonly Dictionary<int,SavedPage> savedPages=[];
    void ClearPages()
    {
        foreach(var entry in savedPages.Values)entry.Page.Dispose();
        savedPages.Clear();
    }
    readonly Stack<Route> history=[],future=[];
    Route? route;
    Route Capture()
    {
        var here=route!;
        if(current is TablesPage t){
            var (name,key)=t.Location;
            return here with{Target=name,Key=key,View=t.CaptureView()};
        }
        if(current is StudioPage studio&&here.Target==null)return here with{Focus=studio.Location};
        if(current is IconsPage icons&&icons.SelectedIcon>=0)return here with{Target=icons.SelectedIcon.ToString()};
        if(current is MapsPage maps)return here with{Key=maps.CurrentKey};
        if(current is ExplorerPage files&&files.CurrentPath is {} path)return here with{Target=path};
        return here;
    }
    void ResetHistory(){history.Clear();future.Clear();route=null;}
    void Travel(int step)
    {
        if(opening)return;
        if(current is ExplorerPage explorer&&explorer.TravelReference(step))return;
        if((step<0?history:future).TryPeek(out var to))Navigate(to.Id,to.Target,to.Key,to.Asset,to.Focus,to.Filter,step);
    }
    internal void UpdateArrows()
    {
        back.IsEnabled=history.Count>0||current is ExplorerPage {CanBack:true};
        forward.IsEnabled=future.Count>0||current is ExplorerPage {CanForward:true};
    }

    Grid LayoutShell(Grid body)
    {
        using var stream=typeof(Shell).Assembly.GetManifestResourceStream("Godbert.ico")!;
        Icon=new WindowIcon(stream);
        stream.Position=0;
        var logo=new Image{Source=new Bitmap(stream),Stretch=Stretch.Uniform,HorizontalAlignment=HorizontalAlignment.Center};
        var word=Label("Godbert",23,Gold);
        word.HorizontalAlignment=HorizontalAlignment.Center;
        var brand=Col(logo,word);
        brand.Margin=new(0,0,0,10);
        nav.Spacing=4;
        foreach(int id in Enumerable.Range(0,captions.Length).Where(i=>captions[i]!="")){
            var button=Btn("",()=>Navigate(id,sidebar:true));
            button.HorizontalAlignment=HorizontalAlignment.Stretch;
            button.Height=39;
            button.Padding=new(6,0);
            ToolTip.SetTip(button,captions[id]);
            Avalonia.Automation.AutomationProperties.SetName(button,captions[id]);
            menu.Add(id,button);nav.Children.Add(button);
        }
        var selectors=Col(Label("GAME CLIENT",11,Muted),clients,Label("LANGUAGE",11,Muted),languages);
        var spawn=Glyph.Button("\uF24D","New window",()=>new Shell().Show());
        var toggle=new Button();
        var stamp=typeof(Shell).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyMetadataAttribute),false)
            .Cast<System.Reflection.AssemblyMetadataAttribute>().Single(x=>x.Key=="GodbertBuilt").Value!;
        var version=Label(stamp,12,Muted);
        ToolTip.SetTip(version,"Built 20"+stamp[..2]+"-"+stamp[2..4]+"-"+stamp[4..6]+" "+stamp[7..9]+":"+stamp[9..]);
        var buttons=Row(spawn,ThemeButton(),toggle);
        var left=Card(V("Auto,*,Auto",brand,new ScrollViewer{Content=nav},Col(selectors,buttons,version)),12);
        var layout=H("192,*",left,body);
        layout.Background=CanvasBg;
        void Apply()
        {
            bool small=Pref.CompactSidebar;
            version.Text=small?stamp.Replace("-","\n"):stamp;
            version.FontSize=small?9:12;
            layout.ColumnDefinitions[0].Width=new GridLength(small?58:192);
            left.Padding=new(small?7:12);
            logo.Width=logo.Height=small?35:62;
            selectors.IsVisible=word.IsVisible=!small;
            buttons.Orientation=small?Orientation.Vertical:Orientation.Horizontal;
            buttons.HorizontalAlignment=small?HorizontalAlignment.Center:HorizontalAlignment.Stretch;
            Glyph.Set(toggle,small?"\uF054":"\uF053",small?"Expand sidebar":"Collapse sidebar");
            foreach(var (id,b) in menu){
                var glyph=Glyph.Symbol(symbols[id],15);
                b.HorizontalContentAlignment=small?HorizontalAlignment.Center:HorizontalAlignment.Left;
                b.Content=small?glyph:Row(glyph,new TextBlock{Text=captions[id],FontSize=14,VerticalAlignment=VerticalAlignment.Center});
            }
        }
        toggle.Click+=(_,_)=>{Pref.CompactSidebar=!Pref.CompactSidebar;Apply();Pref.Save();};
        Apply();
        return layout;
    }
}
