using Avalonia.Controls.Primitives;
using Avalonia.VisualTree;
using System.Runtime.CompilerServices;

namespace Godbert;

sealed record TableLayout(int[] Hidden,string[] Folded,Dictionary<int,double> Widths,int? FrozenThrough=null);
sealed record TableView(string Query,bool Raw,bool Sorted,bool Offsets,int Selected,int Current,
    int RowCount,int ColumnCount,double X,double Y,CellArea? Area,string Value);

sealed partial class TablesPage
{
    TableView? resume;
    bool restoring;
    int? frozenThrough;
    string layoutKey="";
    Dictionary<int,double> savedWidths=new();
    Field[] VisibleFields(Sheet model)
    {
        var fields=model.Fields.Where(f=>chosen==null||chosen.Contains(f.Column));
        return (sorted.IsChecked==true?fields.OrderBy(f=>f.Offset):fields).ToArray();
    }
    void LoadLayout(Sheet model)
    {
        grid.Columns.Clear();
        columns=[];
        layoutKey=model.Name+"/"+VersionStore.Layout(S,model.Name).Fingerprint;
        var layout=W.Pref.TableLayouts.GetValueOrDefault(layoutKey);
        frozenThrough=layout?.FrozenThrough;
        savedWidths=layout==null?new():new(layout.Widths);
        collapsed.Clear();
        if(layout!=null)collapsed.UnionWith(layout.Folded);
        chosen=layout is {Hidden.Length:>0}?model.Fields.Select(f=>f.Column).Except(layout.Hidden).ToHashSet():null;
        if(chosen?.Count==0)chosen=null;
    }
    void RememberWidths()
    {
        for(int i=0;i<grid.Columns.Count&&i<=columns.Length&&i<defaultWidths.Count;i++){
            if(i>0&&columns[i-1].Folded)continue;
            int key=i==0?-1:columns[i-1].Field.Column;
            double size=grid.Columns[i].Width.Value;
            if(double.IsFinite(size)&&size>0&&Math.Abs(size-defaultWidths[i])>0.1){
                savedWidths[key]=size;
                defaultWidths[i]=size;
            }
        }
    }
    readonly List<double> defaultWidths=[];
    DataGridLength InitialWidth(int id,double fallback)
    {
        double width=savedWidths.GetValueOrDefault(id,fallback);
        defaultWidths.Add(width);
        return new DataGridLength(width);
    }
    void SaveLayout()
    {
        if(sheet==null||layoutKey.Length==0)return;
        RememberWidths();
        var hidden=chosen==null?[]:sheet.Fields.Select(f=>f.Column).Except(chosen).ToArray();
        var existing=W.Pref.TableLayouts.GetValueOrDefault(layoutKey);
        if(hidden.Length==0&&collapsed.Count==0&&savedWidths.Count==0&&frozenThrough==null){
            if(!W.Pref.TableLayouts.Remove(layoutKey))return;
        }else{
            if(existing!=null&&existing.FrozenThrough==frozenThrough&&hidden.SequenceEqual(existing.Hidden)&&collapsed.SetEquals(existing.Folded)
                &&savedWidths.Count==existing.Widths.Count&&savedWidths.All(x=>existing.Widths.GetValueOrDefault(x.Key)==x.Value))return;
            W.Pref.TableLayouts[layoutKey]=new(hidden,collapsed.ToArray(),new(savedWidths),frozenThrough);
        }
        W.Pref.Save();
    }
    ScrollBar? Bar(Orientation direction)=>grid.GetVisualDescendants().OfType<ScrollBar>().FirstOrDefault(b=>b.Orientation==direction);
    internal TableView CaptureView()=>new(query.Text??"",rawMode,sorted.IsChecked==true,offsets.IsChecked==true,
        grid.SelectedIndex,grid.CurrentColumn?.DisplayIndex??0,items.Count,grid.Columns.Count,
        Bar(Orientation.Horizontal)?.Value??0,Bar(Orientation.Vertical)?.Value??0,area,inspect.Text??"");

    // Avalonia DataGrid 12.1 listens to Scroll, not ValueChanged. Replay a thumb move
    // after layout so fractional offsets survive both row and column virtualization.
    [UnsafeAccessor(UnsafeAccessorKind.Method,Name="OnScroll")]
    static extern void NotifyScroll(ScrollBar bar,ScrollEventType type);
    void RestoreView(TableView view)
    {
        var source=items;
        if(view.Selected>=0&&view.Selected<items.Count)grid.SelectedIndex=view.Selected;
        if(view.Current>=0&&view.Current<grid.Columns.Count&&grid.SelectedIndex>=0)
            grid.CurrentColumn=grid.Columns[view.Current];
        area=view.Area;inspect.Text=view.Value;
        Dispatcher.UIThread.Post(()=>{
            if(Lifetime.IsCancellationRequested||grid.ItemsSource!=source)return;
            void Set(Orientation direction,double offset){
                if(Bar(direction) is not {} bar)return;
                bar.Value=Math.Clamp(offset,bar.Minimum,bar.Maximum);
                NotifyScroll(bar,ScrollEventType.ThumbTrack);
            }
            try{Set(Orientation.Horizontal,view.X);Set(Orientation.Vertical,view.Y);}
            catch(MissingMethodException){grid.ScrollIntoView(grid.SelectedItem,grid.CurrentColumn);}
            PaintArea();
        },DispatcherPriority.Background);
    }
}
