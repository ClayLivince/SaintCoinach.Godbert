using Avalonia.Controls.Templates;
namespace Godbert;

sealed partial class IconsPage
{
    readonly ComboBox iconLanguage=new(){MinWidth=115};
    readonly CheckBox localized=new(){Content="Localized only"};
    readonly InlineDiff diff;
    Dictionary<Language,HashSet<int>> catalog=[];
    Dictionary<string,int> additions=[];
    HashSet<string>? oldSets,oldIcons;
    bool indexing=true,onlyStars;
    int revision;
    Language SelectedLanguage=>iconLanguage.SelectedItem is Language lang?lang:S.Lang;
    static string SetOf(int id)=>$"{id/1000:D3}000";
    bool IsNew(int id)=>oldIcons!=null&&!oldIcons.Contains(id.ToString());
    static readonly IBrush Added=ColorOf("#2446CA85");

    internal int[] CatalogIds(Language language,bool localizedOnly,string? scope=null)
    {
        var local=catalog.GetValueOrDefault(language);
        var common=catalog.GetValueOrDefault(Language.None);
        int group=int.TryParse(scope,out var key)?key/1000:-1;
        return ids.Where(id=>(group<0||id/1000==group)&&
            (local?.Contains(id)==true||!localizedOnly&&common?.Contains(id)==true)).ToArray();
    }
    async Task Compare()
    {
        if(indexing)return;
        int ticket=++revision;
        var before=diff.Baseline;
        var token=Lifetime.Token;
        var language=SelectedLanguage;
        bool only=localized.IsChecked==true;
        var mode=diff.Mode;
        var result=await Task.Run(()=>{
            bool incomplete=false;
            var previous=before==null||before.Info.TablesOnly?null:VersionStore.Ids(before,"Icons","Icon",token,out incomplete);
            var priorSets=previous==null?null:VersionStore.Ids(before!,"Icon sets","Set",token,out _);
            var current=CatalogIds(language,only);
            var counts=current.Where(id=>previous!=null&&!previous.Contains(id.ToString()))
                .GroupBy(SetOf).ToDictionary(g=>g.Key,g=>g.Count());
            var matches=mode switch{
                1=>current.Where(id=>previous!=null&&!previous.Contains(id.ToString())).ToArray(),
                2=>current.Where(id=>priorSets!=null&&!priorSets.Contains(SetOf(id))).ToArray(),
                _=>current
            };
            return (matches,previous,priorSets,counts,incomplete);
        },token);
        if(ticket!=revision||token.IsCancellationRequested)return;
        (visibleIds,oldIcons,oldSets,additions,_)=result;
        allowed=visibleIds.ToHashSet();
        sets=visibleIds.Select(SetOf).Distinct().Where(k=>Included("Icon sets","Set",k)).ToArray();
        ListSets();
        if(picked>=0&&!allowed.Contains(picked))ChangeSet();
        else if(picked>=0)Pick(picked);
        Filter();
        diff.Status("",result.incomplete||before?.Info.TablesOnly==true);
    }

    ContextMenu SetMenu(string? key)
    {
        var items=new List<MenuItem>();
        void Add(string title,string scope,bool high){
            var action=new MenuItem{Header=title};
            action.Click+=(_,_)=>Run(()=>Export(true,resolution:high,scope:scope));
            items.Add(action);
        }
        if(key!=null){
            var edit=new MenuItem{Header="Set remark"};
            edit.Click+=(_,_)=>Run(()=>EditRemark(key));
            items.Add(edit);
            Add("Export this set",key,false);
            Add("Export this set (Hr1)",key,true);
        }
        Add("Export all icons","All sets",false);
        Add("Export all icons (Hr1)","All sets",true);
        return new ContextMenu{ItemsSource=items};
    }
    Control SetPanel()
    {
        var stars=new Button{Foreground=Muted};
        Glyph.Set(stars,"\uF005","Show starred sets");
        stars.Click+=(_,_)=>{
            onlyStars=!onlyStars;
            stars.Foreground=onlyStars?Gold:Muted;
            stars.Background=onlyStars?NavActive:Brushes.Transparent;
            ToolTip.SetTip(stars,onlyStars?"Show all sets":"Show starred sets");
            ListSets();Filter();
        };
        ScrollViewer.SetAllowAutoHide(groups,false);
        groups.Classes.Add("iconSets");
        groups.ItemTemplate=new FuncDataTemplate<string>((key,_)=>{
            if(key==null||key=="All sets")return new Border{Padding=new(27,5),Background=Brushes.Transparent,ContextMenu=SetMenu(null),Child=Label("All sets",14)};
            var saved=W.Pref.StarredIconSets.Contains(key);
            var star=new Button();
            Glyph.Set(star,"\uF005",saved?"Unstar set":"Star set");
            star.Content=Glyph.Symbol("\uF005",12);
            star.Width=18;star.Height=20;star.IsVisible=saved;
            star.Background=Brushes.Transparent;star.Foreground=saved?Gold:Muted;
            var n=additions.GetValueOrDefault(key);
            var line=H("18,*,Auto",star,Label(key,14),Label(n>0?$"+{n:N0}":"",12,ColorOf("#77E5AC")));
            line.ColumnSpacing=4;
            var remark=Remark(key);
            var desc=Label(remark,12,Muted);
            desc.Margin=new(22,0,0,0);
            desc.TextWrapping=TextWrapping.NoWrap;
            desc.TextTrimming=TextTrimming.CharacterEllipsis;
            ToolTip.SetTip(desc,remark);
            desc.IsVisible=remark.Length>0;
            var content=V("20,16",line,desc);content.RowSpacing=0;
            var row=new Border{Child=content,Padding=new(5,5),Background=oldSets!=null&&!oldSets.Contains(key)?Added:Brushes.Transparent};
            row.PointerEntered+=(_,_)=>star.IsVisible=true;
            row.PointerExited+=(_,_)=>star.IsVisible=saved;
            star.Click+=(_,e)=>{
                e.Handled=true;
                if(!W.Pref.StarredIconSets.Remove(key))W.Pref.StarredIconSets.Add(key);
                W.Pref.Save();ListSets();if(onlyStars)Filter();
            };
            row.ContextMenu=SetMenu(key);
            return row;
        });
        return Card(V("Auto,Auto,*",Label("ICON SETS",12,Accent),H("*,Auto",setSearch,stars),groups),8);
    }
    async Task EditRemark(string key)
    {
        var input=Input("Set remark",Remark(key));
        var dialog=new Window{Title="Set remark · "+key,Width=420,SizeToContent=SizeToContent.Height,
            WindowStartupLocation=WindowStartupLocation.CenterOwner,Background=CanvasBg};
        dialog.Content=Card(Col(input,Row(Btn("Save",()=>dialog.Close(true),true),Btn("Cancel",()=>dialog.Close(false)))));
        Enter(input,()=>dialog.Close(true));
        if(!await dialog.ShowDialog<bool>(W))return;
        W.Pref.Notes[(int.Parse(key)/1000).ToString()]=input.Text?.Trim()??"";
        W.Pref.Save();ListSets();Filter();
    }
    Task OpenPreview(int id)=>ShowIcon(id,hq.IsChecked==true,filtered,SelectedLanguage,next=>{
        SelectTile(next,KeyModifiers.None);
        var i=Array.IndexOf(filtered,next);
        if(i>=0)list.ScrollIntoView(i/columns);
    });
}
