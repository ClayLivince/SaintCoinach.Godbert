using Avalonia.Controls.Templates;

namespace Godbert;

sealed record Part(string Title, Func<IEnumerable<Part>>? Children=null, Asset? File=null, string? Link=null, ArraySegment<Asset>? Range=null)
{
    public static Part FromNode(AssetNode node) => new(node.Title,
        node.Children is null ? null : () => node.Children().Select(FromNode), Link: node.Link);

    public static IEnumerable<Part> Pages(int count,Func<int,Part> item,int start=0)
    {
        if(count<0||count>3000000) throw new InvalidDataException("Invalid item count");
        int width=count<=256?1:count<=65536?256:65536;
        for(int i=start;i<start+count;i+=width)
        {
            int first=i,n=Math.Min(width,start+count-i);
            yield return width==1?item(i):new($"[{i:N0} – {i+n-1:N0}]",()=>Pages(n,item,first));
        }
    }

    // Paths are sorted in Asset.List. Keep slices into the source array, not a control per file.
    public static IEnumerable<Part> Folders(Asset[] files,int start,int end,int offset)
    {
        var folders=new List<Part>();
        var leaves=new List<int>();
        for(int i=start;i<end;)
        {
            int first=i;
            string path=files[i].Path;
            int slash=path.IndexOf('/',offset);
            if(slash<0){ leaves.Add(i++);continue; }
            if(offset==0 && path[0]=='~')
            {
                folders.Add(new($"Unknown folders   ({end-i:N0})",()=>Folders(files,first,end,1),
                    Range:new ArraySegment<Asset>(files,first,end-first)));
                break;
            }
            string prefix=path[..(slash+1)];
            int lo=i+1,hi=end;
            while(lo<hi)
            {
                int mid=lo+(hi-lo)/2;
                if(files[mid].Path.StartsWith(prefix,StringComparison.OrdinalIgnoreCase))lo=mid+1;
                else hi=mid;
            }
            int last=lo;
            string title=path[offset..slash];
            if(title.StartsWith('~'))title="Hash "+title[1..];
            folders.Add(new($"{title}    ({last-first:N0})",()=>Folders(files,first,last,slash+1),
                Range:new ArraySegment<Asset>(files,first,last-first)));
            i=last;
        }
        var groups=folders.Count<=1024?folders:Pages(folders.Count,i=>folders[i]);
        return groups.Concat(Pages(leaves.Count,j=>{
            var asset=files[leaves[j]];
            return new Part(asset.Path[offset..],File:asset);
        }));
    }
}

// Flatten only expanded rows so the ListBox keeps virtualizing deep trees.
sealed class Outline : ListBox
{
    protected override Type StyleKeyOverride=>typeof(ListBox);
    sealed class Line(Part part,int depth)
    {
        public readonly Part Part=part;
        public readonly int Depth=depth;
        public bool Open;
        public override string ToString()=>Part.Title;
    }
    readonly List<Line> rows=[];
    public Part? Current=>(SelectedItem as Line)?.Part;
    public Outline(Action<Part> activate)
    {
        ItemTemplate=new FuncDataTemplate<Line>((line,_)=>
        {
            if(line==null)return null;
            var item=line.Part;
            var text=Label((item.Children!=null?(line.Open?"▾  ":"▸  "):item.Link!=null?"↗  ":"    ")+item.Title,13,
                item.Children!=null||item.Link!=null?Accent:Ink);
            text.Margin=new Thickness(Math.Min(240,line.Depth*15),2,0,2);
            ToolTip.SetTip(text,item.File?.Path??item.Title);
            return text;
        });
        Tapped+=(_,e)=>{
            if(e.Source is not Control source || source.DataContext is not Line row)return;
            int i=rows.IndexOf(row);
            if(i>=0) Toggle(i);
        };
        KeyDown+=(_,e)=>{
            if(SelectedItem is not Line line)return;
            if(e.Key is Key.Enter or Key.Space || e.Key==Key.Right&&!line.Open || e.Key==Key.Left&&line.Open)
            { Toggle(SelectedIndex);e.Handled=true; }
        };
        SelectionChanged+=(_,_)=>{if(Current is {} part && (part.File!=null||part.Range!=null)) activate(part);};
        invoke=Toggle;
        void Toggle(int index)
        {
            if(index<0 || index>=rows.Count)return;
            var row=rows[index];
            if(row.Part.Children==null)
            {
                if(row.Part.Link!=null)activate(row.Part);
                return;
            }
            if(row.Open)
            {
                int last=index+1;
                while(last<rows.Count&&rows[last].Depth>row.Depth)last++;
                rows.RemoveRange(index+1,last-index-1);
            }
            else
            {
                try
                {
                    var added=row.Part.Children().Select(p=>new Line(p,row.Depth+1)).ToArray();
                    rows.InsertRange(index+1,added);
                }
                catch(Exception ex) when(ex is not OutOfMemoryException)
                { rows.Insert(index+1,new Line(new Part("Cannot read section: "+ex.Message),row.Depth+1)); }
            }
            row.Open=!row.Open;
            ItemsSource=rows.ToArray();
            SelectedIndex=index;
            ScrollIntoView(row);
        }
    }
    readonly Action<int> invoke;
    internal void ToggleRow(int index)=>invoke(index);
    public void Reset(IEnumerable<Part> parts)
    {
        rows.Clear();
        rows.AddRange(parts.Select(p=>new Line(p,0)));
        ItemsSource=rows.ToArray();
    }
}
