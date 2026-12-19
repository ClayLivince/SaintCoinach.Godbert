using Avalonia.VisualTree;
using Avalonia.LogicalTree;
using SaintCoinach.Imaging;
namespace Godbert;

static class Checks
{
    static async Task CheckNavigation(Shell w,string scratch,Action<string> log)
    {
        IEnumerable<T> All<T>() where T:Control=>w.GetVisualDescendants().OfType<T>();
        async Task Until(Func<bool> condition,string name){
            for(int j=0;j<400;j++){await Task.Delay(65);if(condition()){log(name+" OK");return;}}
            throw new Exception(name+" "+string.Join(" ",All<TextBlock>().TakeLast(4).Select(t=>t.Text)));
        }
        void Click(Button button){
            if(!button.IsEnabled)throw new Exception("Disabled: "+ToolTip.GetTip(button));
            button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        }
        void Tip(string name)=>Click(All<Button>().First(b=>ToolTip.GetTip(b) as string==name));
        async Task Shot(string name){
            await Task.Delay(450);
            using var image=new RenderTargetBitmap(new PixelSize((int)w.Bounds.Width,(int)w.Bounds.Height));
            image.Render(w);image.Save(Path.Combine(scratch,name+".png"),new PngBitmapEncoderOptions());
        }
        await Until(()=>All<DataGrid>().Any(g=>g.Columns.Count>2),"Data");
        var layout=VersionStore.Layout(w.Data,"Item");
        if(layout.Fingerprint!=VersionStore.DecodeLayout("Item",VersionStore.EncodeLayout(layout)).Fingerprint)throw new Exception("Layout round trip");
        var mode=All<ComboBox>().First(c=>c.Items.Cast<object>().Contains("All data"));
        mode.SelectedItem="All data";
        if(w.Data.Partial){
            await Until(()=>w.ActiveTables?.AddedColumns.Length>=3,"New Item columns");
            log("New Item columns "+string.Join(",",w.ActiveTables!.AddedColumns));
            var table=All<DataGrid>().Single();
            while(table.Columns.Count<95){
                int count=table.Columns.Count;
                table.ScrollIntoView(table.ItemsSource!.Cast<object>().First(),table.Columns.Last());
                await Until(()=>table.Columns.Count>count,"More columns");
            }
            table.ScrollIntoView(table.ItemsSource!.Cast<object>().First(),table.Columns[w.ActiveTables.AddedColumns[0]+1]);
            await Shot("bench-columns");
            mode.SelectedItem="New sheets";
            await Until(()=>All<ListBox>().Any(l=>l.ItemCount>0&&l.ItemCount<500),"New sheets");
            await Shot("bench-sheets");
            w.Navigate(1);
            await Until(()=>All<ListBox>().Any(l=>l.Items.Contains("783000")),"Benchmark icon sets");
            var modes=All<ComboBox>().First(c=>c.Items.Contains("New icons"));
            modes.SelectedItem="New sets";
            await Until(()=>All<ListBox>().Any(l=>l.ItemCount==2&&l.Items.Contains("783000")),"New icon set");
            await Shot("icon-new-sets");
            modes.SelectedItem="New icons";
            await Until(()=>All<ListBox>().Any(l=>l.ItemCount>2&&l.Items.Contains("783000")),"Sets with additions");
            foreach(var lang in new[]{Language.English,Language.Japanese,Language.ChineseSimplified}){
                var variant=IconHelper.LoadIcon(w.Data.Packs,lang,126001,false,false,128,CancellationToken.None);
                if(!variant.Info.Contains("/"+lang.GetCode()+"/"))throw new Exception(variant.Info);
                log(variant.Info);
            }
            return;
        }
        await Until(()=>All<DataGrid>().Any(g=>g.SelectedItem is GridRow r&&r.Key.Row==500),"First difference");
        await Until(()=>All<TextBlock>().Any(t=>t.Text=="+47,801"),"Added count");
        await Until(()=>All<DataGridRow>().Any(r=>r.DataContext is GridRow row&&row.Key.Row==500),"Scrolled to row");
        await Shot("compare-data");
        var sheets=All<ListBox>().First(l=>l.Items.Contains("Item"));
        int before=sheets.ItemCount;
        mode.SelectedItem="New rows";
        await Until(()=>sheets.ItemCount>0&&sheets.ItemCount<before&&sheets.Items.Contains("Item")
            &&All<TextBlock>().Any(t=>t.Text=="52,801 rows"),"New rows filters only the sheet list");
        mode.SelectedItem="All data";
        await Until(()=>sheets.ItemCount==before&&All<DataGridColumnHeader>().Any(h=>h.Content as string=="Singular"),"All sheets");
        var light=Avalonia.Styling.ThemeVariant.Light;
        if(w.ActualThemeVariant!=light)Tip("Switch to light theme");
        await Until(()=>w.ActualThemeVariant==light,"Light theme");
        var star=All<Button>().First(b=>ToolTip.GetTip(b) as string=="Star sheet"&&b.DataContext as string=="Item");
        if(sheets.Items.Cast<string>().SkipWhile(n=>!n.Contains('/')).Any(n=>!n.Contains('/')))throw new Exception("Folder ordering");
        Click(star);
        if(sheets.Items[0] as string!="Item")throw new Exception("Sheet star ordering");
        Tip("Show starred sheets");
        await Until(()=>sheets.ItemCount==1&&sheets.Items.Contains("Item"),"Star filter");
        await Shot("light-data");
        Tip("Remove star");
        await Until(()=>sheets.ItemCount==0,"Unstar");
        Tip("Show all sheets");
        Tip("Switch to dark theme");
        await Until(()=>w.ActualThemeVariant!=light,"Dark theme");
        var mouse=new Pointer(25,PointerType.Mouse,true);
        async Task Press(string title,KeyModifiers modifiers=KeyModifiers.None,bool right=false,int delay=15){
            var h=All<DataGridColumnHeader>().First(h=>h.Content as string==title);
            var point=h.TranslatePoint(new Point(22,12),w)!.Value;
            h.RaiseEvent(new PointerPressedEventArgs(h,mouse,w,point,1,
                new PointerPointProperties(right?RawInputModifiers.RightMouseButton:RawInputModifiers.LeftMouseButton,
                    right?PointerUpdateKind.RightButtonPressed:PointerUpdateKind.LeftButtonPressed),modifiers,1));
            await Task.Delay(delay);
            h.RaiseEvent(new PointerReleasedEventArgs(h,mouse,w,point,2,new PointerPointProperties(),modifiers,right?MouseButton.Right:MouseButton.Left));
        }
        int Marked()=>All<DataGridColumnHeader>().Count(h=>h.Background==NavActive);
        await Press("Singular");
        await Press("Adjective",KeyModifiers.Control);
        await Until(()=>Marked()==2,"Ctrl selection");
        await Press("Plural",delay:550);
        await Until(()=>Marked()==3,"Hold selection");
        await Press("PossessivePronoun");
        await Press("Singular",KeyModifiers.Shift);
        await Until(()=>Marked()==4,"Shift selection");
        await Press("Singular",right:true);
        await Until(()=>All<DataGridColumnHeader>().Any(h=>h.ContextMenu?.IsOpen==true),"Header menu");
        await Shot("selected-columns");
        var menu=All<DataGridColumnHeader>().First(h=>h.ContextMenu?.IsOpen==true).ContextMenu!;
        var hide=(MenuItem)menu.Items[0]!;
        hide.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
        menu.Close();
        await Until(()=>All<DataGrid>().Any(g=>g.Columns.Count>1&&g.Columns[1].Header as string=="StartsWithVowel"),"Hide selected");
        await Press("StartsWithVowel",right:true);
        menu=All<DataGridColumnHeader>().First(h=>h.ContextMenu?.IsOpen==true).ContextMenu!;
        ((MenuItem)menu.Items[1]!).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
        menu.Close();
        await Until(()=>All<DataGrid>().Any(g=>g.Columns.Count>1&&g.Columns[1].Header as string=="Singular"),"Restore columns");
        var grid=All<DataGrid>().First();
        grid.ScrollIntoView(grid.ItemsSource!.Cast<GridRow>().ElementAt(497),grid.Columns[0]);
        await Until(()=>All<Grid>().Any(g=>g.Tag is CellPoint p&&p==new CellPoint(497,0)),"Drag start visible");
        Grid CellAt(int row,int column)=>All<Grid>().First(g=>g.Tag is CellPoint p&&p==new CellPoint(row,column));
        var a=CellAt(497,0);
        var z=CellAt(499,3);
        var begin=a.TranslatePoint(new Point(12,12),w)!.Value;
        var finish=z.TranslatePoint(new Point(12,12),w)!.Value;
        var held=new PointerPointProperties(RawInputModifiers.LeftMouseButton,PointerUpdateKind.LeftButtonPressed);
        a.RaiseEvent(new PointerPressedEventArgs(a,mouse,w,begin,1,held,KeyModifiers.None,1));
        z.RaiseEvent(new PointerEventArgs(InputElement.PointerMovedEvent,z,mouse,w,finish,2,held,KeyModifiers.None));
        z.RaiseEvent(new PointerReleasedEventArgs(z,mouse,w,finish,3,new PointerPointProperties(),KeyModifiers.None,MouseButton.Left));
        var data=await w.ActiveTables!.SelectedText();
        var lines=data.Split("\r\n");
        if(lines.Length!=3||lines.Any(line=>line.Split('\t').Length!=4)||!lines[0].StartsWith("497\t"))
            throw new Exception("Selection text: "+data);
        log("Drag and TSV 3x4 OK");
        await Shot("grid-area");
        var divider=All<DataGridColumnHeader>().First(h=>h.Content as string=="Adjective");
        var line=divider.TranslatePoint(new Point(divider.Bounds.Width-1,12),w)!.Value;
        divider.RaiseEvent(new PointerPressedEventArgs(divider,mouse,w,line,5,held,KeyModifiers.None,2));
        await Until(()=>Math.Abs(grid.Columns[2].ActualWidth-170)>1,"Fit to content");
        await Press("Adjective",right:true);
        menu=All<DataGridColumnHeader>().First(h=>h.ContextMenu?.IsOpen==true).ContextMenu!;
        ((MenuItem)menu.Items[2]!).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
        menu.Close();
        await Until(()=>grid.FrozenColumnCount==3,"Freeze to column");
        var beforeDrag=w.ActiveTables.CaptureView();
        var edge=grid.TranslatePoint(new Point(grid.Bounds.Width+2,grid.Bounds.Height+2),w)!.Value;
        a.RaiseEvent(new PointerPressedEventArgs(a,mouse,w,begin,6,held,KeyModifiers.None,1));
        grid.RaiseEvent(new PointerEventArgs(InputElement.PointerMovedEvent,grid,mouse,w,edge,7,held,KeyModifiers.None));
        await Until(()=>w.ActiveTables.CaptureView() is {} v&&v.X>beforeDrag.X&&v.Y>beforeDrag.Y&&v.Area?.End.Row>499,"Diagonal edge drag");
        await Until(()=>w.ActiveTables.CaptureView() is {} extended&&extended.RowCount>beforeDrag.RowCount
            &&extended.Area?.End.Row>=beforeDrag.RowCount,"Drag past loaded rows");
        grid.RaiseEvent(new PointerReleasedEventArgs(grid,mouse,w,edge,8,new PointerPointProperties(),KeyModifiers.None,MouseButton.Left));
        grid.Columns[1].Width=new DataGridLength(223);
        var visible=grid.ItemsSource!.Cast<GridRow>().ElementAt(212);
        grid.SelectedItem=visible;
        grid.CurrentColumn=grid.Columns[14];
        grid.ScrollIntoView(visible,grid.Columns[14]);
        await Task.Delay(450);
        var saved=w.ActiveTables!.CaptureView();
        if(saved.X<=0||saved.Y<=0)throw new Exception($"Scroll setup {saved}");
        log($"Offsets {saved.X} {saved.Y}");
        w.Jump("Achievement",7);
        await Until(()=>All<DataGrid>().Any(g=>g.SelectedItem is GridRow r&&r.Key.Row==7),"Jump to Achievement");
        Tip("Back (Alt+Left)");
        await Until(()=>w.ActiveTables?.CaptureView() is {} pos&&pos.Selected==212&&pos.Current==14
            &&Math.Abs(pos.X-saved.X)<2&&Math.Abs(pos.Y-saved.Y)<2,"Restore both offsets and cell");
        grid=All<DataGrid>().First();
        if(grid.FrozenColumnCount!=3)throw new Exception("Freeze lost");
        await Shot("frozen-grid");
        await Press("Singular",right:true);
        menu=All<DataGridColumnHeader>().First(h=>h.ContextMenu?.IsOpen==true).ContextMenu!;
        ((MenuItem)menu.Items[3]!).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
        menu.Close();
        await Until(()=>grid.FrozenColumnCount==1,"Unfreeze after back");
        if(Math.Abs(grid.Columns[1].ActualWidth-223)>1)throw new Exception("Column width");
        grid.ScrollIntoView(grid.SelectedItem,grid.Columns[1]);
        await Task.Delay(350);
        var head=All<DataGridColumnHeader>().First(h=>h.Content as string=="Singular");
        var eye=head.GetVisualDescendants().OfType<Button>().First();
        Click(eye);
        if(grid.Columns[1].Header as string!="Singular"||ToolTip.GetTip(eye) as string!="Cancel hiding")throw new Exception("Eye must defer");
        head.RaiseEvent(new PointerEventArgs(InputElement.PointerExitedEvent,head,mouse,w,default,1,new PointerPointProperties(),KeyModifiers.None));
        await Until(()=>grid.Columns.Count>1&&grid.Columns[1].Header as string=="Adjective","Hide on pointer exit");
        Tip("Collapse sidebar");
        Tip("Choose columns to display and search");
        await Until(()=>w.OwnedWindows.Any(),"Column picker");
        var dlg=w.OwnedWindows.Single();
        void DialogButton(string label)=>Click(dlg.GetVisualDescendants().OfType<Button>().First(b=>b.Content as string==label));
        DialogButton("Clear visible");await Task.Delay(200);
        dlg.GetVisualDescendants().OfType<CheckBox>().First().IsChecked=true;
        DialogButton("Apply");
        await Until(()=>All<DataGrid>().Any(g=>g.Columns.Count==2),"One column");
        await Shot("compact-data");
        w.Navigate(3);
        await Shot("compact-studio");
        Tip("Back (Alt+Left)");
        await Until(()=>All<DataGrid>().Any(g=>g.SelectedItem is GridRow r&&r.Key.Row==212),"Back");
        await Until(()=>All<DataGrid>().Any(g=>g.Columns.Count==2&&Math.Abs(g.Columns[1].ActualWidth-223)<1),"Persisted layout");
        Tip("Forward (Alt+Right)");
        await Until(()=>w.StudioTools.Content!=null,"Forward");
        Tip("Expand sidebar");
        Tip("Version history");
        await Until(()=>All<ComboBox>().Count(c=>c.SelectedItem is Snapshot)>=2,"Version header");
        w.Navigate(0,"Achievement",7);
        await Until(()=>All<DataGrid>().Any(g=>g.SelectedItem is GridRow r&&r.Key.Row==7),"New route");
        if(All<Button>().First(b=>ToolTip.GetTip(b) as string=="Forward (Alt+Right)").IsEnabled)throw new Exception("Forward history not cleared");
        w.Navigate(1);
        Border[] Tiles()=>All<Border>().Where(b=>b.Tag is int&&b.Classes.Contains("iconTile")).ToArray();
        await Until(()=>Tiles().Length>=7,"Icon tiles");
        var tiles=Tiles();
        void TileClick(int index,KeyModifiers modifiers){
            var tile=tiles[index];
            tile.RaiseEvent(new PointerPressedEventArgs(tile,mouse,w,default,9,held,modifiers,1));
        }
        TileClick(0,KeyModifiers.None);TileClick(2,KeyModifiers.Control);
        TileClick(5,KeyModifiers.Shift|KeyModifiers.Control);
        if(tiles.Count(t=>t.Background==NavActive)!=5)throw new Exception("Add icon range");
        TileClick(4,KeyModifiers.Shift);
        if(tiles.Count(t=>t.Background==NavActive)!=3)throw new Exception("Replace icon range");
        TileClick(3,KeyModifiers.Control);
        if(tiles.Count(t=>t.Background==NavActive)!=2)throw new Exception("Toggle icon");
        log("Icon selection OK");
        var image=tiles[2].GetVisualDescendants().OfType<Image>().First();
        void Tap(KeyModifiers modifiers)=>tiles[2].RaiseEvent(new TappedEventArgs(InputElement.DoubleTappedEvent,
            new PointerEventArgs(InputElement.PointerPressedEvent,image,mouse,w,default,10,held,modifiers)));
        Tap(KeyModifiers.Control);
        if(w.OwnedWindows.Any())throw new Exception("Modifier preview");
        Tap(KeyModifiers.None);
        await Until(()=>w.OwnedWindows.Any(x=>x.Title=="Icon "+tiles[2].Tag),"Icon page preview");
        var popup=w.OwnedWindows.Single();
        var nextIcon=popup.GetVisualDescendants().OfType<Button>().Single(b=>ToolTip.GetTip(b) as string=="Next icon");
        Click(nextIcon);
        await Until(()=>popup.Title=="Icon "+tiles[3].Tag,"Preview next");
        await Until(()=>popup.GetVisualDescendants().OfType<PictureViewport>().Any(v=>v.Children.OfType<Image>().Single().Source!=null),"Image loaded");
        var viewport=popup.GetVisualDescendants().OfType<PictureViewport>().Single();
        var small=viewport.Children.OfType<Image>().Single();
        if(viewport.Zoom!=1||Math.Abs(small.Width*popup.RenderScaling-((Bitmap)small.Source!).PixelSize.Width)>.1)
            throw new Exception("Initial zoom should use native pixels");
        popup.Width=712;popup.Height=563;
        await Until(()=>Math.Abs(w.Pref.IconWindowWidth-712)<1&&Math.Abs(w.Pref.IconWindowHeight-563)<1,"Remember preview size");
        popup.GetVisualDescendants().OfType<Slider>().Single().Value=175;
        await Until(()=>popup.GetVisualDescendants().OfType<TextBlock>().Any(t=>t.Text=="175%"),"Zoom");
        var frame=popup.GetVisualDescendants().OfType<Canvas>().Single(c=>c.Children.OfType<Image>().Any());
        var preview=frame.Children.OfType<Image>().Single();
        var center=frame.TranslatePoint(new Point(frame.Bounds.Width/2,frame.Bounds.Height/2),popup)!.Value;
        frame.RaiseEvent(new PointerWheelEventArgs(frame,mouse,popup,center,11,new PointerPointProperties(),KeyModifiers.None,new Vector(0,1)));
        if(popup.GetVisualDescendants().OfType<Slider>().Single().Value!=218.75)throw new Exception("Wheel zoom");
        var left=Canvas.GetLeft(preview);
        frame.RaiseEvent(new PointerPressedEventArgs(frame,mouse,popup,center,12,held,KeyModifiers.None,1));
        frame.RaiseEvent(new PointerEventArgs(InputElement.PointerMovedEvent,frame,mouse,popup,center+new Vector(23,14),13,held,KeyModifiers.None));
        frame.RaiseEvent(new PointerReleasedEventArgs(frame,mouse,popup,center,14,new PointerPointProperties(),KeyModifiers.None,MouseButton.Left));
        if(Math.Abs(Canvas.GetLeft(preview)-left-23)>0.01)throw new Exception("Pan");
        foreach(var key in new[]{Key.Left,Key.Right}){
            popup.RaiseEvent(new Avalonia.Input.KeyEventArgs{RoutedEvent=InputElement.KeyDownEvent,Key=key});
            await Until(()=>popup.Title=="Icon "+tiles[key==Key.Left?2:3].Tag&&preview.Source!=null,"Preview "+key);
        }
        popup.Close();
        if(w.Pref.Notes.GetValueOrDefault("1")!="Crafting & Gathering Action")throw new Exception("Remarks not imported");
        var sets=All<ListBox>().First(l=>l.Items.Contains("001000"));
        sets.SelectedItem="001000";
        await Until(()=>Tiles().Length>5,"First set");
        await Shot("icon-sets");
        if(sets.GetVisualDescendants().OfType<ListBoxItem>().Any(item=>item.Bounds.Height!=46))throw new Exception("Set height");
        var normalOnly=w.Data.Packs.InstalledVariants(SaintCoinach.IO.PackIdentifier.Get(IconHelper.PathFor(1)))
            .SelectMany(pack=>IconHelper.ScanPaths(pack,new[]{""},CancellationToken.None))
            .GroupBy(x=>x.Id).First(g=>g.Count()==1&&g.First().Path==IconHelper.PathFor(g.Key)).Key;
        var fallback=IconHelper.LoadIcon(w.Data.Packs,Language.None,normalOnly,true,false,0,CancellationToken.None,out bool loadedHigh);
        if(loadedHigh||!fallback.Info.StartsWith(IconHelper.PathFor(normalOnly)))throw new Exception("HR1 fallback");
        log("HR1 fallback OK "+fallback.Info);
        var checkLocalized=All<CheckBox>().First(c=>c.Content as string=="Localized only");
        checkLocalized.IsChecked=true;
        await Until(()=>!sets.Items.Contains("001000")&&sets.Items.Contains("120000"),"Localized sets");
        sets.SelectedItem="120000";
        await Until(()=>Tiles().Any(b=>b.Tag as int?==120001),"Chinese icon");
        var tex=IconHelper.LoadIcon(w.Data.Packs,Language.ChineseSimplified,120001,true,false,120,CancellationToken.None);
        if(!tex.Info.Contains("/chs/"))throw new Exception(tex.Info);
        log(tex.Info);
        var banner=Tiles().First(t=>t.Tag as int?==120001);
        banner.RaiseEvent(new TappedEventArgs(InputElement.DoubleTappedEvent,
            new PointerEventArgs(InputElement.PointerPressedEvent,banner,mouse,w,default,15,held,KeyModifiers.None)));
        await Until(()=>w.OwnedWindows.Any(x=>x.Title=="Icon 120001"),"Banner preview");
        var large=w.OwnedWindows.Single();
        large.GetVisualDescendants().OfType<CheckBox>().Single().IsChecked=true;
        var canvas=large.GetVisualDescendants().OfType<PictureViewport>().Single();
        var wide=canvas.Children.OfType<Image>().Single();
        await Until(()=>wide.Source is Bitmap bmp&&bmp.PixelSize.Width==2560&&canvas.Zoom<1
            &&Math.Abs(wide.Width-canvas.Bounds.Width)<1,"HR1 scaled to window");
        if(Math.Abs(large.Width-712)>1||Math.Abs(large.Height-563)>1||!large.GetVisualDescendants().OfType<Button>().Any(b=>b.Content as string=="Copy image"&&b.IsEnabled))
            throw new Exception("Preview size / clipboard control");
        large.Close();
        var viewer=All<ItemsControl>().First(c=>c.Classes.Contains("icons")).GetVisualDescendants().OfType<ScrollViewer>().First();
        viewer.Offset=new Vector(0,550);
        await Task.Delay(300);
        double y=viewer.Offset.Y;
        if(y<50)throw new Exception("Cannot scroll icons");
        var iconsView=w.Host.Content;
        w.Navigate(2,sidebar:true);
        await Until(()=>All<PictureViewport>().Any(v=>v.Children.OfType<Image>().Single().Source!=null),"Map image");
        var mapFrame=All<PictureViewport>().Single();
        double scale=mapFrame.Zoom;
        mapFrame.RaiseEvent(new PointerWheelEventArgs(mapFrame,mouse,w,default,20,new PointerPointProperties(),KeyModifiers.None,new Vector(0,1)));
        if(mapFrame.Zoom<=scale)throw new Exception("Map wheel zoom");
        w.Navigate(1,sidebar:true);
        await Task.Delay(400);
        log($"Icon offset {y} -> {viewer.Offset.Y}");
        if(w.Host.Content!=iconsView||sets.SelectedItem as string!="120000"||Math.Abs(viewer.Offset.Y-y)>1)throw new Exception("Icon restore");
        await Shot("icon-restored");
        log("Icons sidebar restore OK");
        var views=new Dictionary<int,object?>();
        foreach(int page in new[]{2,3,0,4,1}){
            w.Navigate(page,sidebar:true);await Task.Delay(300);
            views[page]=w.Host.Content;
            if(page==0&&w.ActiveTables?.Location.Item1!="Achievement")throw new Exception("Lost table");
        }
        foreach(int page in new[]{2,3,0,4,1}){
            w.Navigate(page,sidebar:true);await Task.Delay(180);
            if(views[page]==null||views[page]!=w.Host.Content)throw new Exception("Lost sidebar page "+page);
        }
        log("Five sidebar pages restored OK");
        sets.ScrollIntoView("120000");await Task.Delay(150);
        var setStar=sets.GetVisualDescendants().OfType<Button>().First(b=>b.DataContext as string=="120000");
        Click(setStar);
        if(sets.Items[0] as string!="120000")throw new Exception("Set star ordering");
        Tip("Show starred sets");
        await Until(()=>sets.ItemCount==2&&sets.Items.Contains("120000"),"Starred set filter");
        if(!Settings.Load().StarredIconSets.Contains("120000"))throw new Exception("Star not persisted");
        var setRow=sets.GetVisualDescendants().OfType<Border>().First(b=>b.DataContext as string=="120000"&&b.ContextMenu!=null);
        if(setRow.ContextMenu!.Items.Count!=5)throw new Exception("Set export commands");
        var scoped=w.ActiveIcons!.CatalogIds(Language.ChineseSimplified,false,"120000");
        var everything=w.ActiveIcons.CatalogIds(Language.ChineseSimplified,false,"All sets");
        if(!scoped.Contains(120001)||!everything.Contains(2565)||!everything.Where(i=>i/1000==120).SequenceEqual(scoped))
            throw new Exception("Export scope");
        log($"Export scope OK {scoped.Length} / {everything.Length}");
        ((MenuItem)setRow.ContextMenu!.Items[0]!).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
        await Until(()=>w.OwnedWindows.Count>0,"Remark dialog");
        var editor=w.OwnedWindows.Single();
        editor.GetVisualDescendants().OfType<TextBox>().Single().Text="My remark";
        Click(editor.GetVisualDescendants().OfType<Button>().First(b=>b.Content as string=="Save"));
        await Until(()=>Settings.Load().Notes.GetValueOrDefault("120")=="My remark","Remark override");
        w.Width=2600;
        await Until(()=>Tiles().FirstOrDefault()?.Parent is Grid row&&row.ColumnDefinitions.Count>16
            &&row.Children.Count==row.ColumnDefinitions.Count&&row.Bounds.Width>1600,"Wide icon grid");
        await Shot("icons-wide");
        var splits=All<GridSplitter>().Where(s=>s.IsVisible&&s.Parent is Grid g&&g.ColumnDefinitions.Count==5).ToArray();
        if(splits.Length!=2)throw new Exception("Icon splitters");
        foreach(var split in splits){
            var origin=split.TranslatePoint(new Point(3,45),w)!.Value;
            var dest=origin+new Vector(Grid.GetColumn(split)==1?34:-34,0);
            split.RaiseEvent(new PointerPressedEventArgs(split,mouse,w,origin,22,held,KeyModifiers.None,1));
            split.RaiseEvent(new PointerEventArgs(InputElement.PointerMovedEvent,split,mouse,w,dest,23,held,KeyModifiers.None));
            await Task.Delay(120);
            split.RaiseEvent(new PointerReleasedEventArgs(split,mouse,w,dest,24,new PointerPointProperties(),KeyModifiers.None,MouseButton.Left));
        }
        var widths=Settings.Load();
        log($"Icon widths {widths.IconSetsWidth} / {widths.IconPreviewWidth}");
        if(widths.IconSetsWidth<=230||widths.IconPreviewWidth<=300)throw new Exception("Resize icon sides");
    }
    internal static async Task Run(string root, string output)
    {
        File.WriteAllText(output, "Godbert checks\n");
        var database = Environment.GetCommandLineArgs().SkipWhile(a => a != "--check").Skip(3).FirstOrDefault() ?? "";
        bool assetsOnly=database=="--assets-only";
        bool explorerOnly=assetsOnly || database=="--explorer-only";
        if(explorerOnly) database="";
        string scratch = Path.Combine(Path.GetDirectoryName(output)!, "Godbert-checks");
        Directory.CreateDirectory(scratch);
        void Log(string s) => File.AppendAllText(output, s + Environment.NewLine);
        void Require(bool v, string message) { if (!v) throw new InvalidOperationException(message); }
        var token = CancellationToken.None;
        var settings=Settings.Load();
        async Task CheckEffects(Session session,byte[] bytes)
        {
            var fx=new Effect(session.Packs,bytes,token);
            float[] SampleFx(float seconds)
            {
                fx.Build(seconds,System.Numerics.Matrix4x4.Identity);
                return fx.Stream[..fx.Used].ToArray();
            }
            var frame=SampleFx(.125f);
            Require(frame.Length>0&&!frame.SequenceEqual(SampleFx(.015f))&&frame.SequenceEqual(SampleFx(.125f)),"AVFX frame/seek");
            var meshFx=new Effect(session.Packs,session.Packs.GetFile("vfx/ws/wsw_fastblade/eff/wsw_fast1t0m.avfx").GetData(),token);
            var viewport=new GpuView{Model=meshFx.Stage,Fx=meshFx,FxTime=.15f,Pose=Camera.Default};
            var fxWindow=new Window{Content=viewport,Width=560,Height=460,ShowActivated=false,ShowInTaskbar=false,Position=new PixelPoint(-30000,-30000)};
            fxWindow.Show();
            try
            {
                var front=await viewport.Capture().WaitAsync(TimeSpan.FromSeconds(10));
                Pictures.SavePng(front,Path.Combine(scratch,"fx3d.png"));
                viewport.Pose=Camera.Default with {Yaw=1.5f};
                var side=await viewport.Capture().WaitAsync(TimeSpan.FromSeconds(10));
                Pictures.SavePng(side,Path.Combine(scratch,"fxside.png"));
                Log($"AVFX {meshFx.Summary} vertices {viewport.ParticleVertices} modes {string.Join(",",meshFx.Draws.Select(d=>d.Mode))}");
                Require(meshFx.HasModels&&viewport.ParticleVertices>0&&!front.Bgra.SequenceEqual(side.Bgra),"AVFX orbit");
                foreach(var name in new[]{"vfx/monster/gimmick6/eff/xbm_act_g05_t1x.avfx","vfx/cut/kinact/kinact06150/eff/kinact06150_08a.avfx"})
                {
                    if(!session.Packs.TryGetFile(name,out var file))continue;
                    var filter=new Effect(session.Packs,file.GetData(),token);
                    viewport.Model=filter.Stage;viewport.Fx=filter;viewport.FxTime=0;
                    var start=await viewport.Capture().WaitAsync(TimeSpan.FromSeconds(10));
                    viewport.FxTime=3f/60;
                    var changed=await viewport.Capture().WaitAsync(TimeSpan.FromSeconds(10));
                    Pictures.SavePng(changed,Path.Combine(scratch,Path.GetFileNameWithoutExtension(name)+".png"));
                    Log($"GPU {viewport.Backend} copies {viewport.NativeCopies} {viewport.DirectError} {name} {filter.Summary} changed={!start.Bgra.SequenceEqual(changed.Bgra)}");
                    Require(!start.Bgra.SequenceEqual(changed.Bgra)&&(filter.HasFilters||viewport.ParticleVertices>0),"AVFX screen effects");
                }
            }
            finally{fxWindow.Close();}
            Log("AVFX "+fx.Summary);
        }
        if(database is "--sheet-ui" or "--navigation")
        {
            if(database=="--navigation"){
                var args=Environment.GetCommandLineArgs();
                settings.VersionDirectory=args[^3];settings.Clients=[root,args[^2]];
            }
            var testWindow=new Shell(null,settings,true){Width=1480,Height=900,ShowInTaskbar=false,ShowActivated=false,Position=new PixelPoint(-30000,-30000)};
            testWindow.Show();
            IEnumerable<T> All<T>() where T:Control=>testWindow.GetVisualDescendants().OfType<T>();
            async Task Until(Func<bool> fn,string label){
                for(int i=0;i<240;i++){await Task.Delay(60);if(fn()){Log(label+" OK");return;}}
                throw new InvalidOperationException(label+" "+string.Join(" ",All<TextBlock>().Select(x=>x.Text).TakeLast(5)));
            }
            try{
                await testWindow.Connect(0,root,Language.ChineseSimplified,Environment.GetCommandLineArgs().Last());
                var sheetSession=testWindow.Data;
                if(database=="--navigation"){
                    await CheckNavigation(testWindow,scratch,Log);
                    Log("DONE");return;
                }
                var sample=new Sheet(sheetSession,"Achievement",token);
                var item=sample.Read(new RowKey(7,null),sample.Fields.Single(x=>x.Name=="Item"),false,true);
                Log($"{item.Text} -> {item.Target} {item.Id} badge {item.Badge}");
                Require(item.Badge>0&&!item.Text.Contains("#"),"Item default/icon");
                var quests=sheetSession.Game.GetSheet("Quest",sheetSession.Lang);
                Log("Quest "+string.Join(",",quests.Keys.Where(i=>i>0).Take(10).Select(i=>Xiv.Quest.EventIconId(quests[i]))));
                var shop=new Sheet(sheetSession,"SpecialShop",token);
                Log(string.Join(" ",shop.Fields.Take(6).Select(x=>x.Name)));
                var json=shop.Json(shop.Keys.First(),token);
                using var doc=System.Text.Json.JsonDocument.Parse(json);
                Require(doc.RootElement.EnumerateObject().Any(x=>x.Value.ValueKind==System.Text.Json.JsonValueKind.Array),"Nested arrays");
                _=TablesPage.JsonTree(doc.RootElement);
                var path=Path.Combine(scratch,"Achievement.json");
                sample.ExportJson(path,null,token);
                using var array=System.Text.Json.JsonDocument.Parse(File.ReadAllBytes(path));
                Require(array.RootElement.GetArrayLength()==sample.Keys.Length,"Whole JSON");
                Log("JSON OK");
                void Shot(string name){
                    using var image=new RenderTargetBitmap(new PixelSize((int)testWindow.Bounds.Width,(int)testWindow.Bounds.Height));
                    image.Render(testWindow);image.Save(Path.Combine(scratch,name+".png"),new PngBitmapEncoderOptions());
                }
                var table=All<DataGrid>().First();
                int Size()=>table.ItemsSource?.Cast<object>().Count()??0;
                await Until(()=>Size()==128,"First rows");
                await Task.Delay(350);
                Log("Bars "+string.Join(" ",table.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.ScrollBar>().Select(b=>$"{b.Name} {b.Maximum}")));
                var r=table.GetVisualDescendants().OfType<DataGridRow>().First();
                Require(r.ContextMenu!=null,"Row menu");
                table.ScrollIntoView(table.ItemsSource!.Cast<object>().Last(),table.Columns[0]);
                await Until(()=>Size()>128,"Append rows");
                table.ScrollIntoView(table.ItemsSource!.Cast<object>().Last(),table.Columns.Last());
                await Until(()=>table.Columns.Count>33,"Append columns");
                testWindow.Navigate(0,"Achievement",7);
                await Until(()=>All<DataGrid>().Any(g=>g.SelectedItem is GridRow row&&row.Key.Row==7),"Jump");
                table=All<DataGrid>().First();
                table.ScrollIntoView(table.SelectedItem,table.Columns.First(c=>c.Header as string=="Item"));
                await Until(()=>All<TextBlock>().Any(t=>t.Text==item.Text),"Item text");
                await Until(()=>All<Image>().Any(t=>t.Source!=null),"Icon");
                table.ScrollIntoView(table.SelectedItem,table.Columns.First(c=>c.Header as string=="Icon"));
                await Task.Delay(500);
                Shot("sheet-badges");
                var dataRow=table.GetVisualDescendants().OfType<DataGridRow>().First(x=>x.DataContext is GridRow gr&&gr.Key.Row==7);
                var iconCell=dataRow.GetVisualDescendants().OfType<Border>().First(b=>ToolTip.GetTip(b) as string=="Icon 2565");
                iconCell.RaiseEvent(new TappedEventArgs(InputElement.TappedEvent,new PointerEventArgs(InputElement.PointerPressedEvent,iconCell,new Pointer(21,PointerType.Mouse,true),testWindow,default,1,new PointerPointProperties(),KeyModifiers.None)));
                await Until(()=>testWindow.OwnedWindows.Any(x=>x.Title=="Icon 2565"),"Icon preview");
                var popup=testWindow.OwnedWindows.Single();
                popup.GetVisualDescendants().OfType<CheckBox>().Single().IsChecked=true;
                await Until(()=>popup.GetVisualDescendants().OfType<TextBlock>().Any(t=>t.Text?.Contains("_hr1.tex")==true),"High-res texture");
                Require(Settings.Load().DataIconHighRes,"Remember high-res");
                popup.Close();
                var view=dataRow.ContextMenu!.Items.OfType<MenuItem>().First();
                view.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
                await Until(()=>testWindow.OwnedWindows.Any(x=>x.Title?.Contains("#7")==true),"View row JSON");
                var viewer=testWindow.OwnedWindows.First();
                Require(viewer.GetVisualDescendants().OfType<Button>().Any(x=>x.Content as string=="▾"),"Tree");
                viewer.Close();
                table=All<DataGrid>().First();
                table.ScrollIntoView(table.SelectedItem,table.Columns.Last());
                await Until(()=>All<Button>().Any(b=>b.Content as string=="▾ Data"),"Array header");
                void Click(string name)=>All<Button>().First(b=>b.Content as string==name).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                Click("▾ Data");
                await Until(()=>All<Button>().Any(b=>b.Content as string=="▸ Data"),"Fold");
                Click("▸ Data");
                await Until(()=>All<Button>().Any(b=>b.Content as string=="▾ Data"),"Expand");
                testWindow.Navigate(0,"SpecialShop");
                await Until(()=>All<Button>().Any(b=>b.Content as string=="▾ Listing"),"Nested header");
                await Task.Delay(500);Shot("sheet-nested");
                Click("▾ Listing");
                await Until(()=>All<Button>().Any(b=>b.Content as string=="▸ Listing"),"Fold Listing");
                testWindow.Jump("Achievement",7);
                await Until(()=>All<DataGrid>().Any(g=>g.SelectedItem is GridRow row&&row.Key.Row==7),"Leave folded sheet");
                testWindow.Jump("SpecialShop");
                await Until(()=>All<Button>().Any(b=>b.Content as string=="▸ Listing"),"Remember Listing");
                Click("▸ Listing");
                await Until(()=>All<Button>().Any(b=>b.Content as string=="▾ Listing"),"Expand Listing");
            }finally{testWindow.Close();}
            Log("DONE");return;
        }
        if(database=="--studio"){
            var reference=Environment.GetCommandLineArgs()[^2];
            using var full=new Session(reference,"",Language.ChineseSimplified);
            settings.Clients=[root,reference];
            settings.Characters["Preview"]=new CharacterBuilder(full.Game,full.Lang).Import(new NpcChoice(1018823,""));
            settings.SelectedRider="Preview";
            var studioWindow=new Shell(null,settings,true){Width=1440,Height=900,ShowInTaskbar=false,ShowActivated=false,Position=new PixelPoint(-30000,-30000)};
            studioWindow.Show();
            IEnumerable<T> All<T>() where T:Control=>studioWindow.GetVisualDescendants().OfType<T>();
            async Task Wait(Func<bool> test,string label){
                for(int i=0;i<500;i++){await Task.Delay(100);if(test()){Log(label+" OK");return;}}
                throw new InvalidOperationException(label+" "+string.Join(" ",All<TextBlock>().Select(t=>t.Text).TakeLast(8)));
            }
            try{
                await studioWindow.Connect(3,root,Language.ChineseSimplified,Environment.GetCommandLineArgs().Last());
                All<ComboBox>().First(x=>x.Items.Cast<object>().Contains("Monsters")).SelectedItem="Monsters";
                await Wait(()=>All<ListBox>().Any(x=>x.Items.OfType<Subject>().Any(s=>s.Id==5037)),"Monster list");
                var list=All<ListBox>().First(x=>x.ItemsSource is Subject[]);
                list.SelectedItem=list.Items.OfType<Subject>().First(s=>s.Id==5037);
                await Wait(()=>All<ListBox>().Any(x=>x.Items.OfType<PapFile.MonsterAnimation>().Any()),"Index");
                var choices=All<ListBox>().First(x=>x.ItemsSource is PapFile.MonsterAnimation[]);
                choices.SelectedItem=choices.Items.OfType<PapFile.MonsterAnimation>().First(x=>x.Clip.Name=="cbnm_01f_lp0");
                await Wait(()=>All<TextBlock>().Any(t=>t.Text?.Contains("cbnm_mt_id0") is true && t.Text.Contains(Path.GetFileName(reference))),"Rider");
                var panel=All<PlaybackPanel>().Single();
                Require(panel.GetVisualDescendants().OfType<PathIcon>().Count()>=2,"Transport icons");
                var gpu=panel.GetVisualDescendants().OfType<GpuView>().Single();
                gpu.Pose=gpu.Pose with{Yaw=1.57f,Pitch=.06f,Zoom=1.95f};
                await Task.Delay(300);
                Pictures.SavePng(await gpu.Capture().WaitAsync(TimeSpan.FromSeconds(10)),Path.Combine(scratch,"studio177.png"));
                var address=All<Button>().Single(x=>x.Content is TextBlock t&&t.Text!.StartsWith("m0177 /"));
                address.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                var editor=All<TextBox>().Single(x=>x.PlaceholderText?.StartsWith("Game path")==true);
                Require(editor.IsVisible&&editor.Text!.EndsWith("m0177b0010.mdl"),"Expand path");
                editor.Text="chara/monster/m1006/obj/body/b0001/model/m1006b0001.mdl";
                editor.RaiseEvent(new Avalonia.Input.KeyEventArgs{RoutedEvent=InputElement.KeyDownEvent,Key=Key.Enter});
                Require(All<LoadingLayer>().Any(x=>x.IsVisible),"Loader");
                await Wait(()=>All<TextBlock>().Any(t=>t.Text=="m1006b0001.mdl")&&!All<LoadingLayer>().Any(x=>x.IsVisible),"Open MDL");
                address.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                editor.Text="chara/monster/m0177/obj/body/b0010/model/m0177b0010.mdl";
                Require(editor.IsFocused,"Path focus");
                address.Focus();
                await Wait(()=>All<TextBlock>().Any(t=>t.Text=="m0177b0010.mdl"),"Blur MDL");
            }finally{studioWindow.Close();}
            Log("DONE");return;
        }
        if(database=="--seats"){
            using var game=new Session(root,Environment.GetCommandLineArgs().Last(),Language.ChineseSimplified);
            var maker=new CharacterBuilder(game.Game,game.Lang);
            var rider=maker.Resolve(new CharacterPreset(),token);
            var alt=maker.Resolve(maker.Import(new NpcChoice(1059772,"")),token);
            var index=await game.MonsterAnimations();
            foreach(var row in game.Tables.Mount.Where(x=>x.ExtraSeats>0&&x.ModelChara?.Resource!=null)){
                var m=row.ModelChara!;
                var path=m.Resource!.ModelPath;
                Log($"{m.Model} "+string.Join(" ",index[m.Model].Where(x=>x.Clip.Name.Contains("id0")).Select(x=>x.Clip.Name)));
                var bank=index[m.Model].FirstOrDefault(x=>x.Clip.Name=="cbnm_mt_id0")??index[m.Model].FirstOrDefault(x=>x.Clip.Name=="cbnm_id0");
                if(bank==null){Log($"No idle {m.Model}");continue;}
                var data=bank.File.GetData();
                var actor=new Motion(game.Packs,data,bank.Clip.Index,Motion.Defaults(data).Skeleton,path,token);
                actor.ConfigureSeats(game.Packs,game.Tables,path,m.RowId);
                Log($"m{m.Model} {m.RowId} {actor.SeatCount} seats");
                for(int i=0;i<actor.SeatCount;i++){
                    actor.AttachRider(game.Packs,i%2==0?rider:alt,bank.Clip.Name,token,game.Tables,path,i);
                }
                Require(actor.RiderCount==row.ExtraSeats+1,"Unfilled seats");
                if(m.Model==341){
                    settings.Characters["Driver"]=new CharacterPreset();
                    settings.Characters["Friend"]=maker.Import(new NpcChoice(1059772,""));
                    settings.SelectedRider="Driver";
                    using var panel=new PlaybackPanel(game.Packs,data,()=>path,bank.Clip.Name,true,clipIndex:bank.Clip.Index,game:game,settings:settings,monsterRow:m.RowId);
                    var win=new Window{Content=panel,Width=1200,Height=760,ShowActivated=false,ShowInTaskbar=false,Position=new PixelPoint(-30000,-30000)};
                    win.Show();
                    try{
                        var boxes=panel.GetVisualDescendants().OfType<ComboBox>().ToArray();
                        var selector=boxes.Single(b=>b.Items.OfType<string>().Contains("Driver"));
                        var picker=boxes.Single(b=>b.Items.OfType<Named<CharacterPreset?>>().Any());
                        for(int i=0;i<300&&!selector.IsVisible;i++)await Task.Delay(50);
                        Require(selector.IsVisible&&picker.SelectedIndex==1,"Driver lost");
                        var gpu=panel.GetVisualDescendants().OfType<GpuView>().Single();
                        int solo=gpu.Model!.Vertices;
                        selector.SelectedIndex=1;
                        Require(picker.SelectedIndex==0,"Seat not empty");
                        picker.SelectedIndex=2;
                        for(int i=0;i<300&&!picker.IsEnabled;i++)await Task.Delay(50);
                        Require(gpu.Model!.Vertices>solo&&selector.SelectedIndex==1&&picker.SelectedIndex==2,"Seat lost");
                        selector.SelectedIndex=0;
                        Require(picker.SelectedIndex==1&&Settings.Load().Passengers[1]=="Friend","Driver or passenger selection lost");
                        Log("Passenger picker OK");
                    }finally{win.Close();}
                }
                actor.Sample(.35f);
                if(m.Model is 685 or 688 or 931)Log("Seat heights "+string.Join(" ",actor.Scene.Parts.Where(x=>x.Surface?.Shader=="iris.shpk").Select(x=>x.Positions.First())));
                var view=new GpuView{Model=actor.Scene,Batches=GpuBatch.Prepare(actor.Scene,token),Pose=new Camera(.6f,.55f,1.25f,0,0,false)};
                var host=new Window{Content=view,Width=600,Height=520,ShowActivated=false,ShowInTaskbar=false,Position=new PixelPoint(-30000,-30000)};
                host.Show();
                try{
                    Pictures.SavePng(await view.Capture().WaitAsync(TimeSpan.FromSeconds(10)),Path.Combine(scratch,$"seats{m.Model}.png"));
                }finally{host.Close();}
            }
            Log("DONE");return;
        }
        if(database=="--mount-names"){
            using var game=new Session(root,Environment.GetCommandLineArgs().Last(),Language.ChineseSimplified);
            var models=Subject.Browse(game,2,token).ToArray();
            var named=models.Where(x=>x.MountName!=null).ToArray();
            Log($"{game.Lang}: {named.Length} named / {models.Length} models");
            Require(models.Length>0&&models.All(x=>x.Matches(x.Id.ToString())),"Monster ID search");
            foreach(var e in named)
                Require(e.MountName!.Split(" / ").All(n=>e.Matches(n.ToLowerInvariant())),"Mount alias search");
            if(!game.Partial){
                var car=named.Single(x=>x.Id==2135);
                Log(car.ToString());
                Require(car.Matches("g")&&car.Matches(car.MountName![..2])&&StudioPage.MatchesMount(game,car,4,token),"Multi-seat search");
                var a=named.Single(x=>x.Id==200);
                var b=named.Single(x=>x.Id==593);
                Require(!a.Matches(b.MountName!)&&a.MountName!=b.MountName,"Names leaked across bodies");
                Require(Subject.Probe(game,false,54,token).Any(x=>x.Matches(b.MountName!)),"Scanned MDL name missing");
            }
            Log("DONE");return;
        }
        if(database=="--mounts"){
            using var game=new Session(root,Environment.GetCommandLineArgs().Last(),Language.ChineseSimplified);
            var models=Subject.Browse(game,2,token).ToArray();
            var seats=models.Where(x=>StudioPage.MatchesMount(game,x,1,token)).ToArray();
            var ready=models.Where(x=>StudioPage.MatchesMount(game,x,2,token)).ToArray();
            var missing=models.Where(x=>StudioPage.MatchesMount(game,x,3,token)).ToArray();
            var multi=models.Where(x=>StudioPage.MatchesMount(game,x,4,token)).ToArray();
            Log($"Multi-seat {multi.Length}");
            Log($"{models.Length} models, {seats.Length} seats, {ready.Length} with pose, {missing.Length} missing");
            Require(seats.Length>0&&seats.Length==ready.Length+missing.Length,"Mount filters");
            if(!game.Partial){
                Require(ready.Any(x=>x.Id==311)&&ready.Any(x=>((Xiv.ModelChara)x.Model).Model==341),"Shared or numbered pose missing");
                var maker=new CharacterBuilder(game.Game,game.Lang);
                var rider=maker.Resolve(maker.Import(new NpcChoice(1059772,"")),token);
                var idle=(await game.MonsterAnimations())[341].First(x=>x.Clip.Name=="cbnm_id0");
                var data=idle.File.GetData();
                var path=((Xiv.ModelChara)ready.First(x=>((Xiv.ModelChara)x.Model).Model==341).Model).Resource!.ModelPath;
                var actor=new Motion(game.Packs,data,idle.Clip.Index,Motion.Defaults(data).Skeleton,path,token);
                actor.AttachRider(game.Packs,rider,idle.Clip.Name,token,game.Tables,path);
                Log("Numbered mount "+actor.RiderClip);
            }
            Log("DONE");return;
        }
        if(database=="--ride")
        {
            using var game=new Session(root,"",Language.ChineseSimplified);
            var index=await game.MonsterAnimations();
            var maker=new CharacterBuilder(game.Game,game.Lang);
            var rider=maker.Resolve(maker.Import(new NpcChoice(1059772,"")),token);
            foreach(ushort id in new ushort[]{17,42,100}){
                foreach(var row in game.Tables.Mount.Where(m=>m.ModelChara?.Model==id))
                    Log($"Mount {row.RowId} {row.ModelChara!.RowId} body {row.ModelChara.Base} scale {row.MountCustomize?.Object1[8].Scale}");
                var bank=index[id].FirstOrDefault(x=>x.Clip.Name=="cbnm_id0");
                if(bank==null){Log("No idle "+id);continue;}
                var data=bank.File.GetData();
                var rig=Motion.Defaults(data);
                if(id==42)rig.Model=rig.Model.Replace("b0001","b0003");
                Log(rig.Model);
                if(!game.Packs.FileExists(rig.Model))continue;
                var actor=new Motion(game.Packs,data,bank.Clip.Index,rig.Skeleton,rig.Model,token);
                actor.AttachRider(game.Packs,rider,bank.Clip.Name,token,game.Tables,rig.Model);
                Log("Scale "+actor.MountScale);
                var last=actor.Scene.Parts[^1];
                var pose=last.Positions.ToArray();
                actor.Sample(.35f);
                Require(!pose.SequenceEqual(last.Positions),"Rider did not move");
                actor.Sample(0);
                Require(pose.SequenceEqual(last.Positions),"Rider seek drift");
                if(id==100){
                    settings.Characters["Test"]=maker.Import(new NpcChoice(1059772,""));
                    using var panel=new PlaybackPanel(game.Packs,data,()=>rig.Model,bank.Clip.Name,true,clipIndex:bank.Clip.Index,game:game,settings:settings);
                    var host=new Window{Content=panel,Width=1100,Height=800,ShowActivated=false,ShowInTaskbar=false,Position=new PixelPoint(-30000,-30000)};
                    host.Show();
                    try{
                        var picker=panel.GetVisualDescendants().OfType<ComboBox>().Single(x=>x.Items.OfType<Named<CharacterPreset?>>().Any());
                        for(int i=0;i<250&&!picker.IsVisible;i++)await Task.Delay(50);
                        Require(picker.IsVisible,"Rider picker missing");
                        var gpu=panel.GetVisualDescendants().OfType<GpuView>().Single();
                        var size=gpu.Model!.Vertices;
                        picker.SelectedIndex=1;
                        for(int i=0;i<250&&!picker.IsEnabled;i++)await Task.Delay(50);
                        Require(gpu.Model!.Vertices>size,"Rider not attached");
                        var restored=Settings.Load();
                        Require(restored.SelectedRider=="Test","Rider preference lost");
                        using var again=new PlaybackPanel(game.Packs,data,()=>rig.Model,bank.Clip.Name,true,clipIndex:bank.Clip.Index,game:game,settings:restored);
                        var rebuilt=again.GetLogicalDescendants().OfType<ComboBox>().Single(x=>x.Items.OfType<Named<CharacterPreset?>>().Any());
                        Require(rebuilt.SelectedIndex==1,"Rebuilt rider selection");
                        picker.SelectedIndex=0;
                        for(int i=0;i<250&&!picker.IsEnabled;i++)await Task.Delay(50);
                        Require(Settings.Load().SelectedRider=="","Explicit rider removal lost");
                        Require(gpu.Model!.Vertices==size,"Rider not removed");
                        Log("Rider picker OK");
                    }finally{host.Close();}
                }
                Log(actor.RiderClip+" "+actor.Scene.Summary);
                var view=new GpuView{Model=actor.Scene,Batches=GpuBatch.Prepare(actor.Scene,token),Pose=new Camera(.95f,.1f,1.15f,0,0,false)};
                var window=new Window{Content=view,Width=520,Height=540,ShowActivated=false,ShowInTaskbar=false,Position=new PixelPoint(-30000,-30000)};
                window.Show();
                try{
                    actor.Sample(.35f);
                    view.RefreshVertices();
                    Pictures.SavePng(await view.Capture().WaitAsync(TimeSpan.FromSeconds(10)),Path.Combine(scratch,$"ride{id}.png"));
                }finally{window.Close();}
            }
            Log("DONE");return;
        }
        if(database is "--depth" or "--depth-gl")
        {
            using var game=new Session(root,Environment.GetCommandLineArgs().Last(),Language.ChineseSimplified);
            var index=await game.MonsterAnimations();
            var clip=index[8544].First(x=>x.Clip.Name=="cbnm_idact1");
            var pap=clip.File.GetData();
            var file=(SaintCoinach.Graphics.ModelFile)game.Packs.GetFile("chara/monster/m8544/obj/body/b0001/model/m8544b0001.mdl");
            var actor=Motion.Preview(game.Packs,pap,clip.Clip.Index,Motion.Defaults(pap).Skeleton,file.Path,token,false);
            var scene=actor.Scene;
            foreach(var mesh in scene.Parts){
                var m=mesh.Surface!;
                var a=m.Color.Bgra.Where((_,i)=>i%4==3).ToArray();
                Log($"{m.Path} {mesh.Positions.Length} {m.Shader} blend={m.Blend} cutoff={m.Cutoff} alpha {a.Min()}..{a.Max()} full {a.Count(x=>x==255)}/{a.Length}");
            }
            Log("Duration "+actor.Duration);
            var view=new GpuView(database=="--depth-gl"){Model=scene,Batches=GpuBatch.Prepare(scene,token)};
            var window=new Window{Content=view,Width=450,Height=620,ShowActivated=false,ShowInTaskbar=false,Position=new PixelPoint(-30000,-30000)};
            window.Show();
            try{
                foreach(var (i,yaw) in new[]{0f,.35f,1.6f,3.14f}.Index()){
                    actor.Sample(actor.Duration*.45f);
                    view.Pose=new Camera(yaw,0,1.03f,0,0,false);
                    view.RefreshVertices();
                    var shot=await view.Capture().WaitAsync(TimeSpan.FromSeconds(10));
                    Pictures.SavePng(shot,Path.Combine(scratch,$"{database}{i}.png"));
                    // Reverse triangle submission within every material, retaining winding.
                    var original=view.Batches;
                    view.Batches=original.Select(b=>b with{Vertices=b.Vertices.ToArray()}).ToArray();
                    foreach(var batch in view.Batches){
                        var v=batch.Vertices;
                        int width=batch.Stride*3;
                        for(int a=0,b=v.Length-width;a<b;a+=width,b-=width)
                            for(int j=0;j<width;j++)(v[a+j],v[b+j])=(v[b+j],v[a+j]);
                    }
                    view.RequestNextFrameRendering();
                    var reversed=await view.Capture().WaitAsync(TimeSpan.FromSeconds(10));
                    view.Batches=original;
                    int changes=shot.Bgra.Zip(reversed.Bgra,(a,b)=>Math.Abs(a-b)).Count(x=>x>12);
                    Log($"Angle {yaw} reversed channel changes {changes}");
                    Require(changes<shot.Bgra.Length/300,"Back faces overwrite front faces");
                }
                Log(view.Backend+" "+view.DirectError);
            }finally{window.Close();}
            Log("DONE");return;
        }
        if(database=="--bundle")
        {
            settings.Root=root;
            Require(settings.Definitions==""&&!settings.Catalog.UseRelease,"External definitions active");
            using var local=new Session(root,"",Language.ChineseSimplified);
            var config=await SchemaHost.SettingsFor(local,settings);
            var dir=config.DefinitionsPath!;
            var count=Directory.GetFiles(dir,"*.json").Length;
            Require(count>0&&File.Exists(Path.Combine(dir,"Item.json"))&&File.Exists(Path.Combine(dir,"config","Actions.json")),"Embedded definitions missing");
            Log($"Offline sheets {count}, rules {Directory.GetFiles(Path.Combine(dir,"config"),"*.json").Length}");
            Log(new Sheet(local,"Item",token).Status);
            if(settings.Paths is {} paths){
                Require(paths.Location==Path.Combine(AppContext.BaseDirectory,"catalog"),"Expected offline path feed");
                await paths.Feed().Update(token);
                Log("Local path feed OK");
            }
            Log("DONE");return;
        }
        if(database=="--zones")
        {
            using var game=new Session(root,Environment.GetCommandLineArgs().Last(),Language.ChineseSimplified);
            var levels=game.Levels(token).Where(x=>x.Contains("/q7f2/")||x.Contains("/v7f1/")||x.Contains("/v7f3/")).ToArray();
            Require(levels.Length>=3,"Missing benchmark levels");
            foreach(var level in levels)
            {
                var area=new SaintCoinach.Graphics.Territory(game.Packs,level,level);
                Log(level+" "+area.Terrain?.Parts.Length);
                var scene=Scene.FromTerritory(area,token);
                Log(scene.Summary+" missing "+string.Join(", ",scene.Missing.Take(10)));
                if(level.Contains("/q7f2/")){
                    var foliage=scene.Parts.Select(p=>p.Surface).Distinct().Where(m=>m?.Path.EndsWith("q7f2_y1_lef01a.mtrl")==true||m?.Path.EndsWith("q7f2_y1_ygg01b.mtrl")==true).ToArray();
                    Require(foliage.Length>=2,"Missing tree materials");
                    foreach(var leaf in foliage){
                        var bytes=leaf!.Color.Bgra;
                        int clear=Enumerable.Range(0,bytes.Length/4).Count(i=>bytes[i*4+3]<leaf.Cutoff*255);
                        Require(clear>0&&clear<bytes.Length/4,"Tree coverage");
                        Log($"{leaf.Path} clear {clear}/{bytes.Length/4}");
                    }
                }
                Require(!scene.Limited&&scene.Textured==scene.Parts.Count,"Incomplete level");
                Require(!scene.Parts.Any(x=>x.Surface?.Path.EndsWith("v7f3_a2_vol01b.mtrl")==true&&x.Surface.Terrain!=null),"Dummy lava layer");
                if(level.Contains("/v7f1/")){
                    Require(scene.ModelPaths.Any(x=>x.EndsWith("v7f1_t1_cry1a.mdl"))&&scene.ModelPaths.Any(x=>x.EndsWith("v7f1_p3_nat02.mdl")),"Missing shared tree or roots");
                    Log(string.Join(" ",area.LgbFiles.Select(l=>l.File.Path)));
                }
                var gpu=new GpuView{Batches=GpuBatch.Prepare(scene,token),Model=scene,Pose=scene.Home with{Yaw=0,Pitch=1.4f,Zoom=.83f}};
                var w=new Window{Content=gpu,Width=940,Height=900,ShowActivated=false,ShowInTaskbar=false,Position=new PixelPoint(-30000,-30000)};
                w.Show();
                try{
                    Pictures.SavePng(await gpu.Capture().WaitAsync(TimeSpan.FromSeconds(60)),Path.Combine(scratch,level.Split('/')[3]+"-fixed.png"));
                    Log(gpu.Backend+" "+gpu.DirectError);
                    if(level.Contains("/q7f2/")){
                        foreach(var path in scene.ModelPaths.Where(p=>p.Contains("ygg")||p.Contains("lef"))){
                            var tree=Scene.FromModel((SaintCoinach.Graphics.ModelFile)game.Packs.GetFile(path),token);
                            if(!tree.Parts.Any(p=>p.Surface?.Path.EndsWith("q7f2_y1_lef01a.mtrl")==true))continue;
                            gpu.Model=tree;gpu.Batches=GpuBatch.Prepare(tree,token);
                            gpu.Pose=tree.Home with{Yaw=.45f,Pitch=.24f,Zoom=1.2f};
                            gpu.RequestNextFrameRendering();
                            Pictures.SavePng(await gpu.Capture().WaitAsync(TimeSpan.FromSeconds(60)),Path.Combine(scratch,"q7f2-tree.png"));
                            break;
                        }
                    }
                    if(level.Contains("/v7f1/")){
                        var tree=scene.SelectLayer("bg / v7f1_div12",token);
                        Require(tree.Parts.Count>0&&tree.Parts.Count<scene.Parts.Count,"Layer isolation");
                        gpu.Model=tree;gpu.Batches=GpuBatch.Prepare(tree,token);
                        gpu.Pose=tree.Home with{Yaw=.45f,Pitch=.24f,Zoom=1.05f};
                        gpu.RequestNextFrameRendering();
                        Pictures.SavePng(await gpu.Capture().WaitAsync(TimeSpan.FromSeconds(60)),Path.Combine(scratch,"v7f1-tree.png"));
                    }
                }
                finally{w.Close();}
            }
            Log("DONE");return;
        }
        if(database=="--spatial")
        {
            using var sample=new Session(root,Environment.GetCommandLineArgs().Last(),Language.ChineseSimplified);
            // Isolate emitter geometry from camera orientation and texture availability.
            static byte[] Block(string name,params byte[][] fields)
            {
                var payload=fields.SelectMany(x=>x).ToArray();
                return [..System.Text.Encoding.ASCII.GetBytes(new string(name.Reverse().ToArray()).PadRight(4,'\0')),
                    ..BitConverter.GetBytes(payload.Length),..payload,..new byte[(-payload.Length)&3]];
            }
            static byte[] Number(string name,int value)=>Block(name,BitConverter.GetBytes(value));
            static byte[] Curve(string name,float value)=>Block(name,Block("Keys",new byte[12],BitConverter.GetBytes(value)));
            Require(EffectTimeline.Length(1,3,.5f)==3.5f&&EffectTimeline.Length(4,2,0)==4,"Effect tail and preroll");
            {
                var raw=Block("AVFX",Block("Schd",Block("Item",Number("TlNo",0))),
                    Block("TmLn",Block("Item",Number("EmNo",0),Number("EdTm",12))),
                    Block("Emit",Curve("CrI",12),Block("ItPr",Number("TgtB",0))),
                    Block("Ptcl",Number("PrVT",3),Number("bSCt",1),Number("LpSt",2),Number("LpEd",6),
                        Block("Smpl",Number("CCnt",4),Number("CrI",2),Number("CrIC",1),Number("CrIL",20),Number("UvCU",4),Number("UvCV",2),Number("UvIv",2),
                            Number("VMin",BitConverter.SingleToInt32Bits(.1f)),Number("VMax",BitConverter.SingleToInt32Bits(.2f)))));
                var pool=new Effect(sample.Packs,raw,token,60);
                float[] AtFrame(int frame)
                {
                    pool.Build(frame/60f,System.Numerics.Matrix4x4.Identity);
                    return pool.Stream[..pool.Used].ToArray();
                }
                var first=AtFrame(3);
                Require(first.Length==120&&AtFrame(16).Length==240&&AtFrame(3).SequenceEqual(first)&&AtFrame(67).Length==0,
                    "Simple emission, looping and deterministic seek");
                Require(first[6]==.25f&&first[7]==0&&first[26]==.5f&&first[27]==.5f&&first[66]==0&&AtFrame(8)[7]==.5f,
                    "Each particle animates its own atlas cell");
                Log("Simple particle pool and UV atlas OK");
            }
            foreach(int kind in new[]{0,1,2})
            {
                byte[] Key(int frame,int type,float value)=>[..BitConverter.GetBytes((short)frame),
                    ..BitConverter.GetBytes((short)type),..new byte[8],..BitConverter.GetBytes(value)];
                var fx=new Effect(sample.Packs,Block("AVFX",Block("Schd",Block("Item",Number("TlNo",0))),
                    Block("TmLn",Block("Item",Number("EmNo",0),Number("EdTm",30))),
                    Block("Emit",Block("ItPr",Number("TgtB",0))),
                    Block("Ptcl",Number("PrVT",9),Block("Pos",Block("X",Number("BvPo",2),
                        Block("Keys",Key(0,1,0),Key(8,kind,8)))))),token);
                float X(int frame){fx.Build(frame/60f,System.Numerics.Matrix4x4.Identity);return fx.Stream[0];}
                float expected=kind switch{0=>1.25f,1=>2f,_=>0};
                Require(Math.Abs(X(10)-8-expected)<.0001f&&X(8)==8&&Math.Abs(X(2)-expected)<.0001f,"Key interpolation and additive loop");
                Log($"Curve {kind} OK");
            }
            foreach(int basis in new[]{2,4,5,6,9})
            {
                var bytes=Block("AVFX",Block("Schd",Block("Item",Number("TlNo",0))),
                    Block("TmLn",Block("Item",Number("EmNo",0),Number("EdTm",30),Number("BdNo",0))),
                    Block("Bind",Block("PrpS",Block("Pos",Curve("Y",2)))),
                    Block("Emit",Block("Rot",Curve("Y",.7f)),Block("ItPr",Number("TgtB",0))),
                    Block("Ptcl",Number("PrVT",9),Number("RBDT",basis),Block("Data",Curve("Cnt",4))));
                var fx=new Effect(sample.Packs,bytes,token);
                var placement=new EffectPlacement(System.Numerics.Vector3.One,default,new(3,0,1),System.Numerics.Vector4.One,default,default);
                var camera=System.Numerics.Matrix4x4.CreateFromYawPitchRoll(.9f,.65f,0);
                fx.Build(.1f,camera,placement);
                System.Numerics.Vector3 Vertex(int i)=>new(fx.Stream[i],fx.Stream[i+1],fx.Stream[i+2]);
                var center=Vertex(0);
                var right=Vertex(10)-center;
                var up=Vertex(20)-center;
                Require(System.Numerics.Vector3.Distance(center,new(3,2,1))<.0001f,"Attachment position");
                if(basis==2)Require(Math.Abs(right.Z+.5f*MathF.Sin(.7f))<.0001f,"World direction");
                else
                {
                    Require(Math.Abs(System.Numerics.Vector3.TransformNormal(right,camera).Z)<.0001f,"Billboard yaw");
                    if(basis is 5 or 6)Require(Math.Abs(System.Numerics.Vector3.TransformNormal(up,camera).Z)<.0001f,"Billboard pitch");
                    else Require(Math.Abs(up.Y-.5f)<.0001f,"Axis lock");
                }
                Log($"Direction {basis} OK");
            }
            foreach(int basis in new[]{5,6})
            {
                byte[] Vertex(float x,float y)=>[..BitConverter.GetBytes((Half)x),..BitConverter.GetBytes((Half)y),
                    ..new byte[12],255,255,255,255,..new byte[16]];
                var mesh=new Effect(sample.Packs,Block("AVFX",Block("Schd",Block("Item",Number("TlNo",0))),
                    Block("TmLn",Block("Item",Number("EmNo",0),Number("EdTm",30))),
                    Block("Emit",Block("Rot",Curve("Y",.7f)),Block("ItPr",Number("TgtB",0))),
                    Block("Modl",Block("VDrw",Vertex(0,0),Vertex(1,0),Vertex(0,1)),Block("VIdx",new byte[]{0,0,1,0,2,0})),
                    Block("Ptcl",Number("PrVT",13),Number("RBDT",basis),Block("Data",Number("MNO",0)))),token);
                foreach(float angle in new[]{-.8f,.7f,1.5f})
                {
                    var camera=System.Numerics.Matrix4x4.CreateFromYawPitchRoll(angle,.72f,0);
                    mesh.Build(.1f,camera);
                    System.Numerics.Vector3 At(int i)=>new(mesh.Stream[i],mesh.Stream[i+1],mesh.Stream[i+2]);
                    Require(mesh.HasModels&&mesh.Used==30&&
                        System.Numerics.Vector3.Distance(System.Numerics.Vector3.TransformNormal(At(10)-At(0),camera),System.Numerics.Vector3.UnitX)<.0001f&&
                        System.Numerics.Vector3.Distance(System.Numerics.Vector3.TransformNormal(At(20)-At(0),camera),System.Numerics.Vector3.UnitY)<.0001f,"Screen-facing mesh");
                }
                Log($"Mesh billboard {basis} OK");
            }
            {
                var raw=Block("AVFX",Block("Schd",Block("Item",Number("TlNo",0))),
                    Block("TmLn",Block("Item",Number("EmNo",0),Number("EdTm",24))),
                    Block("Emit",Number("EVT",4),Curve("CrC",4),Curve("CrI",24),
                        Block("ItPr",Number("TgtB",0),Number("CrCn",0),Number("GenD",2),Number("bGD",1)),
                        Block("Data",Number("GeMT",3),Number("DivX",4),Number("DivY",1),Curve("Rad",2))),
                    Block("Ptcl",Number("PrVT",9),Block("Data",Curve("Cnt",4))));
                var batch=new Effect(sample.Packs,raw,token);
                batch.Build(3/60f,System.Numerics.Matrix4x4.Identity);
                Require(batch.Used==120,"Generation delay");
                batch.Build(9/60f,System.Numerics.Matrix4x4.Identity);
                Require(batch.Used==480,"Staggered burst");
                var centers=Enumerable.Range(0,4).Select(i=>(MathF.Round(batch.Stream[120*i]),MathF.Round(batch.Stream[120*i+2]))).ToHashSet();
                Require(centers.SetEquals([(2,0),(-2,0),(0,2),(0,-2)]),"Ordered cylinder");
                Log("Ordered emission + generation delay OK");
            }
            foreach(int kind in new[]{3,4})
            {
                byte[] file=Block("AVFX",Block("Schd",Block("Item",Number("TlNo",0))),
                    Block("TmLn",Block("Item",Number("EmNo",0),Number("EdTm",30))),
                    Block("Emit",Number("EVT",kind),Curve("CrC",32),Block("ItPr",Number("TgtB",0)),
                        Block("Data",Curve(kind==3?"Rads":"Rad",2),Curve("Len",4))),
                    Block("Ptcl",Number("PrVT",3),Block("Data",Curve("Len",.1f))));
                var effect=new Effect(sample.Packs,file,token);
                effect.Build(0,System.Numerics.Matrix4x4.Identity);
                Require(effect.Used==32*60,"Emitter count");
                var positions=Enumerable.Range(0,32).Select(i=>new System.Numerics.Vector3(
                    effect.Stream[i*60]+.025f,effect.Stream[i*60+1],effect.Stream[i*60+2])).ToArray();
                Require(positions.All(p=>Math.Abs((kind==3?p.LengthSquared():p.X*p.X+p.Z*p.Z)-4)<.001f)
                    && positions.Max(p=>p.Z)-positions.Min(p=>p.Z)>2 && positions.Max(p=>p.Y)-positions.Min(p=>p.Y)>2,"Emitter depth");
                Log($"Emitter {kind} spatial distribution OK");
            }
            await CheckEffects(sample,sample.Packs.GetFile("vfx/benchmark/eff/de0.avfx").GetData());
            Log("DONE");return;
        }
        if(database=="--shaders")
        {
            using var game=new Session(root,Environment.GetCommandLineArgs().Last(),Language.ChineseSimplified);
            var counts=new Dictionary<string,int>();
            var seen=new HashSet<string>();
            var absent=new HashSet<string>();
            int mapped=0;
            void Inspect(SaintCoinach.Graphics.ModelDefinition model,SaintCoinach.Graphics.ImcVariant? variant=null)
            {
                if(!model.AvailableQualities.Any())return;
                foreach(var mesh in model.GetModel(model.AvailableQualities.Last()).Meshes)
                {
                    try
                    {
                        var material=mesh.Material.Get(variant??SaintCoinach.Graphics.ImcVariant.Default);
                        if(!seen.Add(material.File.Path))continue;
                        var shader=material.Shader.ToLowerInvariant();
                        counts[shader]=counts.GetValueOrDefault(shader)+1;
                        var surface=SaintCoinach.Graphics.Preview.StudioMaterial.Read(material,64,token);
                        if(surface?.HasShaderPack==true)mapped++;
                        if(counts[shader]==1)
                        {
                            Log($"Surface {shader} pack={surface?.HasShaderPack} layer={surface?.Terrain!=null} tiles={surface?.Tiles.Length}");
                            Log(shader+" "+material.File.Path+" "+string.Join(" ",material.TextureParameters.Select(p=>$"{p.ParameterId:X8}"))+" params "+string.Join(" ",material.UnknownStructs2.Select(p=>$"{p.Unknown1:X}:{(p.Offset+4<=material.Data.Length?BitConverter.ToSingle(material.Data,p.Offset):0):G3}")));
                        }
                    }
                    catch(Exception ex) when(ex is IOException or InvalidDataException or NotSupportedException){absent.Add(mesh.Material.Name);}
                }
            }
            var maker=new CharacterBuilder(game.Game,game.Lang);
            var items=maker.Wardrobe(token);
            foreach(var slot in CharacterBuilder.Slots)
            foreach(var gear in items[slot].Take(500).Where(x=>maker.Available(new(),slot,x)).Take(24))
            {
                var c=new CharacterPreset();
                CharacterBuilder.Equip(c,slot,gear);
                foreach(var part in maker.Resolve(c,token).Parts)
                    if(game.Packs.GetFile(part.Path) is SaintCoinach.Graphics.ModelFile file)Inspect(file.GetModelDefinition(),part.Material);
            }
            foreach(var id in new[]{1,37,1006,7102})
                if(game.Packs.TryGetFile($"chara/monster/m{id:D4}/obj/body/b0001/model/m{id:D4}b0001.mdl",out var f)&&f is SaintCoinach.Graphics.ModelFile file)
                    Inspect(file.GetModelDefinition());
            if(game.Partial)foreach(var level in game.Levels(token).Where(x=>x.StartsWith("ex6/")).Take(4))
            {
                var area=new SaintCoinach.Graphics.Territory(game.Packs,level,level);
                var models=(area.Terrain?.Parts??[]).Concat(area.LgbFiles.SelectMany(l=>l.Groups).SelectMany(k=>k.Entries).OfType<SaintCoinach.Graphics.Lgb.LgbModelEntry>().Select(e=>e.Model))
                    .Select(x=>x.Model).OfType<SaintCoinach.Graphics.ModelDefinition>().DistinctBy(x=>x.File.Path).Take(300);
                foreach(var d in models)Inspect(d);
            }
            foreach(var name in "bg bg_composite bgcolorchange bgcrestchange bgdecal bgnolighting bgprop bguvscroll character characterglass characterinc characterlegacy charactermultitile characterocclusion characterreflection characterscroll charactershadowoffset characterstockings charactertattoo charactertransparency crystal grass grassdynamicwave hair hairmask iris river skin verticalfog water".Split(' '))
                if(game.Packs.TryGetFile("shader/sm5/shpk/"+name+".shpk",out _))counts.TryAdd(name+".shpk",0);
            foreach(var pair in counts)
            {
                var path="shader/sm5/shpk/"+pair.Key;
                if(!game.Packs.TryGetFile(path,out var file)){Log("No pack "+pair);continue;}
                var reader=SaintCoinach.Graphics.ShPk.Dx11ShaderPack.Open(game.Packs,pair.Key);
                if(reader==null){Log("Unsupported "+pair);continue;}
                Log($"{pair.Key} {pair.Value} materials · {reader.PixelCount} PS · "+string.Join(" ",reader.TextureNames.Where(n=>n.StartsWith("g_Sampler")).Take(12)));
            }
            Log($"Read {seen.Count} · mapped {mapped} · unresolved {absent.Count}");Log("DONE");return;
        }
        if(database=="--armor")
        {
            using var s=new Session(root,Environment.GetCommandLineArgs().Last(),Language.ChineseSimplified,Environment.GetCommandLineArgs().SkipWhile(a=>a!="--armor").Skip(1).SkipLast(1));
            var maker=new CharacterBuilder(s.Game,s.Lang);
            var c=new CharacterPreset();
            var gear=maker.Wardrobe(token)[Xiv.EquipmentSlot.Body].First(x=>x.Id==3222);
            CharacterBuilder.Equip(c,Xiv.EquipmentSlot.Body,gear);
            var model=maker.Resolve(c,token);
            var scene=model.Preview(s.Packs,token);
            Log(scene.Summary);
            var armor=scene.Parts.Select(p=>p.Surface).First(m=>m?.Path.Contains("e0037_top_a")==true)!;
            Require(armor.Color.Bgra.Distinct().Count()>32&&armor.Path.Contains("/v0003/"),"Chest color and variant");
            Require(!s.Partial||scene.MaterialClients.Count>0,"Fallback source");
            var view=new GpuView{Model=scene,Batches=GpuBatch.Prepare(scene,token),Pose=new Camera(.22f,0,1,0,0,false)};
            var window=new Window{Content=view,Width=500,Height=560,ShowActivated=false,ShowInTaskbar=false,Position=new PixelPoint(-30000,-30000)};
            window.Show();
            try{Pictures.SavePng(await view.Capture().WaitAsync(TimeSpan.FromSeconds(10)),Path.Combine(scratch,"armorGpu.png"));}
            finally{window.Close();}
            Log("DONE");return;
        }
        if(database is "--portrait" or "--portrait-gl")
        {
            using var s=new Session(root,Environment.GetCommandLineArgs().Last(),Language.ChineseSimplified);
            var maker=new CharacterBuilder(s.Game,s.Lang);
            var npc=maker.Import(new NpcChoice(1059560,""));
            Log(string.Join(" ",npc.Parameters.Select(kv=>kv.Key+"="+kv.Value)));
            var head=maker.Resolve(npc,token);
            Log(head.Paths);
            Log("Face rig "+head.FaceSkeleton);
            Require(head.FaceSkeleton?.Contains("c0501f0005")==true,"EST face skeleton");
            foreach(var part in head.Parts.Where(p=>p.Slot==null))
            {
                var file=(SaintCoinach.Graphics.ModelFile)s.Packs.GetFile(part.Path);
                var d=file.GetModelDefinition();
                Log(string.Join(" ",d.BoneNames.Where(b=>b.StartsWith("j_f_"))));
                foreach(var m in d.GetModel(d.AvailableQualities.First()).Meshes)
                    Log(m.Material.Name+" "+string.Join(";",m.Parts.Select(x=>string.Join(",",x.Attributes.Select(a=>a.Name))+"="+x.IndexCount)));
            }
            async Task Portrait(CharacterPreset c,string key)
            {
                var model=maker.Resolve(c,token);
                var scene=(model with{Parts=model.Parts.Where(p=>p.Slot==null&&!p.Path.Contains("/tail/")).ToArray()}).Preview(s.Packs,token);
                foreach(var eye in scene.Parts.Where(p=>p.Surface?.Shader=="iris.shpk"))
                {
                    Pictures.SavePng(eye.Surface!.Color,Path.Combine(scratch,key+"Eye.png"));
                }
                foreach(var surface in scene.Parts.Select(part=>part.Surface).Distinct())
                    Log($"{surface?.Shader} {surface?.Path} native {surface?.Native?.Kind}");
                Pictures.SavePng(scene.Render(new Camera(0,0,1.38f,0,0,false),380,380,token),Path.Combine(scratch,key+".png"));
                var view=new GpuView(database=="--portrait-gl"){Model=scene,Batches=GpuBatch.Prepare(scene,token),Pose=new Camera(0,0,1.38f,0,0,false)};
                var window=new Window{Content=view,Width=550,Height=550,ShowActivated=false,ShowInTaskbar=false,Position=new PixelPoint(-30000,-30000)};
                window.Show();
                try
                {
                    var capture=await view.Capture().WaitAsync(TimeSpan.FromSeconds(10));
                    Log(view.Backend+" materials "+view.MaterialDraws+" native hair passes "+view.NativeHairPasses+" "+view.DirectError);
                    Require(capture.Bgra.Distinct().Count()>32,"Missing face render");
                    Pictures.SavePng(capture,Path.Combine(scratch,key+(database=="--portrait-gl"?"OpenGL.png":"Gpu.png")));
                }
                finally{window.Close();}
            }
            var cat=maker.Import(new NpcChoice(1059772,""));
            Log("Cat "+cat.Face+" "+string.Join(" ",cat.Parameters.Select(kv=>kv.Key+"="+kv.Value)));
            await Portrait(cat,"catFace");
            await Portrait(npc,"fullFace");
            await Portrait(npc with{Hair=0,Parameters=[]},"baseFace");
            Log("DONE");return;
        }
        if(database=="--look")
        {
            using var s=new Session(root,Environment.GetCommandLineArgs().Last(),Language.ChineseSimplified);
            var maker=new CharacterBuilder(s.Game,s.Lang);
            var gear=maker.Wardrobe(token);
            var ns=maker.Residents(token);
            var rows=ns.Select(n=>maker.Import(n)).ToArray();
            Log($"Human residents: {rows.Length}");
            Require(ns.Zip(rows).All(x=>x.First.Race==x.Second.Race&&x.First.HasEquipment==(x.Second.Equipment.Count>0)),"Resident metadata");
            Require(rows.All(c=>c.Race is >0 and <=8 && (c.Parameters["ModelChara"]==0||s.Tables.ModelChara.TryGetRow(c.Parameters["ModelChara"],out var m)&&m.Type==1)),"Nonhuman");
            if(!root.Contains("bench"))
            {
                var npc=maker.Import(ns.First(n=>n.Id==1000102),gear);
                Require(npc.Equipment[Xiv.EquipmentSlot.Body].Model==0x60022,"NpcEquip override");
                Log("Outfit "+string.Join(" / ",npc.Equipment.Values));
            }
            int missing=0,substituted=0;
            foreach(var c in rows.DistinctBy(c=>(maker.BodyFor(c),c.Face)))
            {
                var actor=maker.Resolve(c with{Equipment=[],Hair=0,Tail=0},token);
                if(!actor.Paths.Contains("/obj/face/"))missing++;
                if(actor.Warnings.Any(x=>x.Contains("missing · previewing"))) {substituted++;Log($"sub {c.Npc} {c.Body} {c.Face} {c.Parameters["BodyType"]}");}
            }
            Log($"Missing {missing}, substitutes {substituted}");
            Require(missing==0,"No head");
            foreach(var npc in rows.Where(c=>maker.BodyFor(c)!=c.Body).DistinctBy(maker.BodyFor))
            {
                var actor=maker.Resolve(npc,token);
                var scene=actor.Preview(s.Packs,token);
                Log($"Special {npc.Npc} {actor.Body} {scene.Summary} "+string.Join(",",actor.Warnings));
            }
            var defaults=new CharacterPreset{Race=4,Tribe=7,Gender=1};
            var styled=defaults.Copy();
            var p=styled.Parameters;
            p["HairColor"]=41;p["HairHighlight"]=128;p["HairHighlightColor"]=0;
            p["EyeColor"]=88;p["EyeHeterochromia"]=170;p["Mouth"]=129;p["LipColor"]=47;
            p["FacialFeature"]=97;p["FacePaint"]=3;p["FacePaintColor"]=47;
            p["Height"]=100;p["BustOrTone1"]=100;p["EyeShape"]=132;p["Nose"]=4;
            var body=maker.Resolve(styled,token);
            Log(body.Paths);
            var a=body.Preview(s.Packs,token);
            var b=maker.Resolve(defaults,token).Preview(s.Packs,token);
            Log(string.Join(" ",a.Missing)+" "+string.Join(" ",body.Warnings));
            foreach(string key in new[]{"_hir_","_iri_","_fac_"})
            {
                var left=a.Parts.First(x=>x.Surface?.Path.Contains(key)==true);
                var right=b.Parts.First(x=>x.Surface?.Path.Contains(key)==true);
                Require(!left.Surface!.Color.Bgra.SequenceEqual(right.Surface!.Color.Bgra),key+" tint");
                Require(!left.Positions.SequenceEqual(right.Positions),key+" height");
                Log(key+" colors and height OK");
            }
            void Face(CharacterPreset c,string key)
            {
                var actor=maker.Resolve(c,token);
                var preview=(actor with{Parts=actor.Parts.Where(x=>x.Slot==null&&!x.Path.Contains("/tail/")).ToArray()}).Preview(s.Packs,token);
                Log(key+" "+string.Join(" ",preview.Missing));
                Pictures.SavePng(preview.Render(new Camera(0,0,1.25f,0,0,false),320,320,token),Path.Combine(scratch,$"face-{key}.png"));
            }
            Face(styled,"style");Face(defaults,"basic");
            foreach(int id in new[]{1000100,1000102,1000815})
                if(ns.FirstOrDefault(n=>n.Id==id) is {} entry)Face(maker.Import(entry),id.ToString());
            var shortTail=styled.Copy();shortTail.Parameters["BustOrTone1"]=0;
            var t=maker.Resolve(shortTail,token).Preview(s.Packs,token);
            Require(!a.Parts.First(p=>p.Surface?.Path.Contains("/tail/")==true).Positions.SequenceEqual(t.Parts.First(p=>p.Surface?.Path.Contains("/tail/")==true).Positions),"Tail length");
            var plain=styled.Copy();plain.Parameters["HairHighlight"]=0;
            var solo=maker.Resolve(plain,token).Preview(s.Packs,token);
            byte[] Hair(Scene s)=>s.Parts.First(p=>p.Surface?.Shader=="hair.shpk"&&p.Surface.Path.Contains("/hair/")).Surface!.Color.Bgra;
            Require(!Hair(a).SequenceEqual(Hair(solo)),"Highlight");
            var bare=styled.Copy();bare.Parameters["FacePaint"]=0;bare.Parameters["Nose"]=0;
            var clean=maker.Resolve(bare,token).Preview(s.Packs,token);
            MeshData Skin(Scene scene)=>scene.Parts.First(p=>p.Surface?.Path.Contains("_fac_")==true);
            Require(!Skin(a).Surface!.Color.Bgra.SequenceEqual(Skin(clean).Surface!.Color.Bgra),"Face paint");
            Require(!Skin(a).Positions.SequenceEqual(Skin(clean).Positions),"Nose");
            var pap=s.Packs.GetFile("chara/human/c0101/animation/a0001/bt_common/normal/item_end.pap").GetData();
            var motion=Motion.Preview(s.Packs,pap,0,body.Skeleton,body.Paths,token,false,body);
            motion.Sample(motion.Duration*.5f);
            Require(Hair(a).SequenceEqual(Hair(motion.Scene))&&Skin(a).Surface!.Color.Bgra.SequenceEqual(Skin(motion.Scene).Surface!.Color.Bgra),"Animated colors");
            Log("Highlights, tail, paint, nose, PAP OK");
            Log("DONE");return;
        }
        if(database=="--pbd")
        {
            using var s=new Session(root,Environment.GetCommandLineArgs().Last(),Language.ChineseSimplified);
            var maker=new CharacterBuilder(s.Game,s.Lang);
            var pap=s.Packs.GetFile("chara/human/c0101/animation/a0001/bt_common/normal/item_end.pap").GetData();
            int tested=0;
            foreach(var origin in maker.Origins().Where(x=>x.Tribe%2==1||x.Tribe==2))
            {
                var c=new CharacterPreset{Race=origin.Race,Gender=origin.Gender,Tribe=origin.Tribe};
                c=c with{Face=maker.Features(c,5).First(),Hair=0,Tail=0};
                var actor=maker.Resolve(c,token);
                void CheckSeams(Scene scene,string stage)
                {
                    var surfaces=scene.Parts.Where(p=>p.Surface?.Shader=="skin.shpk").ToArray();
                    var face=surfaces.First(p=>p.Surface!.Path.Contains("/face/"));
                    var parts=surfaces.Where(p=>p.Surface!.Path.Contains("/body/")).ToArray();
                    Require(parts.Length>=4,$"{c.Body} missing skin mesh");
                    static float Gap(MeshData a,MeshData b)
                    {
                        float min=float.MaxValue;
                        foreach(var p in a.Positions)
                        foreach(var q in b.Positions)
                        {
                            float dx=p.X-q.X;
                            if(dx*dx<min)min=Math.Min(min,System.Numerics.Vector3.DistanceSquared(p,q));
                            if(min<1e-9f)return 0;
                        }
                        return MathF.Sqrt(min);
                    }
                    float neck=Gap(face,parts[0]),wrist=Gap(parts[0],parts[1]),ankle=Gap(parts[^2],parts[^1]);
                    Log($"{c.Body} {stage} neck {neck:F5} wrist {wrist:F5} ankle {ankle:F5}");
                    Require(Math.Max(neck,Math.Max(wrist,ankle))<.002f,$"Separated meshes on {c.Body} {stage}");
                }
                CheckSeams(actor.Preview(s.Packs,token),"rest");
                var motion=Motion.Preview(s.Packs,pap,0,actor.Skeleton,actor.Paths,token,false,actor);
                motion.Sample(motion.Duration*.45f);
                CheckSeams(motion.Scene,"motion");
                tested++;
            }
            Require(tested==18,"Body count");
            Log("DONE");return;
        }
        if(database=="--dress")
        {
            using var s=new Session(root,Environment.GetCommandLineArgs().Last(),Language.ChineseSimplified);
            var maker=new CharacterBuilder(s.Game,s.Lang);
            var origins=maker.Origins();
            var gear=maker.Wardrobe(token);
            var npcs=maker.Residents(token);
            Log($"{origins.Length} origins {npcs.Length} NPCs "+string.Join(" ",gear.Select(group=>$"{group.Key}={group.Count()}")));
            foreach(var o in origins.Where(x=>x.Tribe%2==1))
            {
                var c=new CharacterPreset{Race=o.Race,Gender=o.Gender,Tribe=o.Tribe};
                var faces=maker.Features(c,5);var hair=maker.Features(c,6);
                c=c with {Face=faces.FirstOrDefault(),Hair=hair.FirstOrDefault()};
                var model=maker.Resolve(c,token);
                Log($"{o} {faces.Length} faces {hair.Length} hair {model.Parts.Length} parts "+string.Join(",",model.Warnings));
            }
            foreach(var n in npcs.Where(n=>n.Name.Length>0).Take(6))
            {
                var c=maker.Import(n);
                Log($"{n} {c.Body} {c.Equipment.Count} {string.Join(",",c.Equipment.Values)}");
            }
            var baseSheet=s.Game.GetSheet("ENpcBase",s.Lang);
            Require(npcs.Length<baseSheet.Keys.Count(),"Placeholder rows should be hidden");
            Log($"Filtered {baseSheet.Keys.Count()-npcs.Length} placeholder rows");
            var female=new CharacterPreset{Race=3,Tribe=5,Gender=1};
            var lalafell=maker.Resolve(female,token);
            Require(lalafell.Parts.Where(p=>p.Slot is Xiv.EquipmentSlot.Gloves or Xiv.EquipmentSlot.Feet).Count(p=>p.Path.Contains("c1101"))==2,"Shared Lalafell hands and feet");
            var tones=maker.SkinColors(female);
            Require(tones.Length==256 && tones[0]!=tones[7],"Missing skin tones");
            female.Parameters["SkinColor"]=7;
            var shaded=maker.Resolve(female,token).Preview(s.Packs,token);
            foreach(var surface in shaded.Parts.Select(p=>p.Surface).Where(p=>p?.Shader=="skin.shpk").Distinct())
            {
                var pixels=surface!.Color.Bgra;
                double Channel(int i)=>pixels.Where((_,n)=>n%4==i).Average(x=>(double)x);
                Require(Math.Abs(Channel(2)-tones[7].R)<12&&Math.Abs(Channel(0)-tones[7].B)<12,"Skin tint");
            }
            Log($"Lalafell equipment and colors OK {tones[7]}");
            var outfit=maker.Import(npcs.First(n=>n.Id==(root.Contains("bench")?1003010:1000101)));
            Require(outfit.Equipment.ContainsKey(Xiv.EquipmentSlot.Body)&&outfit.Equipment.Count>=4,"NpcEquip outfit");
            var resolved=maker.Resolve(outfit,token);
            Log("NPC "+outfit.Npc+" "+resolved.Paths);
            if(root.Contains("bench"))
            {
                var top=outfit.Equipment[Xiv.EquipmentSlot.Body];
                var models=Enumerable.Range(1,18).Select(i=>s.Tables.GetModelResource(Xiv.EquipmentSlot.Body,new Xiv.Quad(top.Model),100*i+1));
                Log("Body resources "+string.Join(" ",models.Where(m=>m!=null&&s.Packs.FileExists(m.ModelPath)).Select(m=>m!.ModelPath)));
                Require(resolved.Warnings.Contains("Body unavailable")||resolved.Paths.Contains("e0009_top"),"Missing outfit feedback");
            }
            var item=gear[Xiv.EquipmentSlot.Body].First(x=>maker.Available(new(),Xiv.EquipmentSlot.Body,x));
            var preset=new CharacterPreset();
            CharacterBuilder.Equip(preset,Xiv.EquipmentSlot.Body,item);
            var weapon=gear[Xiv.EquipmentSlot.MainHand].FirstOrDefault(x=>maker.Available(preset,Xiv.EquipmentSlot.MainHand,x));
            CharacterBuilder.Equip(preset,Xiv.EquipmentSlot.MainHand,weapon);
            var npc=npcs.FirstOrDefault(x=>x.Id==1000100)??npcs.First(n=>maker.Import(n).Race is >0 and <=8);
            Log($"Testing {npc}, weapon {weapon}, body {item}");
            var bytes=s.Packs.GetFile("chara/human/c0101/animation/a0001/bt_common/normal/item_end.pap").GetData();
            foreach(var c in new[]{preset,maker.Import(npc),new CharacterPreset{Race=4,Tribe=7,Gender=1},new CharacterPreset{Race=3,Tribe=5},female})
            {
                var actor=maker.Resolve(c,token);
                Log($"{c.Body} {actor.Paths}");
                var scene=actor.Preview(s.Packs,token);
                Log(scene.Summary+" "+string.Join(" ",scene.Missing));
                if(c==preset&&weapon!=null)Require(scene.ModelPaths.Any(p=>p.Contains("/weapon/")),"Weapon attachment");
                Pictures.SavePng(scene.Render(Camera.Default,460,590,token),Path.Combine(scratch,$"actor{c.Body}.png"));
                try{
                    var motion=Motion.Preview(s.Packs,bytes,0,actor.Skeleton,actor.Paths,token,false,actor);
                    Log(motion.Summary);
                    Pictures.SavePng(motion.Scene.Render(Camera.Default,460,590,token),Path.Combine(scratch,$"actorMotion{c.Body}.png"));
                }catch(Exception ex){Log(ex.Message);throw;}
            }
            Log("DONE");return;
        }
        if(database=="--dress-ui")
        {
            if(Environment.GetCommandLineArgs() is [..,var db,_] && File.Exists(db))settings.Database=db;
            var w=new Shell(null,settings,true){ShowInTaskbar=false,ShowActivated=false,Position=new PixelPoint(-30000,-30000)};
            w.Show();
            IEnumerable<T> All<T>() where T:Control=>w.GetVisualDescendants().OfType<T>();
            async Task Until(Func<bool> test,string stage)
            {
                for(int i=0;i<320;i++){await Task.Delay(80);if(test()){Log(stage+" OK");return;}}
                throw new Exception(stage+" "+string.Join(" | ",All<TextBlock>().Select(x=>x.Text).TakeLast(10)));
            }
            try
            {
                await w.Connect(3,root,Language.ChineseSimplified,Environment.GetCommandLineArgs().Last());
                void Click(string caption)=>All<Button>().First(b=>b.Content?.ToString()==caption&&b.IsEnabled)
                    .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                Click("Character");
                await Until(()=>All<ComboBox>().Any(b=>b.SelectedItem is CharacterOrigin),"Origins");
                var tabs=All<TabControl>().First(t=>t.Items.OfType<TabItem>().Any(x=>x.Header?.ToString()=="ENPC"));
                tabs.SelectedIndex=2;
                await Until(()=>All<TextBox>().Any(b=>b.PlaceholderText=="ENPC name or ID")&&All<ListBox>().Any(b=>b.ItemsSource is NpcChoice[]),"Resident index");
                var races=All<ComboBox>().First(b=>b.SelectedItem?.ToString()=="All races");
                var gearStates=All<ComboBox>().First(b=>b.SelectedItem?.ToString()=="Any gear");
                var residents=All<ListBox>().First(b=>b.ItemsSource is NpcChoice[]);
                var baseline=residents.Items.OfType<NpcChoice>().ToArray();
                var tribes=All<ComboBox>().First(b=>b.SelectedItem?.ToString()=="All tribes");
                var genders=All<ComboBox>().First(b=>b.SelectedItem?.ToString()=="All genders");
                var equipped=baseline.First(n=>n.Gear==ResidentGear.Equipped&&n.Tribe>0);
                races.SelectedIndex=equipped.Race;
                tribes.SelectedItem=tribes.Items.OfType<Named<int>>().First(t=>t.Value==equipped.Tribe);
                genders.SelectedIndex=equipped.Gender+1;
                gearStates.SelectedIndex=1;
                Require(residents.ItemCount>0&&residents.Items.OfType<NpcChoice>().All(n=>n.Race==equipped.Race&&
                    n.Tribe==equipped.Tribe&&n.Gender==equipped.Gender&&n.Requested==n.Loaded&&n.Loaded>0),"Combined filters");
                races.SelectedIndex=0;tribes.SelectedIndex=0;genders.SelectedIndex=0;
                for(int i=1;i<=4;i++)
                {
                    gearStates.SelectedIndex=i;
                    Require(residents.ItemCount==baseline.Count(n=>(int)n.Gear==i),"Gear group");
                    Log($"{(ResidentGear)i} {residents.ItemCount}");
                }
                gearStates.SelectedIndex=0;
                Require(residents.ItemCount==baseline.Length,"Clear filters");
                bool partial=root.Contains("bench",StringComparison.OrdinalIgnoreCase);
                int npcId=1000100;
                string expectedTop="e9066_top";
                if(partial)
                {
                    var maker=new CharacterBuilder(w.Data.Game,w.Data.Lang);
                    var rows=All<ListBox>().First(b=>b.ItemsSource is NpcChoice[]).Items.OfType<NpcChoice>().ToArray();
                    var npc=rows.Select(n=>maker.Import(n)).First(c=>c.Race is >0 and <=8 && c.Tribe>0 &&
                        c.Equipment.TryGetValue(Xiv.EquipmentSlot.Body,out var top) && (top.Model&65535)<9900 && maker.Available(c,Xiv.EquipmentSlot.Body,top));
                    npcId=npc.Npc;
                    expectedTop=$"e{npc.Equipment[Xiv.EquipmentSlot.Body].Model&65535:D4}_top";
                    Log($"Benchmark NPC {npcId} · {expectedTop}");
                }
                All<TextBox>().First(b=>b.PlaceholderText=="ENPC name or ID").Text=npcId.ToString();
                await Until(()=>All<ListBox>().Any(b=>b.ItemsSource is NpcChoice[] && b.ItemCount==1),"Search");
                All<ListBox>().First(b=>b.ItemsSource is NpcChoice[]).SelectedIndex=0;
                await Until(()=>All<GpuView>().Any(v=>v.Model?.ModelPaths.Any(p=>p.Contains(expectedTop))==true),"NPC gear preview");
                Click("Copy to character");
                await Until(()=>tabs.SelectedIndex==0,"Copy");
                if(partial)All<ComboBox>().First(b=>b.ItemsSource is CharacterOrigin[]).SelectedItem=
                    All<ComboBox>().First(b=>b.ItemsSource is CharacterOrigin[]).Items.OfType<CharacterOrigin>().First(o=>o.Race==2&&o.Gender==1);
                await Until(()=>All<ComboBox>().Any(b=>b.SelectedItem is CharacterOrigin{Race:2,Gender:1}),"Origin selection");
                var skin=All<ComboBox>().First(b=>b.ItemsSource is SkinTone[]);
                skin.SelectedIndex=3;
                var hairPicker=All<ComboBox>().First(b=>b.Name=="HairColor");
                hairPicker.SelectedIndex=41;
                All<CheckBox>().First(b=>b.Content?.ToString()=="Highlights").IsChecked=true;
                All<Slider>().First(b=>b.Name=="Height").Value=71;
                tabs.SelectedIndex=1;
                await Until(()=>All<ListBox>().Any(b=>b.ItemsSource is Garment[] && b.ItemCount>0),"Wardrobe");
                var gear=All<ListBox>().First(b=>b.ItemsSource is Garment[]);
                var garment=gear.Items.OfType<Garment>().First();
                gear.SelectedItem=garment;
                await Until(()=>All<GpuView>().Any(v=>v.Model?.ModelPaths.Any(p=>p.Contains($"e{garment.Model&65535:D4}_top"))==true),"Wear");
                var name=All<TextBox>().First(b=>b.PlaceholderText=="Preset name");
                name.Text="UI-"+Guid.NewGuid().ToString("N");
                await Task.Delay(100);
                Click("Save & use");
                var saved=Settings.Load().Characters[name.Text!];
                Require(saved.Parameters["Height"]==71 && saved.Parameters["HairColor"]==41 && (saved.Parameters["HairHighlight"]&128)!=0,"Saved appearance");
                Require(saved.Parameters["SkinColor"]==3 && saved.Body==601 && saved.Npc==npcId && saved.Equipment[Xiv.EquipmentSlot.Body].Id==garment.Id,"Saved data");
                Click("Back to Studio");
                w.Navigate(3,"chara/human/c0101/animation/a0001/bt_common/normal/item_end.pap");
                await Until(()=>All<PlaybackPanel>().Any(p=>p.GetVisualDescendants().OfType<GpuView>().Any(v=>v.Model?.ModelPaths.Any(path=>path.Contains("c0601/obj/face"))==true)),"Human preset PAP");
                All<ComboBox>().First(b=>b.SelectedItem is Named<string> a && a.Value==name.Text).SelectedIndex=0;
                await Until(()=>All<PlaybackPanel>().Any(p=>p.GetVisualDescendants().OfType<GpuView>().Any(v=>v.Model?.ModelPaths.Any(path=>path.Contains("c0101/obj/face"))==true)),"Default actor");
                if(File.Exists(settings.Database))
                {
                    All<ComboBox>().First(b=>b.Items.OfType<Named<string>>().Any(a=>a.Value==name.Text)).SelectedIndex=1;
                    All<ComboBox>().First(b=>b.Items.Cast<object>().Contains("Action")).SelectedItem="Action";
                    await Until(()=>All<ListBox>().Any(b=>b.Items.OfType<Subject>().Any(s=>s.Sheet=="Action"&&s.Id==9)),"Actions");
                    var actions=All<ListBox>().First(b=>b.ItemsSource is Subject[]);
                    actions.SelectedItem=actions.Items.OfType<Subject>().First(s=>s.Id==9);
                    Click("Play");
                    await Until(()=>All<ComboBox>().Any(b=>b.Items.OfType<StudioClip>().Any(c=>c.Path.EndsWith(".pap")&&!c.Path.EndsWith("item_end.pap"))),"Action clips");
                    var clips=All<ComboBox>().First(b=>b.SelectedItem is StudioClip);
                    clips.SelectedItem=clips.Items.OfType<StudioClip>().First(c=>c.Path.EndsWith(".pap"));
                    await Until(()=>All<PlaybackPanel>().Any(p=>p.GetVisualDescendants().OfType<GpuView>().Any(v=>v.Model?.ModelPaths.Any(path=>path.Contains("c0601/obj/face"))==true)),"Action preset");
                    var fxToggle=All<CheckBox>().First(b=>b.Content?.ToString()=="Play FX");
                    var view=All<PlaybackPanel>().First().GetVisualDescendants().OfType<GpuView>().First();
                    await Until(()=>view.Fx!=null,"Action FX");
                    foreach(var fx in clips.Items.OfType<StudioClip>().Where(x=>x.Placement!=null).Take(8))Log($"{fx.Path} {fx.Frame} {fx.Frames} {fx.Placement}");
                    fxToggle.IsChecked=false;
                    Require(view.Fx==null&&!view.ExtraEffects.Any()&&view.Model!=null,"Motion only");
                    fxToggle.IsChecked=true;
                    await Until(()=>view.Fx!=null,"Action FX restored");
                    Log("Action FX on/off/on");
                }
                settings.Characters.Remove(name.Text!);settings.Save();
                Log("DONE");
            }
            finally{w.Close();}
            return;
        }
        if(database=="--fxui")
        {
            var w=new Shell(null,settings,true){ShowInTaskbar=false,ShowActivated=false,Position=new PixelPoint(-30000,-30000)};
            w.Show();
            IEnumerable<T> All<T>() where T:Control=>w.GetVisualDescendants().OfType<T>();
            async Task Until(Func<bool> test,string stage)
            {
                for(int i=0;i<1000;i++){await Task.Delay(80);if(test()){Log(stage+" OK");return;}}
                throw new Exception(stage+" "+string.Join(" | ",All<TextBlock>().Select(x=>x.Text).TakeLast(10)));
            }
            try
            {
                await w.Connect(3,root,Language.ChineseSimplified,Environment.GetCommandLineArgs().Last());
                var categories=All<ComboBox>().First(x=>x.Items.Cast<object>().Contains("Monsters"));
                categories.SelectedItem="Monsters";
                await Until(()=>All<ListBox>().Any(x=>x.ItemsSource is Subject[] && x.Items.OfType<Subject>().Any(s=>s.Model is Xiv.ModelChara)),"Monsters");
                var list=All<ListBox>().First(x=>x.ItemsSource is Subject[]);
                var bench=root.Contains("bench");
                int model=bench?7102:37;
                var subject=list.Items.OfType<Subject>().First(x=>x.Model is Xiv.ModelChara m && m.Model==model && gameFile(m));
                bool gameFile(Xiv.ModelChara m)=>w.Data.Packs.FileExists(m.Resource!.ModelPath);
                Log(subject.Name);
                list.SelectedItem=subject;
                await Until(()=>All<ListBox>().Any(x=>x.ItemsSource is PapFile.MonsterAnimation[] && x.ItemCount>0),"Index");
                var choices=All<ListBox>().First(x=>x.ItemsSource is PapFile.MonsterAnimation[]);
                string clip=bench?"cbbm_sp03":"cbbm_sp01";
                var matched=choices.Items.OfType<PapFile.MonsterAnimation>().Where(x=>x.Clip.Name==clip).ToArray();
                Log(string.Join(" ",matched.Select(x=>$"{x.Entry.FileKey:X8}/v{x.Variant}")));
                var actions=await w.Data.MonsterActions();
                var expected=bench?52923:604;
                var hit=matched.First(x=>actions[(x.ModelId,clip)].Any(a=>a.Id==expected && a.MatchesFile(x)));
                if(!bench)Require(matched.Any(x=>!actions[(x.ModelId,clip)].Any(a=>a.Id==expected && a.MatchesFile(x))),"Same-name rejection");
                choices.SelectedItem=hit;
                await Until(()=>All<ComboBox>().Any(x=>x.SelectedItem is MonsterAction),"Skill link");
                var skill=(MonsterAction)All<ComboBox>().First(x=>x.SelectedItem is MonsterAction).SelectedItem!;
                Log(skill.ToString());
                foreach(var cue in skill.Effects)Log($"{cue.Path} start={cue.Frame} length={cue.Frames} {cue.Placement}");
                Require(skill.Id==expected,"Wrong action");
                await Until(()=>All<PlaybackPanel>().Any(p=>p.GetVisualDescendants().OfType<GpuView>().Any(gpu=>gpu.Model!=null && gpu.Fx!=null)),"Motion and FX");
                var gpu=All<PlaybackPanel>().Single().GetVisualDescendants().OfType<GpuView>().Single();
                Log($"Total {All<PlaybackPanel>().Single().EndTime()}s FX {gpu.Fx!.Duration} + "+string.Join(" ",gpu.ExtraEffects.Select(x=>$"{x.Delay}+{x.Effect.Duration}")));
                Log($"{gpu.ExtraEffects.Length+1} effects / {gpu.Model!.Summary}");
                await Until(()=>gpu.ParticleVertices>0,"Rendered particles");
                Require(gpu.ActorPose!=null&&gpu.Placement!=null,"Motion attachment");
                var time=All<PlaybackPanel>().Single().GetVisualDescendants().OfType<Slider>().Single();
                Require(time.Maximum+.001>=skill.Effects.Max(x=>(x.Frame-skill.Frame+x.Frames)/30f),"Event tail");
                var target=All<ComboBox>().First(x=>x.SelectedItem?.ToString()=="Target 5m");
                target.SelectedIndex=0;
                target.SelectedIndex=2;
                Log("Effect attachment, target and duration OK");
                if(!bench && All<ComboBox>().Single(c=>c.SelectedItem is MonsterAction).ItemCount>1)
                {
                    var selector=All<ComboBox>().Single(c=>c.SelectedItem is MonsterAction);
                    selector.SelectedIndex=1;
                    await Until(()=>All<PlaybackPanel>().Any(p=>p.GetVisualDescendants().OfType<GpuView>().Any(g=>g!=gpu&&g.Model!=null)),"Switch skill");
                }
                Log("DONE");
            }
            finally{w.Close();}
            return;
        }
        if(database=="--links")
        {
            using var game=new Session(root,Environment.GetCommandLineArgs().Last(),Language.ChineseSimplified);
            var actions=await game.MonsterActions();
            Log($"{actions.Count} motion names "+string.Join(" ",actions.Take(8).Select(x=>x.Key)));
            var index=await game.MonsterAnimations();
            var pairs=index.SelectMany(x=>x).Where(x=>actions[(x.ModelId,x.Clip.Name)].Any(a=>a.MatchesFile(x))).ToArray();
            Log($"matches {pairs.Length}, named {pairs.Count(x=>actions[(x.ModelId,x.Clip.Name)].Any(a=>a.MatchesFile(x)&&a.Name.Length>0))}, fx {pairs.Count(x=>actions[(x.ModelId,x.Clip.Name)].Any(a=>a.MatchesFile(x)&&a.Effects.Length>0))}");
            foreach(var x in pairs.Where(x=>actions[(x.ModelId,x.Clip.Name)].Any(a=>a.MatchesFile(x)&&a.Effects.Length>0)).Take(7))
                Log($"{x.ModelId} {x.Clip.Name} {actions[(x.ModelId,x.Clip.Name)].Count()} "+actions[(x.ModelId,x.Clip.Name)].First(a=>a.MatchesFile(x)&&a.Effects.Length>0));
            Log("DONE");return;
        }
        if(database=="--uv")
        {
            using var game=new Session(root,Environment.GetCommandLineArgs().Last(),Language.ChineseSimplified);
            var file=(SaintCoinach.Graphics.ModelFile)game.Packs.GetFile("chara/monster/m1006/obj/body/b0001/model/m1006b0001.mdl");
            var def=file.GetModelDefinition();
            var scene=Scene.FromModel(file,token);
            foreach(var m in def.GetModel(def.AvailableQualities.First()).Meshes)
            {
                var v=m.Vertices;
                Log($"{m.Index} {m.Material.Name} {v.Length} {string.Join(" ",m.VertexFormat.Elements.Where(e=>e.Attribute==SaintCoinach.Graphics.VertexAttribute.UV).Select(e=>$"{e.DataType}:{e.Unknown}"))} XY {v.Min(x=>x.UV?.X):F2} {v.Max(x=>x.UV?.X):F2} {v.Min(x=>x.UV?.Y):F2} {v.Max(x=>x.UV?.Y):F2} ZW {v.Min(x=>x.UV?.Z):F2} {v.Max(x=>x.UV?.Z):F2} {v.Min(x=>x.UV?.W):F2} {v.Max(x=>x.UV?.W):F2}");
            }
            var gpu=new GpuView{Pose=Camera.Default};
            var window=new Window{Content=gpu,Width=580,Height=620,ShowActivated=false,ShowInTaskbar=false,Position=new PixelPoint(-30000,-30000)};
            window.Show();
            try
            {
                async Task Shot(Scene model,string name)
                {
                    gpu.Batches=GpuBatch.Prepare(model,token);
                    gpu.Model=model;
                    gpu.Pose=model.Home with {Yaw=.45f,Pitch=-.14f,Zoom=1.15f};
                    Pictures.SavePng(await gpu.Capture().WaitAsync(TimeSpan.FromSeconds(12)),Path.Combine(scratch,name+".png"));
                    Log($"{name} {gpu.Backend} materials {gpu.MaterialDraws} {gpu.DirectError}");
                }
                Require(def.GetModel(def.AvailableQualities.First()).Meshes.All(m=>m.Vertices.All(v=>
                    v.UV is {X:>=0 and <=1,Y:>=0 and <=1} && v.TexCoord1!=null)),"m1006 base UV overwritten");
                await Shot(scene,"uv-fixed");
                var index=await game.MonsterAnimations();
                var idle=index[1006].First(x=>x.Clip.Name=="cbnm_id0");
                var bytes=idle.File.GetData();
                var animation=Motion.Preview(game.Packs,bytes,idle.Clip.Index,Motion.Defaults(bytes).Skeleton,file.Path,token,false);
                animation.Sample(.2f);
                Require(animation.Scene.Parts.Zip(scene.Parts).All(x=>x.First.UV.SequenceEqual(x.Second.UV)),"Animation UV mismatch");
                await Shot(animation.Scene,"uv-idle");
                var levels=game.Levels(token).Where(x=>x.StartsWith("ex6/")).ToArray();
                foreach(var path in levels)
                {
                    var area=new SaintCoinach.Graphics.Territory(game.Packs,path,path);
                    var models=(area.Terrain?.Parts??[]).Concat(area.LgbFiles.SelectMany(l=>l.Groups).SelectMany(k=>k.Entries).OfType<SaintCoinach.Graphics.Lgb.LgbModelEntry>().Select(e=>e.Model))
                        .Select(x=>x.Model).OfType<SaintCoinach.Graphics.ModelDefinition>().DistinctBy(x=>x.File.Path).Where(x=>x.AvailableQualities.Any()).Take(300).ToArray();
                    var meshes=models.SelectMany(d=>d.GetModel(d.AvailableQualities.Last()).Meshes).ToArray();
                    Log($"{path} {models.Length} models {meshes.Length} meshes "+string.Join(", ",meshes.GroupBy(m=>string.Join("+",m.VertexFormat.Elements.Where(e=>e.Attribute==SaintCoinach.Graphics.VertexAttribute.UV).Select(e=>$"{e.DataType}/{e.UsageIndex}"))).Select(gr=>$"{gr.Key}={gr.Count()}")));
                    var dual=meshes.Where(m=>m.VertexFormat.Elements.Any(e=>e.Attribute==SaintCoinach.Graphics.VertexAttribute.UV && e.UsageIndex==5)).ToArray();
                    Require(dual.All(m=>m.Vertices.All(v=>v.UV!=null && v.PackedTexCoord5!=null)),"Missing UV set");
                    var pick=dual.OrderByDescending(m=>m.Vertices.Length).FirstOrDefault();
                    if(pick!=null)
                    {
                        var sample=new Scene();
                        sample.Add(pick.Model.Definition,System.Numerics.Matrix4x4.Identity,token,true);
                        Log(pick.Model.Definition.File.Path+" "+sample.Summary);
                        await Shot(sample,"uv-"+path.Split('/')[3]);
                    }
                }
                Log("DONE");
            }finally{window.Close();}
            return;
        }
        if(database=="--skin")
        {
            using var game=new Session(root,Environment.GetCommandLineArgs().Last(),Language.ChineseSimplified);
            var file=(SaintCoinach.Graphics.ModelFile)game.Packs.GetFile("chara/monster/m1006/obj/body/b0001/model/m1006b0001.mdl");
            var def=file.GetModelDefinition();
            var scene=Scene.FromModel(file,token);
            Log(scene.Summary+" "+string.Join(" ",scene.Missing));
            Require(scene.Parts.Count>0 && scene.Parts.All(x=>x.Surface is {Blend:false} s && s.Color.Bgra.Where((_,i)=>i%4==3).All(a=>a==255)),"m1006 opaque");
            Log("m1006 all surfaces opaque");
            foreach(var mesh in def.GetModel(def.AvailableQualities.First()).Meshes.DistinctBy(x=>x.Material.Name))
            {
                var m=mesh.Material.Get(SaintCoinach.Graphics.ImcVariant.Default);
                Log($"{m.File.Path} {m.Shader} {m.ShaderFlags:X} {m.DataSetData.Length}");
                foreach(var tex in m.TexturesFiles)
                {
                    if(tex==null){Log("missing");continue;}
                    var pixels=TextureDecoder.Decode(tex,512,token);
                    Log(tex.Path+" BGRA "+string.Join(" ",Enumerable.Range(0,4).Select(i=>{
                        var v=pixels.Bgra.Where((_,j)=>j%4==i).ToArray();
                        return $"{v.Min()}-{v.Max()} avg{v.Average(x=>(int)x):0} 0={v.Count(x=>x==0)*100/v.Length}%";
                    })));
                }
            }
            Log("DONE");return;
        }
        if(database=="--monster")
        {
            using var game=new Session(root,Environment.GetCommandLineArgs().Last(),Language.ChineseSimplified);
            var action=game.Game.GetSheet("Action",game.Lang);
            if(!game.Game.CheckSheet("Action",game.Lang).Compatible)
            {
                Require(action.IsInferred,"Inferred binding status");
                using var strict=DefinitionGame.OpenLocal(Environment.GetCommandLineArgs().Last(),Language.None,new GameClient(root){AllowPartialSheets=true});
                Require(!strict.CanReadSheet("Action",game.Lang),"Strict lookup permitted inference");
                var grid=new Sheet(game,"Action",token);
                var field=grid.Fields.Single(f=>f.Name=="~AnimationEnd");
                var value=grid.Read(new RowKey(1,null),field,false);
                Require(!value.Text.Contains("⚠") && value.Target=="ActionTimeline","Inferred reference "+value.Text);
                Log($"Action #1 -> {value.Text}");
            }
            else Require(!action.IsInferred,"Exact binding replaced");
            Log($"Action {action.Fields.Count()} columns · {game.Tables.Action.First().RowId} · {game.Tables.TerritoryType.First().Bg}");
            var subjects=Subject.Browse(game,2,token).ToArray();
            var clock=System.Diagnostics.Stopwatch.StartNew();
            var index=await game.MonsterAnimations();
            var cached=PapFile.MonsterAnimations(game.Packs.GetPack(new SC.PackIdentifier(4,0,0)),token,Path.Combine(Settings.Folder,"Animations"),_=>throw new Exception("Missed cache"));
            Require(cached.Count==index.Count && cached.Sum(x=>x.Count())==index.Sum(x=>x.Count()),"Cached index");
            Log($"{index.Count} models, {index.Sum(g=>g.Count())} clips in {clock.Elapsed}");
            foreach(var subject in subjects)
            {
                var monster=(Xiv.ModelChara)subject.Model;
                if(!index.Contains(monster.Model)||!game.Packs.FileExists(monster.Resource!.ModelPath))continue;
                Log($"{subject.Name} {index[monster.Model].Count()} clips");
                foreach(var clip in index[monster.Model].Take(4))
                {
                    var bytes=clip.File.GetData();
                    var sk=Motion.Defaults(bytes).Skeleton;
                    if(!game.Packs.FileExists(sk))continue;
                    var motion=Motion.Preview(game.Packs,bytes,clip.Clip.Index,sk,monster.Resource.ModelPath,token,false);
                    Log($"{clip} {motion.Summary} {motion.Duration}s");
                    Log("DONE");return;
                }
            }
            throw new Exception("No monster animation decoded");
        }
        if(database=="--sequence")
        {
            if(Environment.GetCommandLineArgs() is [..,var db,_] && File.Exists(db))settings.Database=db;
            using var game=new Session(root,Environment.GetCommandLineArgs().Last(),Language.ChineseSimplified);
            var library=new StudioLibrary(game,settings);
            if(!root.Contains("bench",StringComparison.OrdinalIgnoreCase))
            foreach(int id in new[]{141,144})
            {
                var choices=library.Resolve(library.Browse(5,token).First(a=>a.Id==id),null,token);
                var skill=choices.First(c=>c.Path.EndsWith(".pap"));
                var events=skill.Sequence??choices;
                var effects=events.Where(c=>c.Path.EndsWith(".avfx")).ToArray();
                using var spell=new PlaybackPanel(game.Packs,game.Packs.GetFile(skill.Path).GetData(),()=>null,skill.Clip,true,
                    effects,skill.Frame,skill.Path,autoEffects:true,sequence:skill.Sequence,self:skill.Self,game:game,settings:settings);
                var window=new Window{Content=spell,Width=840,Height=700,ShowActivated=false,ShowInTaskbar=false,Position=new PixelPoint(-30000,-30000)};
                window.Show();
                try
                {
                    var view=spell.GetVisualDescendants().OfType<GpuView>().Single();
                    for(int j=0;j<250&&(view.Model==null||view.Fx==null);j++)await Task.Delay(80);
                    Require(view.TargetSpan==5,"Default ranged framing");
                    var range=spell.GetVisualDescendants().OfType<ComboBox>().Single(x=>x.SelectedItem?.ToString()=="Target 5m");
                    range.SelectedIndex=0;
                    Require(view.TargetSpan==0,"Self framing");
                    range.SelectedIndex=3;
                    Require(view.TargetSpan==10,"Distant framing");
                    range.SelectedIndex=2;
                    if(id==141)Require(effects.Count(c=>c.Path.EndsWith("mgc_fire1t0t.avfx"))==1,"Single impact");
                    if(id==141)
                    {
                        var button=spell.GetVisualDescendants().OfType<Button>().Single(x=>x.Content?.ToString()=="Target model");
                        var flyout=(Avalonia.Controls.Flyout)button.Flyout!;
                        flyout.ShowAt(button);
                        await Task.Delay(150);
                        var list=((Control)flyout.Content!).GetVisualDescendants().OfType<ListBox>().Single();
                        for(int j=0;j<150&&!list.Items.OfType<Named<object?>>().Any(x=>x.Value is Xiv.ModelChara);j++)await Task.Delay(80);
                        list.SelectedItem=list.Items.OfType<Named<object?>>().First(x=>x.Value is Xiv.ModelChara m&&m.Model==37);
                        for(int j=0;j<750&&!button.IsEnabled;j++)await Task.Delay(80);
                    }
                    else await spell.SetTarget(game,new CharacterPreset());
                    Require(view.TargetSize>0,"Missing target model");
                    Require(spell.ReactionDuration>0&&spell.Impacts.SequenceEqual(new[]{id==141?86:27}),"Expected one damage cue");
                    var target=spell.TargetMotion!;
                    var points=target.Scene.Parts.SelectMany(p=>p.Positions);
                    target.Sample(.1f);
                    var idle=points.ToArray();
                    target.Sample(.1f,.13f);
                    var delta=idle.Zip(points,System.Numerics.Vector3.Distance).Max();
                    Log($"Hit displacement {delta}");
                    Require(delta>.0001f&&delta<view.TargetSize,"Target deformation");
                    target.Sample(.1f);
                    Require(idle.SequenceEqual(points),"Target seek recovery");
                    Log($"Target {view.TargetSize} reaction {spell.ReactionDuration} at {string.Join(",",spell.Impacts)}");
                    range.SelectedIndex=0;
                    Require(view.TargetSize==0,"Self must hide target");
                    range.SelectedIndex=2;
                    Require(view.TargetSize>0,"Restore target");
                    var slider=spell.GetVisualDescendants().OfType<Slider>().Single();
                    int cue=effects.First(c=>c.Path.Contains(id==141?"fire1c0t":"thnd1c0c")).Frame;
                    foreach(int frame in new[]{-15,3,8,17,25,31,35})
                    {
                        slider.Value=(cue+frame-skill.Frame)/30d;
                        var shot=await view.Capture().WaitAsync(TimeSpan.FromSeconds(5));
                        Pictures.SavePng(shot,Path.Combine(scratch,$"range{id}f{frame}.png"));
                        Log($"{id} {frame} {view.ParticleVertices} {view.Backend} {view.DirectError}");
                    }
                }
                finally{window.Close();}
            }
            var battle=AssetInspector.TimelineEvents(game.Packs.GetFile("chara/action/ws/bt_swd_sld/wsh001.tmb").GetData()).ToArray();
            var timed=battle.Where(c=>c.Timing!=null).OrderBy(c=>c.Frame).ToArray();
            Require(timed.Length>=2&&timed[0].Timing!.Value is {Frames:12,Start:0,End:16}&&timed[1].Frame==11&&
                Math.Abs(timed[0].Timing!.Value.Sample(.2f,30)-8/30f)<.0001&&
                Math.Abs(timed[1].Timing!.Value.Sample(0,30)-11/30f)<.0001,"Fast Blade timing");
            Log("Fast Blade C010 remapping OK");
            var item=library.Browse(5,token).First(a=>a.Id==5);
            var first=library.Resolve(item,null,token).First();
            var steps=first.Sequence??throw new Exception("Missing Teleport sequence");
            var maskPixels=SaintCoinach.Imaging.ImageConverter.GetA8R8G8B8([0,80,125,255,7],SaintCoinach.Imaging.ImageFormat.A8,2,2);
            Require(maskPixels.SequenceEqual(new byte[]{255,255,255,0,255,255,255,80,255,255,255,125,255,255,255,255}),"A8 coverage and mip boundary");
            Log("Teleport cast asset available "+game.Packs.FileExists("vfx/common/eff/cmpp_djcas0c.avfx"));
            var release=steps.Single(c=>c.Path.EndsWith("pop_tlep1t0h.avfx"));
            Require(steps.Any(s=>s.Frame==release.Frame&&s.Clip?.EndsWith("_3b")==true),"Teleport release cue");
            Log($"Self {first.Self} sequence "+string.Join(",",steps.Select(s=>s.Frame+" "+(s.Clip??s.Path))));
            using var panel=new PlaybackPanel(game.Packs,game.Packs.GetFile(first.Path).GetData(),()=>null,first.Clip,true,
                steps.Where(s=>s.Path.EndsWith(".avfx")).ToArray(),first.Frame,first.Path,autoEffects:true,sequence:steps,self:first.Self);
            var w=new Window{Content=panel,Width=850,Height=750,ShowActivated=false,ShowInTaskbar=false,Position=new PixelPoint(-30000,-30000)};
            w.Show();
            try
            {
                var gpu=panel.GetVisualDescendants().OfType<GpuView>().Single();
                for(int j=0;j<250&&(gpu.Model==null||gpu.Fx==null);j++)await Task.Delay(80);
                Log($"{gpu.Backend} {gpu.DirectError} {panel.MotionCount} clips {panel.EndTime()}s");
                Require(panel.MotionCount>=2&&gpu.Fx!=null,"Load sequence");
                var seek=panel.GetVisualDescendants().OfType<Slider>().Single();
                foreach(int frame in new[]{30,110,149,155,160,166,171,178})
                {
                    seek.Value=frame/30d;
                    var picture=await gpu.Capture().WaitAsync(TimeSpan.FromSeconds(5));
                    Pictures.SavePng(picture,Path.Combine(scratch,"teleportF"+frame+".png"));
                    if(frame==178)Require(gpu.ActorVisibility==0,"Teleport C094 fade");
                    if(frame==166)Require(gpu.ActorVisibility==1&&gpu.ParticleVertices>0,"Teleport raised hand and flash");
                    Log($"Frame {frame} vertices {gpu.ParticleVertices}");
                }
                foreach(var (step,i) in steps.Where(s=>s.Path.EndsWith(".pap")).Select((s,i)=>(s,i)).Reverse())
                {
                    seek.Value=step.Frame/30d+.15;
                    Require(panel.MotionIndex==i,"Seek segment "+i);
                    var shot=await gpu.Capture().WaitAsync(TimeSpan.FromSeconds(5));
                    Pictures.SavePng(shot,Path.Combine(scratch,"teleport"+i+".png"));
                    Log($"Step {i} particles {gpu.ParticleVertices} {gpu.Backend} {gpu.DirectError}");
                }
            }
            finally{w.Close();}
            Log("DONE");return;
        }
        if(database=="--studio-layout")
        {
            using var game=new Session(root,Environment.GetCommandLineArgs().Last(),Language.ChineseSimplified);
            var library=new StudioLibrary(game,settings);
            foreach(var n in new[]{"Action","TerritoryType","PlaceName","ActionTimeline","ActionCastTimeline","VFX","Omen"})
            {
                var preview=new Sheet(game,n,token);
                Log($"{n} {preview.Status} "+string.Join(" ",preview.Fields.Where(f=>!f.Name.StartsWith("#")).Take(16).Select(f=>f.Name)));
            }
            foreach(int type in new[]{5,4})
            {
                try{
                    var items=(type==4?Subject.Browse(game,type,token):library.Browse(type,token)).ToArray();
                    Log($"{type} {items.Length} {string.Join(" / ",items.Take(3).Select(x=>x.Name))}");
                    Require(items.Length>0,"No entries");
                    if(type==5)
                    {
                        var clips=items.Take(200).SelectMany(x=>library.Resolve(x,null,token)).Take(3).ToArray();
                        Require(clips.Length>0,"Action resources");
                        Log(string.Join(" ",clips.Select(c=>c.Path)));
                    }
                    else
                    {
                        bool Has(Subject x,string path)=>x.Model is TerrainSource t && game.Packs.FileExists("bg/"+t.Bg.Split("/level/")[0]+"/"+path);
                        Log("ex6: "+string.Join(" ",items.Select(x=>((TerrainSource)x.Model).Bg).Where(x=>x.Contains("ex6")).Take(10)));
                        Require(items.Select(VersionKey.StudioId).Distinct().Count()==items.Length,"Duplicate territory ID");
                        var present=items.Where(x=>Has(x,"level/bg.lgb")||Has(x,"level/planmap.lgb")||Has(x,"bgplate/terrain.tera")).ToArray();
                        Log($"{present.Length} with files");
                        Require(present.Length>0,"Missing levels");
                        foreach(var area in present.Take(4))
                        {
                            var scene=area.Load(game,null,false,"All",token);
                            Log($"{area.Name} {scene.Triangles} triangles");
                        }
                    }
                }catch(Exception ex){Log(ex.ToString());throw;}
            }
            Log("DONE");
            return;
        }
        if(database=="--desktop"){await DesktopChecks.Run(root,settings,scratch,Log);return;}
        if(database=="--idle-history")
        {
            settings.VersionDirectory=Path.Combine(Settings.Folder,"idle");
            settings.ShareVersions=settings.PullVersions=false;
            settings.Clients=[root];
            var idleWindow=new Shell(null,settings,true){ShowInTaskbar=false,ShowActivated=false,Position=new PixelPoint(-30000,-30000)};
            idleWindow.Show();
            try
            {
                await idleWindow.Connect(10,root,Language.ChineseSimplified,Environment.GetCommandLineArgs().Last());
                Require(idleWindow.Data!=null,"Connect");
                idleWindow.StartIdleService();
                await Task.Delay(40000);
                Require(!Directory.Exists(settings.VersionDirectory),"Unexpected early scan");
                Log("No scan before idle threshold");
                for(int i=0;i<120 && !idleWindow.IdleStatus.Contains("1 new");i++)await Task.Delay(1000);
                Log(idleWindow.IdleStatus);
                Require(VersionStore.Read(settings.VersionDirectory).Length==1,"Idle scan");
                Log("DONE");
            }
            finally{idleWindow.Close();}
            return;
        }
        if(database=="--hub-test"){await Task.Run(()=>HubChecks.Run(settings,root,Log));return;}
        if(database is "--versions" or "--inline")
        {
            var window=new Shell(null,settings,true){ShowInTaskbar=false,ShowActivated=false,Position=new PixelPoint(-30000,-30000)};
            window.Show();
            async Task WaitFor(Func<bool> ready,string message)
            {
                for(int i=0;i<200;i++){await Task.Delay(80);if(ready())return;}
                throw new InvalidOperationException(message);
            }
            IEnumerable<T> Controls<T>() where T:Control=>window.GetVisualDescendants().OfType<T>();
            void Click(string button)
            {
                var b=Controls<Button>().First(x=>x.Content as string==button||ToolTip.GetTip(x) as string==button);
                Require(b.IsEnabled,button+" disabled");
                b.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            }
            try
            {
                if(settings.Paths is {} feed)await Task.Run(()=>feed.Feed().Update(token));
                await window.Connect(9,root,Language.ChineseSimplified,Environment.GetCommandLineArgs().Last());
                var versions=VersionStore.Read();
                var selected=versions.First(v=>v.Info.Stamp==VersionStore.Stamp(window.Data));
                var baseline=versions.First(v=>v.Info.Client=="DawnTrail");
                Log(selected.ToString());
                if(database=="--inline")
                {
                    async Task Check(string name,Func<bool> ready)
                    {
                        await WaitFor(ready,name);
                        Log(name+" OK");
                    }
                    ComboBox Mode(string label)=>Controls<ComboBox>().First(c=>c.Items.Cast<object>().Contains(label));
                    bool Count(string s)=>Controls<TextBlock>().Any(t=>t.Text?.Contains(s)==true);
                    async Task Capture(string page)
                    {
                        await Task.Delay(350);
                        using var shot=new RenderTargetBitmap(new PixelSize((int)window.Bounds.Width,(int)window.Bounds.Height));
                        shot.Render((Control)window.Content!);
                        shot.Save(Path.Combine(scratch,page+".png"),new PngBitmapEncoderOptions());
                    }
                    Require(settings.Notes.Count==37 && settings.Notes["1"]=="Crafting & Gathering Action","Legacy labels");
                    settings.Notes["1"]="Local edit";
                    settings.ImportRemarks(Path.Combine(AppContext.BaseDirectory,"IconRemarks.json"));
                    Require(settings.Notes["1"]=="Local edit","Preserve local remarks");
                    Log("37 remarks and local precedence OK");
                    window.Navigate(0,"Action");
                    await Check("Data loaded",()=>Controls<DataGrid>().Any(d=>d.Columns.Count>0));
                    Mode("New rows").SelectedItem="New rows";
                    string Total(string name)=>$"{new Sheet(window.Data,name,token).Keys.Length:N0} rows";
                    var totalAction=Total("Action");
                    var totalScaling=Total("ActionScaling");
                    await Check("Action rows",()=>Count(totalAction)&&Controls<ListBox>().Any(l=>l.Items.Contains("Action")));
                    var tables=Controls<ListBox>().Single(x=>x.Items.Cast<object>().Contains("Action"));
                    await Check("Sheet list counts",()=>tables.ItemTemplate!=null);
                    tables.ScrollIntoView("Action");
                    await Check("Action badge",()=>Controls<TextBlock>().Any(x=>x.Text=="+3,200"));
                    tables.SelectedItem="ActionScaling";
                    await Check("Subrow difference",()=>Count(totalScaling));
                    await Capture("inline-rows");
                    Mode("New sheets").SelectedItem="New sheets";
                    await Check("Sheet difference",()=>tables.ItemCount==65);
                    await Capture("inline-sheets");
                    Mode("New rows").SelectedIndex=0;
                    await Check("Restore all",()=>tables.ItemCount==1281);
                    window.Navigate(3);
                    await Check("Studio loaded",()=>Controls<ComboBox>().Any(x=>x.SelectedItem as string=="Equipment"));
                    var categories=Mode("Monsters");
                    categories.SelectedItem="Monsters";
                    Mode("New only").SelectedItem="New only";
                    await Check("20 new monsters",()=>Controls<ListBox>().Any(x=>x.ItemsSource is Subject[] && x.ItemCount==20));
                    await Capture("inline-studio");
                    Mode("New only").SelectedIndex=0;
                    await Check("Monster table",()=>Controls<ListBox>().Any(x=>x.ItemsSource is Subject[] && x.ItemCount>100));
                    var subjects=Controls<ListBox>().First(x=>x.ItemsSource is Subject[]);
                    subjects.SelectedItem=subjects.Items.OfType<Subject>().First(x=>x.Id==423);
                    await Check("Monster animation index",()=>Controls<ListBox>().Any(x=>x.ItemsSource is PapFile.MonsterAnimation[] && x.ItemCount==4));
                    var animations=Controls<ListBox>().First(x=>x.ItemsSource is PapFile.MonsterAnimation[]);
                    animations.SelectedIndex=0;
                    await Check("Monster playback",()=>Count("15 tracks"));
                    await Capture("inline-monster");
                    Click("Back to model");
                    Mode("New only").SelectedItem="New only";
                    categories.SelectedItem="VFX";
                    await Check("158 new effects",()=>Controls<ListBox>().Any(x=>x.ItemsSource is Subject[] && x.ItemCount==158));
                    window.Navigate(1);
                    await Check("Icons loaded",()=>Count("4,364 icons"));
                    Mode("New icons").SelectedItem="New icons";
                    await Check("107 new icons",()=>Count("107 icons"));
                    Mode("New sets").SelectedItem="New sets";
                    await Check("One new set",()=>Controls<ListBox>().Any(x=>x.ItemCount==2 && x.Items.Cast<object>().Contains("783000")));
                    Log("DONE");
                    return;
                }
                foreach(var k in new[]{"Sheets","Rows","Studio","Icons","Icon sets","Files","Maps"})
                {
                    var totals=await Task.Run(()=>VersionStore.Counts(selected,baseline,k,token));
                    Log(k+" only in target: "+totals.Values.Sum());
                }
                await WaitFor(()=>Controls<ListBox>().Any(x=>x.SelectedItem is VersionKey {Kind:"Sheets"}),"Sheet results");
                var kind=Controls<ComboBox>().Single(x=>x.SelectedItem as string=="Sheets");
                kind.SelectedItem="Studio";
                await WaitFor(()=>Controls<ListBox>().Any(x=>x.SelectedItem is VersionKey {Kind:"Studio"}),"Studio groups");
                var groups=Controls<ListBox>().Single(x=>x.SelectedItem is Coverage);
                groups.SelectedItem=groups.Items.Cast<Coverage>().Single(c=>c.Scope=="Monsters");
                await WaitFor(()=>Controls<ListBox>().Any(x=>x.SelectedItem is VersionKey {Scope:"Monsters"}) && Controls<TextBox>().Any(x=>x.Text?.Contains("First observed")==true),"Timeline");
                await Task.Delay(400);
                using(var snap=new RenderTargetBitmap(new PixelSize((int)window.Bounds.Width,(int)window.Bounds.Height)))
                {
                    snap.Render((Control)window.Content!);
                    snap.Save(Path.Combine(scratch,"versions.png"),new PngBitmapEncoderOptions());
                }
                Click("Filter page");
                await WaitFor(()=>Controls<ListBox>().Any(x=>x.SelectedItem is Subject && x.ItemCount==window.Selection?.Keys.Count),"Filtered Studio");
                Log($"Studio filter {window.Selection!.Keys.Count}");
                Click("Version history");
                await WaitFor(()=>Controls<ListBox>().Any(x=>x.SelectedItem is VersionKey {Scope:"Monsters"} && x.ItemCount==1),"Reverse lookup");
                var row=VersionStore.Find(selected,null,"Rows","ActionScaling","1.1",true,token).Single();
                window.OpenVersion(row,null);
                await WaitFor(()=>Controls<DataGrid>().Any(x=>x.SelectedItem is GridRow r && r.Key.ToString()=="1.1"),"Subrow");
                Click("Version history");
                await WaitFor(()=>Controls<ListBox>().Any(x=>x.SelectedItem is VersionKey {Id:"1.1",Scope:"ActionScaling"}),"Subrow history");
                Log("Subrow jump and reverse OK");
                var icon=VersionStore.Find(selected,baseline,"Icons","Icon","",false,token).First();
                window.OpenVersion(icon,null);
                await WaitFor(()=>Controls<TextBlock>().Any(x=>x.Text=="Icon  "+icon.Id),"Icon jump");
                Click("Version history");
                await WaitFor(()=>Controls<ListBox>().Any(x=>x.SelectedItem is VersionKey {Kind:"Icons"} v && v.Id==icon.Id),"Icon history");
                var set=VersionStore.Find(selected,baseline,"Icon sets","Set","",false,token).First();
                window.OpenVersion(set,null);
                await WaitFor(()=>Controls<ListBox>().Any(x=>x.SelectedItem as string==set.Id),"Icon set jump");
                Click("Version history");
                await WaitFor(()=>Controls<ListBox>().Any(x=>x.SelectedItem is VersionKey {Kind:"Icon sets"} v && v.Id==set.Id),"Set history");
                Log("Icon and set jump and reverse OK");
                var map=VersionStore.Find(selected,null,"Maps","Map","",false,token).First();
                window.OpenVersion(map,null);
                await WaitFor(()=>Controls<ListBox>().Any(x=>x.SelectedItem is Named<Xiv.Map> v && v.Value.RowId.ToString()==map.Id),"Map jump");
                Click("Version history");
                await WaitFor(()=>Controls<ListBox>().Any(x=>x.SelectedItem is VersionKey {Kind:"Maps"} v && v.Id==map.Id),"Map history");
                Log("Map jump and reverse OK");
                var file=VersionStore.Find(selected,null,"Files","0a0000","exd/root.exl",false,token).First();
                window.OpenVersion(file,null);
                await WaitFor(()=>Controls<ListBox>().Any(x=>x.SelectedItem is Asset a && a.Path=="exd/root.exl"),"Explorer jump");
                Click("Version history");
                await WaitFor(()=>Controls<ListBox>().Any(x=>x.SelectedItem is VersionKey v && v.Id==file.Id),"File history");
                Log("File lookup OK");
                window.Navigate(10);
                await WaitFor(()=>Controls<Button>().Any(b=>b.Content as string=="Save & sync"),"Sharing page");
                await Task.Delay(300);
                using(var view=new RenderTargetBitmap(new PixelSize((int)window.Bounds.Width,(int)window.Bounds.Height)))
                {
                    view.Render((Control)window.Content!);
                    view.Save(Path.Combine(scratch,"sharing.png"),new PngBitmapEncoderOptions());
                }
                Log("Sharing UI OK");
            }
            finally{window.Close();}
            Log("DONE");return;
        }
        if(database=="--capture-version")
        {
            var args=Environment.GetCommandLineArgs();
            var folder=args[^3];
            var label=args[^2];
            settings.Root=Settings.ClientRoot(root);
            if(settings.Paths is {} catalog)await Task.Run(()=>catalog.Feed().Update(token));
            using var game=new Session(root,args[^1]=="-"?"":args[^1],Language.ChineseSimplified);
            var version=await Task.Run(()=>VersionStore.Capture(game,settings,label,folder,Log,token));
            foreach(var g in VersionStore.Scopes(version).GroupBy(x=>x.Kind))
                Log($"{g.Key}: {g.Sum(x=>x.Count)} · {g.Count(x=>x.Warning!="")} notices");
            foreach(var scope in VersionStore.Scopes(version).Where(s=>s.Warning!="").Take(20))Log(scope+" "+scope.Warning);
            Log(version.File);
            Log("DONE");
            return;
        }
        if (database == "--schema-client")
        {
            var bench = Environment.GetCommandLineArgs().Last();
            var shellTest = new Shell(null, settings, true) { ShowInTaskbar = false, ShowActivated = false, Position = new PixelPoint(-30000,-30000) };
            shellTest.Show();
            async Task<SaintCoinach.Schema.Editor.ViewModels.MainViewModel> Loaded()
            {
                for (int i=0; i<400; i++)
                {
                    await Task.Delay(100);
                    if (shellTest.Host.GetVisualDescendants().OfType<SaintCoinach.Schema.Editor.Views.SchemaView>()
                        .FirstOrDefault()?.DataContext is SaintCoinach.Schema.Editor.ViewModels.MainViewModel {IsBusy:false} vm)
                    {
                        Log(vm.Status);
                        Require(vm.Sheets.Count > 0,"Embedded Schema load");
                        return vm;
                    }
                }
                throw new TimeoutException("No embedded Schema view");
            }
            try
            {
                await shellTest.Connect(0, root);
                await shellTest.Connect(5, bench);
                var vm = await Loaded();
                var preview = new Sheet(shellTest.Data, "Item", token);
                Log(preview.Status);
                Require(preview.Fields.Any(f=>f.Name.StartsWith('~')), "No provisional column names");
                var before = vm.DefinitionsPath;
                string Digest(string dir) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                    Directory.GetFiles(dir,"*.json",SearchOption.AllDirectories).Order().SelectMany(File.ReadAllBytes).ToArray()));
                var original = Digest(before);
                var ids = shellTest.Data.Excel.InstalledSheets.ToHashSet();
                Require(ids.SetEquals(vm.Sheets.Select(x=>x.Name)), "Client sheet list mismatch");
                vm.OnlyExh = true;
                Log($"Changed {vm.Sheets.Count(x=>!x.NewSheet)}, new {vm.Sheets.Count(x=>x.NewSheet)}");
                vm.SelectedSheetItem = vm.Sheets.Single(x=>x.Name=="Item");
                for(int i=0;i<100 && vm.Sheet==null;i++) await Task.Delay(100);
                Require(vm.Sheet?.CanMigrate == true,"Item migration unavailable");
                await Task.Delay(250);
                using (var screenshot = new RenderTargetBitmap(new PixelSize((int)shellTest.Bounds.Width, (int)shellTest.Bounds.Height)))
                {
                    screenshot.Render((Control)shellTest.Content!);
                    screenshot.Save(Path.Combine(scratch, "schema.png"), new PngBitmapEncoderOptions());
                }
                Require(vm.OldDataPath == Settings.ClientRoot(root), "Previous client missing");
                var migrate = shellTest.Host.GetVisualDescendants().OfType<Button>().Single(x=>x.Content as string=="Migrate to new copy");
                migrate.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                for(int i=0;i<1200 && settings.Definitions=="";i++) await Task.Delay(100);
                Require(Directory.Exists(settings.Definitions) && settings.Definitions!=before,"No migration copy");
                var migratedVm = await Loaded();
                Log("Migration folder " + settings.Definitions);
                foreach(var row in File.ReadLines(Path.Combine(settings.Definitions,"migration.tsv")).Where(x=>x.StartsWith("Item\t") || x.StartsWith("Action\t") || x.Contains("\tSkipped\t")).Take(12)) Log(row);
                Require(Digest(before)==original,"Source definitions modified");
                Require(vm.Sheets.Count > 0 && migratedVm.Sheets.Any(s => s.Name == "ItemRepairResource" && !s.HasVersion),
                    "An empty migration must not be promoted");
                var migratedItem = new Sheet(shellTest.Data,"Item",token);
                Log($"Item: {migratedItem.Status} {migratedItem.Fields.Count(f=>!f.Name.StartsWith('#'))} named");
                Require(migratedItem.Fields.Any(f=>!f.Name.StartsWith('#')), "No Item columns");
                var nested = migratedVm.Sheets.First(x => x.NewSheet && x.Name.Contains('/') && x.ColumnCount > 0);
                migratedVm.SelectedSheetItem = nested;
                for(int i=0; i<100 && migratedVm.Sheet?.Title!=nested.Name; i++) await Task.Delay(100);
                Require(migratedVm.Sheet?.Title == nested.Name,"No nested sheet");
                migratedVm.RenameRow(migratedVm.Sheet!.Rows[0],"TestColumn");
                Require(migratedVm.HasUnsavedChanges,"Embedded edit failed");
                migratedVm.SaveCommand.Execute(null);
                Require(!migratedVm.HasUnsavedChanges,"Embedded save failed");
                shellTest.Jump(nested.Name);
                for(int i=0; i<100 && shellTest.Host.GetVisualDescendants().OfType<SaintCoinach.Schema.Editor.Views.SchemaView>().Any();i++) await Task.Delay(100);
                Require(new Sheet(shellTest.Data,nested.Name,token).Fields[0].Name=="TestColumn","Runtime reload failed");
                Log("Nested edit/save/reload OK " + nested.Name);
                var copy = settings.Definitions;
                await shellTest.Connect(0, root);
                Require(settings.Definitions=="" && shellTest.Data.Game.CheckSheet("Item",shellTest.Data.Lang).Compatible,"Client definition leaked");
                await shellTest.Connect(0, bench);
                Require(settings.Definitions==copy && Settings.Load().DefinitionsFor(Settings.ClientRoot(bench))==copy,"Client copy lost");
                var feed = settings.Paths!.Feed();
                await Task.Run(()=>feed.Update(token));
                var scanResult = await Task.Run(()=>SaintCoinach.Paths.AutomaticReview.Scan(bench,Path.Combine(scratch,"scan"),Path.Combine(scratch,"review"),feed,copy,Log,token));
                Log($"Approved {scanResult.Approved}, pending {scanResult.Pending}");
                Require(scanResult.Approved==0,"Single-index auto approval");
            }
            finally { shellTest.Close(); }
            Log("DONE");
            return;
        }
        if (database == "--switch-client")
        {
            string other = Environment.GetCommandLineArgs().Last();
            var window = new Shell(null, settings, true) { ShowInTaskbar = false, ShowActivated = false, Position = new PixelPoint(-30000,-30000) };
            window.Show();
            try
            {
                window.Navigate(6);
                Require(settings.Clients.Count == 0, "Unexpected preset clients");
                await Task.Delay(350);
                var entry = window.Host.GetVisualDescendants().OfType<TextBox>().Single(x => x.PlaceholderText == "Game folder, game or sqpack");
                entry.Text = root;
                var add = window.Host.GetVisualDescendants().OfType<Button>().Single(x => x.Content as string == "Add and connect");
                add.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                for (int i = 0; i < 200 && window.Data == null; i++) await Task.Delay(50);
                Require(window.Data != null, "Workspace add failed");

                var first = window.Data!.Packs.DataDirectory.FullName;
                Log("First: " + first);
                window.Navigate(6);
                await window.Connect(0, other);
                var bench = window.Data;
                Log("Second: " + bench.Packs.DataDirectory.FullName);
                Require(settings.Clients.Count == 2 && bench.Packs.DataDirectory.FullName != first, "Switch failed");
                await Task.Delay(650);
                var item = new Sheet(bench, "Item", token);
                var action = new Sheet(bench, "Action", token);
                Log($"Item: {item.Keys.Length} {item.Status}, Action: {action.Keys.Length} {action.Status}");
                Require(item.Keys.Length > 0 && action.Keys.Length > 0, "No rows");
                using (var repo = new SaintCoinach.Schema.GameData.SqPackRepository(other))
                    Require(repo.ReadFile("exd/root.exl")!.Length > 0, "Schema index2");
                foreach (var pack in bench.Archives.Where(x => x.Id >> 8 == 0x206 || x.Id == 0x060000))
                {
                    var entries = Asset.List(bench, pack, "", token);
                    Log($"{pack.Name}: {entries.Length}, first file {entries[0].Open().GetData().Length} bytes");
                }
                Require(bench.Archives.Any(x => x.Id >> 8 == 0x206 && x.DVariant), "Missing ex6 .d archives");
                var icons = await Task.Run(() => Pictures.Scan(bench, token));
                Require(icons.Length > 0, "No index2 icons");
                Log($"Icons: {icons.Length}");
                Log(Pictures.LoadIcon(bench, icons[0], false, true, 108, token).Info);
                await window.Connect(6, Path.Combine(other,"game","sqpack"));
                Require(settings.Clients.Count == 2, "Duplicate client");
                var active = window.Data;
                await window.Connect(6, scratch);
                Require(window.Data == active && settings.Root == Settings.ClientRoot(other) && settings.Clients.Count == 2, "Failed connection replaced session");
                var picker = window.GetVisualDescendants().OfType<ComboBox>().Single(c => c.SelectedItem is Named<string>);
                picker.SelectedIndex = 0;
                for (int i = 0; i < 200 && window.Data == active; i++) await Task.Delay(50);
                Require(window.Data.Packs.DataDirectory.FullName == first, "Selector did not switch back");
                window.RemoveClient(Settings.ClientRoot(other));
                Require(Settings.Load().Clients.Count == 1, "Removal not saved");
                window.RemoveClient(settings.Root);
                Require(Settings.Load().Clients.Count == 0 && window.Data == null, "Disconnect failed");
                Log("Selector, duplicate, rollback, persistence and removal passed");
            }
            finally { window.Close(); }
            Log("DONE");
            return;
        }
        var bundled=database==""?settings.Paths?.Feed():null;
        if(bundled!=null) await bundled.Update(token);
        var audioCases = new List<byte[]>();
        var samples = new List<Scene>();
        int[] mixedIds = [];
        foreach (var format in new[] { ImageFormat.Dxt1, ImageFormat.Dxt3, ImageFormat.Dxt5, ImageFormat.BC5, ImageFormat.BC7 })
        {
            var bytes = new byte[64 * 48 * (format == ImageFormat.Dxt1 ? 8 : 16)];
            new Random(42).NextBytes(bytes);
            var expected = new Pixels(256, 192, ImageConverter.GetA8R8G8B8(bytes, format, 256, 192)).Fit(41);
            var actual = TextureDecoder.SampleBlocks(bytes, format, 256, 192, 41, token);
            Require(expected.Bgra.SequenceEqual(actual.Bgra), format + " sampling mismatch");
        }
        Log("5 compressed formats match full decode");
        using var session = await Task.Run(() => new Session(root, "", Language.None));
        Log("Session " + session.Lang);
        if(bundled!=null)
        {
            await Task.Run(()=>{
                var library=new StudioLibrary(session,settings);
                foreach(int c in new[]{5,6,7,8,9,10,11,12,13,14,15})
                {
                    var subjects=library.Browse(c,token).ToArray();
                    var sample=c switch
                    {
                        5=>subjects.First(x=>x.Id==9),
                        6=>subjects.First(x=>x.Id==1),
                        7=>subjects.First(x=>x.Name.EndsWith("emote/cry")),
                        8=>subjects.First(x=>x.Name.EndsWith("cbna_add_dmg_f")),
                        _=>subjects.First(x=>x.Id>0||c>=14)
                    };
                    var refs=library.Resolve(sample,null,token);
                    Log($"Studio {StudioLibrary.Categories[c]} {subjects.Length}   {sample.Name} => {string.Join(" | ",refs.Take(4).Select(x=>x.ToString()))}");
                    Require(refs.Length>0,"Studio unresolved "+sample.Name);
                    if(c==13)
                    {
                        var weapon=refs[0];
                        var bytes=session.Packs.GetFile(weapon.Path).GetData();
                        var (skeleton,model)=Motion.Defaults(bytes);
                        var selected=PapFile.ReadClips(bytes).First(c=>c.Name==weapon.Clip);
                        var animation=new Motion(session.Packs,bytes,selected.Index,skeleton,model,token);
                        animation.Sample(animation.Duration/2);
                        Log("Weapon preview "+animation.Summary);
                    }
                    if(c==5)Require(refs.Any(x=>x.Path.EndsWith(".avfx"))&&refs.Any(x=>x.Clip!=null),"Action timeline references");
                }
            });
        }
        if(session.Packs.TryGetFile("vfx/benchmark/eff/de0.avfx",out var avfx))
        {
            const string facial="chara/human/c0201/animation/f0209/resident/face.pap";
            if(session.Packs.TryGetFile(facial,out var faceFile))
            {
                var bytes=faceFile.GetData();
                var rig=Motion.SelectRig(session.Packs,bytes,facial);
                int fallback=0;
                var faceClips=PapFile.ReadClips(bytes);
                foreach(var face in faceClips)
                {
                    int index=face.Index;
                    if(index<0)continue;
                    var clip=Motion.Preview(session.Packs,bytes,index,rig.Skeleton,rig.Model,token,true);
                    clip.Sample(clip.Duration*.5f);
                    if(clip.PreviewFace!=null)fallback++;
                }
                Log($"Face clips {faceClips.Length} · alternate rigs {fallback}");
            }
            await CheckEffects(session,avfx.GetData());
            var preview=new Playback(session.Packs,"vfx/benchmark/eff/de0.avfx",avfx.GetData(),()=>null)
                {ShowActivated=false,ShowInTaskbar=false,Position=new PixelPoint(-30000,-30000)};
            preview.Show();
            try
            {
                var seek=preview.GetVisualDescendants().OfType<Slider>().First();
                for(int wait=0;wait<100&&seek.Value==0;wait++)await Task.Delay(50);
                Require(seek.Value>0 && preview.GetVisualDescendants().OfType<GpuView>().Any(x=>x.Fx!=null),"Effect playback window");
            }
            finally{preview.Close();}
            Log("Effect playback window OK");
        }
        foreach(var path in new[]{"chara/monster/m0001/animation/a0001/bt_common/event/event_excited.pap","chara/human/c0101/animation/a0001/bt_common/resident/idle.pap"})
        {
            if(!session.Packs.TryGetFile(path,out var asset))continue;
            var pap=asset.GetData();
            var (sk,models)=Motion.Defaults(pap);
            var preview=new Playback(session.Packs,path,pap,()=>null)
                {ShowActivated=false,ShowInTaskbar=false,Position=new PixelPoint(-30000,-30000)};
            preview.Show();
            try
            {
                var seek=preview.GetVisualDescendants().OfType<Slider>().First();
                for(int wait=0;wait<150&&seek.Value==0;wait++)await Task.Delay(50);
                Require(seek.Value>0 && preview.GetVisualDescendants().OfType<GpuView>().Any(x=>x.Model!=null),"PAP playback window");
            }
            finally{preview.Close();}
            Log("PAP playback window OK");
            foreach(var model in models.Split('+',StringSplitOptions.TrimEntries))
            {
                var def=((SaintCoinach.Graphics.ModelFile)session.Packs.GetFile(model)).GetModelDefinition();
                void Visit(AssetNode p){if(p.Children!=null)foreach(var child in p.Children())Visit(child);}
                foreach(var part in AssetInspector.Model(def))Visit(part);
            }
            var animations=PapFile.ReadClips(pap);
            for(int i=0;i<animations.Length;i++)
            {
                var player=await Task.Run(()=>new Motion(session.Packs,pap,animations[i].Index,sk,models,token));
                var initialBatches=i==0 ? GpuBatch.Prepare(player.Scene,token) : [];
                var initial=player.Scene.Parts.SelectMany(m=>m.Positions).ToArray();
                for(int frame=1;frame<=12;frame++)player.Sample(player.Duration*frame/12);
                player.Sample(player.Duration*.43f);
                var current=player.Scene.Parts.SelectMany(m=>m.Positions).ToArray();
                Require(current.All(p=>float.IsFinite(p.LengthSquared()))&&!initial.SequenceEqual(current),"PAP skinning");
                if(i==0)
                {
                    var gpu=new GpuView{Model=player.Scene,Batches=initialBatches,Pose=Camera.Default};
                    var window=new Window{Content=gpu,Width=560,Height=480,ShowActivated=false,ShowInTaskbar=false,Position=new PixelPoint(-30000,-30000)};
                    window.Show();
                    try
                    {
                        var before=await gpu.Capture().WaitAsync(TimeSpan.FromSeconds(10));
                        gpu.RefreshVertices();
                        var after=await gpu.Capture().WaitAsync(TimeSpan.FromSeconds(10));
                        Require(!before.Bgra.SequenceEqual(after.Bgra),"Animation GPU redraw");
                        Pictures.SavePng(after,Path.Combine(scratch,$"motion{PapFile.ReadHeader(pap).ModelType}.png"));
                        if(session.Packs.TryGetFile("vfx/monster/gimmick6/eff/xbm_act_g05_t1x.avfx",out var post))
                        {
                            gpu.Fx=new Effect(session.Packs,post.GetData(),token);
                            gpu.FxTime=3f/60;
                            var filtered=await gpu.Capture().WaitAsync(TimeSpan.FromSeconds(10));
                            Require(!after.Bgra.SequenceEqual(filtered.Bgra),"Model screen effect");
                        }
                    }
                    finally{window.Close();}
                }
                Log($"Motion {path} #{i} {player.Summary}");
            }
        }
        await Task.Run(()=>
        {
            foreach(var path in new[]{"bgcommon/hou/common/vfx_hou_ind1/texture/glow011_b1.atex","bg/ex4/09_ocn_o5/common/vfx/texture/mask179_o.atex"})
            {
                if(!session.Packs.TryGetFile(path,out var entry))continue;
                var tex=TextureDecoder.Open(entry,path)??throw new Exception("ATEX texture");
                var pixels=TextureDecoder.Decode(tex,256,token);
                Require(pixels.Width>0 && pixels.Height>0,"ATEX preview");
                Log($"ATEX {path} {tex.Width} x {tex.Height} {tex.Format}");break;
            }
            foreach(string path in new[]{
                "ui/uld/dtr.uld","chara/action/facial/pose/cry.tmb","chara/monster/m0403/obj/body/b0009/vfx/eff/vm0001.avfx",
                "chara/human/c0101/animation/f0002/resident/face.pap","bgcommon/nature/earth/material/earth01a.mtrl",
                "shader/sm5/shpk/3dui.shpk","shader/sm5/shcd/copyps.shcd","chara/xls/bonedeformer/human.pbd",
                "chara/human/c0101/skeleton/base/b0001/eid_c0101b0001.eid","chara/xls/attachoffset/c0101.atch",
                "chara/human/c0101/skeleton/top/t0778/kdi_c0101t0778.kdb","chara/base_material/stainingtemplate.stm",
                "chara/human/c0101/skeleton/base/b0001/skl_c0101b0001.skp","chara/common/animation/skl_material.sklb",
                "chara/human/c0101/skeleton/base/b0001/phy_c0101b0001.phyb","chara/human/c0101/skeleton/met/m0002/phy_c0101m0002.phyb","bgcommon/hou/craft/0000/air_setup.sgb"})
            {
                if(!session.Packs.TryGetFile(path,out var entry))continue;
                var roots=AssetInspector.Inspect(path,entry.GetData(),token);
                Require(roots is {Length:>0} && !roots[0].Title.StartsWith("Incomplete"),path);
                int visited=0;
                void Walk(IEnumerable<AssetNode> parts)
                {
                    foreach(var part in parts)
                    {
                        if(++visited>20000)return;
                        if(part.Children!=null)Walk(part.Children());
                    }
                }
                Walk(roots!);Log($"Inspected {path} ({visited} rows)");
            }
        });
        if(!explorerOnly || assetsOnly)
        {
            await Task.Run(() =>
            {
                var item = new Sheet(session, "Item", token);
                var name = item.Fields.First(f => f.Name == "Name"); var key = new RowKey(3601, null);
                var text = item.Read(key, name, false).Text;
                Log($"Item 3601 {text}   {item.Fields.Length} fields");
                Require(!string.IsNullOrEmpty(text) && !text.Contains('⚠'), "Item name");
                var found = item.Search("#3601", [name], false, token);
                Require(found.Length == 1, "Search");
                item.Export(Path.Combine(scratch, "Item.csv"), found, item.Fields, false, token);
                var sub = new Sheet(session, "GilShopItem", token);
                Require(sub.Keys.First().Sub != null, "subrows");
                Require(sub.Search("#" + sub.Keys[0], sub.Fields, false, token).SequenceEqual(sub.Keys.Take(1)), "subrow search");
                Log("Subrows " + sub.Keys.Length);
                var layouts = session.Game.CheckLayouts(session.Lang); Log($"Layouts {layouts.Count(l => l.Compatible)} / {layouts.Count}");
                var pack = PackInfo.Find(session).First(p => p.Id == 0x0a0000);
                var assets = Asset.List(session, pack, database, token,bundled); Log($"EXD index {assets.Length} entries, {assets.Count(a => !a.Path.StartsWith('~'))} resolved");
                Require(assets.Length > 0, "archive");
                if (database != "" || bundled!=null)
                {
                    var exh = assets.First(a => a.Path.Equals("exd/item.exh", StringComparison.OrdinalIgnoreCase));
                    var matches = Asset.SearchContents([exh], "EXHF"u8.ToArray(), token);
                    Require(matches.Hits.Length == 1 && matches.Skipped == 0, "EXHF content search");
                    Require(Asset.SearchContents([exh], "EXDF"u8.ToArray(), token).Hits.Length == 0, "EXDF negative search");
                    Require(Asset.HeaderPreview(exh.Open(), exh.Path).Contains("EXH variant"), "EXH preview");
                    Require(exh.Open().GetData().AsSpan().StartsWith("EXHF"u8), "hash DB -> header");
                }
                if (session.TablesOnly)
                {
                    Log("EXD-only client. No UI or 3D archives.");
                    return;
                }
                var ui = session.Archives.Single(p => p.Id == 0x060000);
                var uiAssets = Asset.List(session, ui, database, token,bundled);
                Log($"060000 {uiAssets.Length} files, {uiAssets.Count(a => !a.Path.StartsWith('~'))} resolved");
                Require(uiAssets.Length > 100000, "UI index");
                foreach (var packId in new[] { 0x0c0000, 0x070000 })
                {
                    var soundPack = session.Archives.FirstOrDefault(p => p.Id == packId);
                    if (soundPack == null) continue;
                    var files = Asset.List(session,soundPack,database,token,bundled);
                    foreach (var asset in files.Where(a => a.Path.EndsWith(".scd")).Take(100))
                    {
                        var file = asset.Open();
                        if (file.CommonHeader.Length > 12000000) continue;
                        var sound = new SaintCoinach.Sound.ScdFile(file);
                        var entry = sound.Entries.FirstOrDefault(e => e != null);
                        if (entry == null) continue;
                        Require(sound.EntryHeaders.Length == sound.Entries.Length, "SCD header count");
                        audioCases.Add(entry.GetDecoded());
                        Log($"Audio {asset.Path} {entry.Header.Codec} {audioCases.Last().Length} bytes");
                        break;
                    }
                }
                if (Settings.Load().Paths is { } shared)
                {
                    var fromFeed = Asset.List(session,ui,"",token,shared.Feed());
                    var named = fromFeed.Count(a => !a.Path.StartsWith('~'));
                    Log($"Signed feed 06: {named} / {fromFeed.Length}");
                    Require(named > 100000 && fromFeed.Length == uiAssets.Length,"shared paths");
                }
                var known = uiAssets.First(a => a.Path.StartsWith("ui/icon/") && a.Path.EndsWith(".tex"));
                var proposal = PathProposal.Verify(known,known.Path);
                Log("Proposal " + proposal.Path + " verified " + proposal.Evidence);
                try { PathProposal.Verify(known,known.Path + "x"); throw new Exception("Path mismatch accepted"); }
                catch (InvalidDataException) { }
                var icons = Pictures.Scan(session, token);
                var history = History.Read(session, icons, false); Log("Legacy icon history " + history.Count); Log("Icons " + icons.Length);
                Require(icons.Length > 10000, "Icon directory scan");
                foreach (int id in new[] { icons[10], icons[icons.Length / 2], icons[^5] })
                {
                    var p = Pictures.LoadIcon(session, id, true, false, 108, token);
                    Log(p.Info); Require(p.Width <= 108 && p.Height <= 108, "tile size");
                    Pictures.SavePng(p, Path.Combine(scratch, id + ".png"));
                }
                var sizes = new List<(int Id, int W, int H)>();
                for (int i = 0; i < icons.Length; i += 61)
                {
                    foreach (var path in IconHelper.Paths(icons[i], session.Lang, true, false))
                        if (session.Packs.TryGetFile(path, out var asset) && asset is ImageFile image)
                        {
                            sizes.Add((icons[i], image.Width, image.Height)); break;
                        }
                }
                var sorted = sizes.OrderBy(x => (long)x.W * x.H).ToArray();
                Require(sorted.Length > 20, "mixed size sample");
                var mixed = sorted.Take(8).Zip(sorted.Reverse().Take(8)).SelectMany(pair => new[] { pair.First, pair.Second }).ToArray();
                mixedIds = mixed.Select(x => x.Id).ToArray();
                Parallel.ForEach(mixed, new ParallelOptions { MaxDegreeOfParallelism = 4 }, x =>
                {
                    var tile = Pictures.LoadIcon(session, x.Id, true, false, 108, token);
                    Require(tile.Width <= 108 && tile.Height <= 108 && tile.Bgra.Length == tile.Width * tile.Height * 4, "mixed icon dimensions");
                });
                Log($"Mixed {mixed.Length} icons from {sorted.Length} sampled: {mixed[0].W}x{mixed[0].H} to {mixed[1].W}x{mixed[1].H}");
                var map = session.Tables.Map.First(m => m.MediumImage != null).MediumImage!.Decode();
                Log($"Map {map.Width} x {map.Height}");
                foreach (bool demi in new[] { false, true })
                {
                    var files = Subject.Probe(session, demi, 1, token).ToArray();
                    Require(files.Length > 0 && files.All(f => session.Packs.FileExists((string)f.Model)), "Model path scan");
                    Log($"Model 1 demi={demi}: {files.Length} files");
                }
                for (int mode = 0; mode < 5; mode++)
                {
                    string reason = ""; bool ok = false;
                    foreach (var entry in Subject.Browse(session, mode, token).Take(mode == 4 ? 5 : 45))
                    {
                        try
                        {
                            var scene = entry.Load(session, null, false, "All", token);
                            var pixels = scene.Render(Camera.Default, 520, 400, token);
                            Require(pixels.Bgra.Where((_, i) => i % 4 == 0).Any(c => c > 55), "empty render");
                            Pictures.SavePng(pixels, Path.Combine(scratch, $"model{mode}.png"));
                            if (mode == 2)
                            {
                                var f = (SaintCoinach.Graphics.ModelFile)session.Packs.GetFile(((Xiv.ModelChara)entry.Model).Resource!.ModelPath);
                                var model = Asset.Data(f);
                                Require(model.Length > 0, "MDL layout");
                                scene.Export(Path.Combine(scratch, "monster.obj"), token);
                                scene.Export(Path.Combine(scratch, "monster.fbx"), token);
                            }
                            samples.Add(scene); Log($"Category {mode} {entry}  {scene.Summary}"); ok = true; break;
                        }
                        catch (Exception e) { if (e.Message == "MDL layout") throw; reason = Error(e); }
                    }
                    Require(ok, $"Category {mode} {reason}");
                }
            });
            foreach (var bytes in audioCases)
            {
                using var player = new AudioPreview();
                var wav = await AudioPreview.Decode(bytes, token);
                var pcm = WaveAudio.ReadPcm(File.ReadAllBytes(wav));
                Log($"PCM {pcm.Channels}ch {pcm.SampleRate} Hz");
                Log("Audio open " + player.Open(wav)); player.Play(paused: true);
            }
            if (samples.Count > 0)
            {
                var viewport = new GpuView { Pose = Camera.Default, Ready = s => Log("GL " + s), Failed = s => Log("GL error " + s) };
                var window = new Window { Content = viewport, Width = 760, Height = 600, ShowActivated = false, ShowInTaskbar = false, Position = new PixelPoint(-30000,-30000) };
                window.Show();
                try
                {
                    for (int n = 0; !viewport.Active && viewport.Failure == null && n < 100; n++) await Task.Delay(50);
                    Require(viewport.Active, viewport.Failure ?? "GL unavailable");
                    foreach (var (i, sample) in samples.Index())
                    {
                        viewport.Batches = await Task.Run(() => GpuBatch.Prepare(sample, token));
                        viewport.Model = sample; viewport.Pose = sample.Home;
                        var shot = await viewport.Capture().WaitAsync(TimeSpan.FromSeconds(10));
                        Pictures.SavePng(shot, Path.Combine(scratch, $"gpu{i}.png"));
                        Require(shot.Bgra.Where((v,k) => k%4 == 0).Any(v => v > 50), "Empty GL scene " + i);
                        if(i==2)
                        {
                            viewport.Cut=.5f;
                            var slice=await viewport.Capture().WaitAsync(TimeSpan.FromSeconds(10));
                            Require(!shot.Bgra.SequenceEqual(slice.Bgra),"GPU cutaway");
                            viewport.Cut=0;
                            viewport.LightAngle=1.85f;
                            var lit=await viewport.Capture().WaitAsync(TimeSpan.FromSeconds(10));
                            Require(!shot.Bgra.SequenceEqual(lit.Bgra),"Light angle");
                            viewport.LightAngle=-.65f;
                        }
                        viewport.Pose = Camera.Default with { Yaw = 1.4f, Wire = true };
                        var rotated = await viewport.Capture().WaitAsync(TimeSpan.FromSeconds(10));
                        Require(!shot.Bgra.SequenceEqual(rotated.Bgra), "GPU redraw");
                        viewport.Pose = Camera.Default;
                        Log($"GL scene {i} OK, depth {viewport.DepthBits} bits, {viewport.Batches.Length} batches");
                    }
                }
                finally { window.Close(); }
            }
        }
        var pref = new Settings { FolderView=false, Root = root, Database = database, Clients = [root], Paths = Settings.Load().Paths };
        if(!explorerOnly)
        {
            var config = await SchemaHost.SettingsFor(session, pref);
            using (var vm = new SaintCoinach.Schema.Editor.ViewModels.MainViewModel(config))
            {
                var editor = new SaintCoinach.Schema.Editor.Views.MainWindow { DataContext = vm, ShowInTaskbar = false, ShowActivated = false, Position = new PixelPoint(-30000,-30000) };
                editor.Show();
                await SchemaHost.Start(editor, vm, config, "Item");
                for (int j=0;j<80 && vm.Sheet == null;j++) await Task.Delay(100);
                Log($"Schema {vm.Sheets.Count} sheets, {vm.Sheet?.Title}, {vm.Status}");
                Require(vm.Sheet?.Title == "Item", "Embedded editor");
                editor.Close();
            }
        }
        var shell = new Shell(root, pref, true) { ShowInTaskbar = false, ShowActivated = false, Position = new PixelPoint(-30000, -30000) };
        shell.Show();
        await shell.Connect(0);
        Require(shell.Data != null, "UI connection");
        for (int i = 0; i < 9; i++)
        {
            if(explorerOnly && i!=4&&i!=3) continue;
            if (session.TablesOnly && i is 1 or 2 or 3) continue;
            if (i != 0) shell.Navigate(i);
            await Task.Delay(i is 1 or 3 or 4 ? 1250 : 700);
            Require(shell.Host.Content != null, "page " + i);
            var controls = shell.GetVisualDescendants().OfType<Control>().ToArray();
            Log($"Page {i}: {controls.Length} controls");
            if(i==3&&bundled!=null)
            {
                var category=controls.OfType<ComboBox>().Single(b=>b.SelectedItem as string=="Equipment");
                var list=controls.OfType<ListBox>().First(x=>x.ItemsSource is Subject[]);
                category.SelectedIndex=5;
                for(int j=0;j<200 && list.ItemCount<20;j++)await Task.Delay(50);
                list.SelectedItem=list.Items.OfType<Subject>().First(x=>x.Id==9);
                controls.OfType<Button>().First(x=>x.Content as string=="Play").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                for(int j=0;j<400&&!shell.Host.GetVisualDescendants().OfType<PlaybackPanel>().Any();j++)await Task.Delay(50);
                var inline=shell.Host.GetVisualDescendants().OfType<PlaybackPanel>().Single();
                var viewport=inline.GetVisualDescendants().OfType<GpuView>().Single();
                for(int j=0;j<200&&viewport.Model==null;j++)await Task.Delay(50);
                Require(viewport.Model!=null,"Studio inline PAP");
                var overlay=inline.GetVisualDescendants().OfType<ComboBox>().Single(b=>b.SelectedItem is Named<StudioClip?>);
                Require(overlay.ItemCount>1,"Same timeline effects");
                overlay.SelectedIndex=1;
                for(int j=0;j<150&&!inline.GetVisualDescendants().OfType<GpuView>().Any(im=>im.Fx!=null);j++)await Task.Delay(50);
                Require(inline.GetVisualDescendants().OfType<GpuView>().Any(im=>im.Fx!=null),"Studio overlay");
                Log("TMB overlay rendered");
                var choices=shell.Host.GetVisualDescendants().OfType<ComboBox>().Single(b=>b.SelectedItem is StudioClip);
                choices.SelectedItem=choices.Items.OfType<StudioClip>().First(x=>x.Path.EndsWith(".avfx"));
                for(int j=0;j<200&&!shell.Host.GetVisualDescendants().OfType<PlaybackPanel>().Any(p=>p.GetVisualDescendants().OfType<GpuView>().Any(im=>im.Fx!=null));j++)await Task.Delay(50);
                Require(shell.Host.GetVisualDescendants().OfType<PlaybackPanel>().Any(p=>p.GetVisualDescendants().OfType<GpuView>().Any(im=>im.Fx!=null)),"Studio inline AVFX");
                Log("Studio Action 9 inline PAP + AVFX OK");
            }
            if(i==8)
            {
                var hub=pref.Catalog.Hub(root);
                for(int attempt=0;attempt<600 && !File.Exists(Path.Combine(DefinitionCatalog.Home,"review","HEAD"));attempt++)await Task.Delay(100);
                var errors=Path.Combine(Settings.Folder,"godbert.log");
                if(File.Exists(errors)) Log(File.ReadAllText(errors));
                Require(Directory.Exists(hub.Current),"Definition review initialization");
                Log("Review Center "+hub.Head);
                await Task.Run(async ()=>
                {
                    var cat=pref.Catalog;
                    var key=cat.CreateLocalKey();
                    var feed=cat.Feed(root);
                    var release=hub.Publish(feed,File.ReadAllText(key));
                    await feed.Update();
                    cat.UseRelease=true;
                    var active=await cat.Resolve(pref,token);
                    Require(active==feed.Folder(release),"Signed definition activation");
                    using var activated=new Session(root,active,session.Lang);
                    var results=activated.Game.CheckLayouts(activated.Lang);
                    Require(results.All(x=>x.Compatible),"Installed layouts");
                    Log($"Signed definitions v{release.Sequence}: {results.Count} sheets");
                });
            }
            if (i == 7 && pref.Paths is {} paths && File.Exists(Path.Combine(paths.ReviewRoot,"review.tsv")))
            {
                controls.OfType<TabControl>().First().SelectedIndex=1;
                await Task.Delay(180);
                controls=shell.GetVisualDescendants().OfType<Control>().ToArray();
                var query=controls.OfType<TextBox>().Single(b=>b.PlaceholderText?.StartsWith("Pack, source")==true);
                var batches=controls.OfType<ListBox>().Single(l=>l.ItemsSource is Named<string>[]);
                var entries=(Named<string>[])batches.ItemsSource!;
                Log($"Path queue {entries.Length}");
                query.Text="ActionTimeline.Key";
                await Task.Delay(200);
                Require(batches.ItemCount==entries.Count(n=>n.ToString().Contains(query.Text!,StringComparison.OrdinalIgnoreCase)
                    || n.Value.Contains(query.Text!,StringComparison.OrdinalIgnoreCase)), "Path source search");
                query.Text="";
                await Task.Delay(200);
                Require(batches.ItemCount==entries.Length,"Restore path queue");
                if(entries.Length>0)
                {
                    batches.SelectedIndex=0;
                    var fileName=Path.GetFileName(entries[0].Value);
                    bool HasDetails()=>controls.OfType<TextBox>().Any(b=>b.Text?.Contains(fileName)==true);
                    for(int j=0;j<50 && !HasDetails();j++) await Task.Delay(100);
                    Require(HasDetails(),"Queue details");
                }
            }
            if (i == 4 && !session.TablesOnly)
            {
                var choice = controls.OfType<ComboBox>().Single(b => b.SelectedItem is PackInfo);
                var fileList = controls.OfType<ListBox>().First(l => l.ItemsSource is Asset[] || l.SelectionMode == SelectionMode.Multiple);
                var pathFilter = controls.OfType<TextBox>().First(c => c.PlaceholderText?.StartsWith("Search path") == true);
                pathFilter.Text = "exd/item.exh";
                choice.SelectedItem = choice.Items.OfType<PackInfo>().Single(p => p.Id == 0x060000);
                for (int j=0;j<150 && fileList.ItemCount < 100000;j++) await Task.Delay(100);
                Log($"06 UI {fileList.ItemCount} files, filter {pathFilter.Text}");
                Require(fileList.ItemCount > 100000 && pathFilter.Text == "", "06 selection");
                var grouping=controls.OfType<CheckBox>().Single(b=>b.Content?.ToString()=="Folders");
                var browser=controls.OfType<Outline>().Single();
                grouping.IsChecked=true;
                for(int j=0;j<100 && !browser.Items.OfType<object>().Any(r=>r.ToString()!.StartsWith("ui "));j++)await Task.Delay(100);
                int rootIndex=Array.FindIndex(browser.Items.Cast<object>().ToArray(),o=>o.ToString()!.StartsWith("ui "));
                Log($"Folders {browser.ItemCount} / {browser.IsVisible} / {fileList.Items.OfType<Asset>().FirstOrDefault()?.Path} / {browser.Items.Cast<object>().FirstOrDefault()}");
                if(File.Exists(Path.Combine(Settings.Folder,"godbert.log"))) Log(File.ReadAllText(Path.Combine(Settings.Folder,"godbert.log")));
                Require(rootIndex>=0,"UI folder root");
                int roots=browser.ItemCount;
                await Task.Delay(250);
                Require(browser.GetVisualDescendants().OfType<ListBoxItem>().Any(),"Rendered folder rows");
                browser.ToggleRow(rootIndex);
                int icon=Array.FindIndex(browser.Items.Cast<object>().ToArray(),o=>o.ToString()!.StartsWith("icon "));
                Require(icon>=0,"UI icon folder");
                browser.ToggleRow(icon);
                Require(browser.ItemCount>roots+5 && browser.ItemCount<5000,"Paged icon folders");
                browser.ToggleRow(rootIndex);
                Require(browser.ItemCount==roots,"Collapse tree");
                Log($"Explorer folders: {roots} roots, nested expand / collapse OK");
                grouping.IsChecked=false;
                if (audioCases.Count != 0)
                {
                    choice.SelectedItem = choice.Items.OfType<PackInfo>().Single(p => p.Id == 0x0c0000);
                    for (int j=0;j<150 && fileList.Items.OfType<Asset>().All(a => !a.Path.EndsWith(".scd"));j++) await Task.Delay(100);
                    fileList.SelectedItem = fileList.Items.OfType<Asset>().First(a => a.Path.EndsWith(".scd"));
                    for (int j=0;j<100 && !shell.Host.GetVisualDescendants().OfType<Button>().Any(b=>b.Content as string=="Play");j++)await Task.Delay(50);
                    Require(shell.Host.GetVisualDescendants().OfType<Button>().Any(b=>b.Content as string=="Play" && b.IsEffectivelyVisible),"SCD playback controls");
                    Log("SCD controls visible");
                }
                if(session.Packs.FileExists("ui/uld/dtr.uld"))
                {
                    pathFilter.Text="ui/uld/dtr.uld";
                    controls.OfType<Button>().Single(b=>b.Content?.ToString()=="Open path")
                        .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                    UldCanvas? canvas=null;
                    for(int j=0;j<150&&canvas==null;j++)
                    {
                        await Task.Delay(50);
                        canvas=shell.Host.GetVisualDescendants().OfType<UldCanvas>().FirstOrDefault();
                    }
                    if(canvas==null||canvas.Slices.Length==0)throw new Exception("ULD atlas missing");
                    canvas.ScaleTo(4);
                    var s=canvas.Slices[0];
                    Require(canvas.Hit(new Point(4*s.X+1,4*s.Y+1))==s&&canvas.Hit(new Point(-1,-1))==null,"ULD scaled hit testing");
                    var crop=s.Crop(canvas.Source);
                    for(int y=0;y<s.H;y++)
                        Require(crop.Bgra.AsSpan(y*s.W*4,s.W*4).SequenceEqual(canvas.Source.Bgra.AsSpan(((s.Y+y)*canvas.Source.Width+s.X)*4,s.W*4)),"ULD crop pixels");
                    Pictures.SavePng(crop,Path.Combine(scratch,"uld-slice.png"));
                    Log($"ULD {canvas.Slices.Length} slices · {s} OK");
                }
                if(session.Packs.FileExists("bg/ffxiv/air_a1/evt/a1e1/level/bg.lgb"))
                {
                    string layoutPath="bg/ffxiv/air_a1/evt/a1e1/level/bg.lgb";
                    var packId=session.Packs.GetFile(layoutPath).Pack.Id;
                    choice.SelectedItem=choice.Items.OfType<PackInfo>().Single(p=>p.Identifier.Equals(packId));
                    grouping.IsChecked=true;
                    for(int j=0;j<180 && !browser.Items.Cast<object>().Any(r=>r.ToString()!.StartsWith("bg "));j++)await Task.Delay(100);
                    foreach(var segment in layoutPath.Split('/').SkipLast(1))
                    {
                        int index=Array.FindIndex(browser.Items.Cast<object>().ToArray(),o=>o.ToString()!.StartsWith(segment+" "));
                        if(index<0)break;
                        browser.ToggleRow(index);
                    }
                    pathFilter.Text=layoutPath;
                    var open=controls.OfType<Button>().Single(b=>b.Content?.ToString()=="Open path");
                    open.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                    Outline? layout=null;
                    for(int j=0;j<100 && layout==null;j++)
                    {
                        await Task.Delay(50);
                        layout=shell.GetVisualDescendants().OfType<Outline>().FirstOrDefault(x=>x.IsVisible && x!=browser);
                    }
                    Require(layout!=null,"LGB preview");
                    layout!.ToggleRow(1);layout.ToggleRow(2);layout.ToggleRow(4);
                    Require(layout.Items.Cast<object>().Any(r=>r.ToString()!.StartsWith("Position")),"LGB object details");
                    Log($"LGB detail tree: {layout.ItemCount} visible rows");
                    await Task.Delay(500);
                    Log($"Layout bounds {layout.Bounds} rendered {layout.GetVisualDescendants().OfType<ListBoxItem>().Count()}");
                    Require(layout.GetVisualDescendants().OfType<TextBlock>().Any(t=>t.Text?.Contains("Position")==true && t.Bounds.Width>0),"Rendered LGB position");
                }
            }
            if (i == 1)
            {
                var list = controls.OfType<ListBox>().OrderByDescending(l => l.ItemCount).First();
                Require(list.ItemCount > 100, "Icon grid population");
                for (int j = 0; j < 40; j++) { list.ScrollIntoView(j * 137 % list.ItemCount); await Task.Delay(14); }
                for (int attempt = 0; attempt < 40; attempt++)
                {
                    await Task.Delay(100);
                    var images = list.GetVisualDescendants().OfType<Image>().ToArray();
                    if (images.Length > 0 && images.All(c => c.Source != null)) break;
                }
                var live = list.GetVisualDescendants().OfType<Image>().ToArray();
                Log($"Visible icon cells {live.Length}, loaded {live.Count(c => c.Source != null)}, managed {GC.GetTotalMemory(false) / 1048576} MiB");
                Require(live.Any(c => c.Source != null) && live.Length < 220, "virtualization");
                var input = controls.OfType<TextBox>().First(b => b.PlaceholderText?.StartsWith("ID,") == true);
                input.Text = string.Join(',', mixedIds);
                var hr = controls.OfType<CheckBox>().Single(c => c.Content?.ToString() == "HR1");
                for (int j = 0; j < 12; j++)
                {
                    shell.Width = j % 2 == 0 ? 1110 : 1450;
                    hr.IsChecked = j % 2 != 0;
                    await Task.Delay(65);
                }
                for (int attempt = 0; attempt < 100; attempt++)
                {
                    await Task.Delay(100);
                    live = list.GetVisualDescendants().OfType<Image>().ToArray();
                    if (live.Length == mixedIds.Length && live.All(c => c.Source != null)) break;
                }
                Log($"Mixed UI {live.Count(c => c.Source != null)} / {live.Length} after resize and HR toggles");
                Require(live.Length == mixedIds.Length && live.All(c => c.Source != null && c.Bounds.Width <= 74 && c.Bounds.Height <= 74), "mixed grid");
            }
            using var shot = new RenderTargetBitmap(new PixelSize((int)shell.Bounds.Width, (int)shell.Bounds.Height));
            shot.Render((Control)shell.Content!); shot.Save(Path.Combine(scratch, $"page{i}.png"), new PngBitmapEncoderOptions());
        }
        shell.Close(); Log("DONE");
    }
}
