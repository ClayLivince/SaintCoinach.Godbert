using Microsoft.Data.Sqlite;
using SaintCoinach.Imaging;
using System.Text;

namespace Godbert;

sealed record PackInfo(int Id, string Name, bool DVariant = false)
{
    public override string ToString() => Name;
    public SC.PackIdentifier Identifier => new((byte)(Id >> 16), (byte)(Id >> 8), (byte)Id);
    public static IEnumerable<PackInfo> Find(Session s)
    {
        foreach (var (key, variant) in s.Packs.InstalledPacks()) {
            int id = (key.TypeKey << 16) | (key.ExpansionKey << 8) | key.Number;
            yield return new(id, $"{key.Type} · {key.Expansion} · {id:x6}" + (variant ? ".d" : ""), variant);
        }
    }
}

sealed record Asset(SC.Pack Pack, uint? Folder, uint Key, string Path, long Offset, byte Dat)
{
    public override string ToString() => Path;
    public SC.File Open() => Pack.OpenEntry(Folder, Key);
    public static Asset[] List(Session s, PackInfo info, string database, CancellationToken token, SaintCoinach.Paths.PathFeed? feed = null)
    {
        return List(s.Packs, info, database, token, feed);
    }
    public static Asset[] List(SC.PackCollection packs, PackInfo info, string database, CancellationToken token, SaintCoinach.Paths.PathFeed? feed = null)
    {
        var pack = packs.GetPack(info.Identifier, info.DVariant);
        var entries = new List<Asset>();
        var names = new Dictionary<ulong, string>();
        if (feed != null)
        {
            names = feed.Resolve(info.Id.ToString("x6"),pack.UsesFullHashes,token);
        }
        if (names.Count == 0 && File.Exists(database))
        {
            using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = database, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
            connection.Open();
            names = SaintCoinach.Paths.PathFeed.ReadLegacyDatabase(connection,info.Id,pack.UsesFullHashes,token);
        }
        foreach (var (folder, key, offset, dat) in pack.Entries(token))
        {
            ulong identity = SC.Pack.Identity(folder,key);
            var path = names.GetValueOrDefault(identity) ?? (folder.HasValue ? $"~{folder:x8}/{key:x8}.bin" : $"~{key:x8}.bin");
            entries.Add(new(pack, folder, key, path, offset, dat));
        }
        entries.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Path, b.Path));
        return entries.ToArray();
    }

    internal static (Asset[] Hits, int Skipped) SearchContents(Asset[] source, byte[] needle,
        CancellationToken token, IProgress<int>? progress = null)
    {
        if (needle.Length == 0) throw new ArgumentException("Enter text or hexadecimal bytes.");
        var matches = new List<Asset>();
        int skipped = 0;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        foreach (var (index, item) in source.Index())
        {
            token.ThrowIfCancellationRequested();
            if (clock.ElapsedMilliseconds >= 200) { progress?.Report(index); clock.Restart(); }
            try
            {
                var file = item.Open();
                if (file.CommonHeader.Length > 48L * 1024 * 1024) { skipped++; continue; }
                if (Data(file).AsSpan().IndexOf(needle) >= 0) matches.Add(item);
            }
            catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException))
            {
                if (++skipped <= 3) Settings.Log($"{item.Path}: {ex.Message}");
            }
        }
        return (matches.ToArray(), skipped);
    }

    public static string Hex(byte[] bytes, int limit = 16384,long offset=0)
    {
        var result = new StringBuilder();
        for (int i = 0; i < Math.Min(limit, bytes.Length); i += 16)
        {
            result.Append($"{i+offset:X8}   ");
            for (int j = 0; j < 16; j++) result.Append(i + j < bytes.Length ? $"{bytes[i + j]:X2} " : "   ");
            result.Append("  ");
            for (int j = i; j < i + 16 && j < bytes.Length; j++) result.Append(bytes[j] is >= 32 and < 127 ? (char)bytes[j] : '.');
            result.AppendLine();
        }
        if (bytes.Length > limit) result.AppendLine("… preview truncated");
        return result.ToString();
    }
    public static string ExportName(string root, string asset)
    {
        string[] parts = asset.Split('/', '\\');
        if (parts.Any(p => string.IsNullOrWhiteSpace(p) || p == ".." || p == "." || p != Safe(p))) throw new InvalidDataException("Invalid archive path");
        string full = System.IO.Path.GetFullPath(System.IO.Path.Combine(root, System.IO.Path.Combine(parts)));
        if (!full.StartsWith(System.IO.Path.GetFullPath(root) + System.IO.Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Invalid archive path");
        return full;
    }
    public static byte[] Data(SC.File file)
    {
        if (file.CommonHeader.Length > 256L * 1024 * 1024) throw new IOException("File is over the 256 MiB extraction limit.");
        return AssetData.Extract(file);
    }

    public static string HeaderPreview(SC.File file, string path)
    {
        var header = Header.Parse(System.IO.Path.GetFileNameWithoutExtension(path), Data(file));
        return $"EXH variant {header.Variant}   ·   {header.ColumnCount} columns   ·   {header.FixedSizeDataLength} bytes per row\n" +
            string.Join("  ", header.AvailableLanguages) + "\n\n" +
            string.Join("\n", header.Columns.Select(c => $"{c.Index,4}   0x{c.Offset:X4}   {c.ValueType}"));
    }

    public static string Describe(SC.File file)
    {
        var i = file.Index;
        return $"{file.CommonHeader.FileType}    ·    DAT {i.DatFile}    ·    0x{i.Offset:X}    ·    CRC {i.FileKey:X8}";
    }
}

sealed partial class ExplorerPage : Page
{
    readonly TextBox needle = Input("Exact text or hex bytes in matching files");
    readonly ComboBox encoding = Choice(new[] { "UTF-8", "Hex" });
    readonly ComboBox packs;
    readonly TextBox filter = Input("Search path or paste a game path"), output = Output();
    readonly TextBlock info = Label("", 13, Muted), count = Label("", 12, Muted);
    readonly ListBox list = new() { SelectionMode = SelectionMode.Multiple };
    readonly Outline folders;
    readonly CheckBox group=new(){Content="Folders"};
    readonly ContentControl display = new(){HorizontalContentAlignment=HorizontalAlignment.Stretch,VerticalContentAlignment=VerticalAlignment.Stretch};
    readonly SemaphoreSlim gate = new(1, 1);
    Asset[] all = [], shown = [];
    Asset? picked;
    internal override async Task<VersionKey?> VersionItem()
    {
        if(packs.SelectedItem is not PackInfo info)return null;
        var file=picked;
        if(file==null)return new("Files",VersionKey.Pack(info),"");
        var ct=Lifetime.Token;
        var hashes=await Task.Run(()=>ClientInventory.FullHashes(file.Pack,ct),ct);
        ct.ThrowIfCancellationRequested();
        return new("Files",VersionKey.Pack(info),VersionKey.AssetId(file,hashes));
    }
    public ExplorerPage(Shell w, string? initial) : base(w)
    {
        folders=new Outline(row=>{
            if(row.File is {} asset){ ClearReferences();picked=asset; Run(Preview); }
            else if(row.Range is {} folder)
            {
                picked=null; Run(Preview);
                W.Status($"{row.Title}   ·   Extract saves the {folder.Count:N0} files in this folder.");
            }
        });
        ToolTip.SetTip(group,"Expand folders on demand. Select a folder to extract its contents. Switch off for multi-select.");
        group.IsChecked=W.Pref.FolderView && Initial?.Kind!="Files";
        folders.IsVisible=group.IsChecked==true; list.IsVisible=!folders.IsVisible;
        group.IsCheckedChanged+=(_,_)=>{
            W.Pref.FolderView=folders.IsVisible=group.IsChecked==true;
            list.IsVisible=!folders.IsVisible; W.Pref.Save();
            if(folders.IsVisible) RebuildFolders();
            else if(picked is {} file && shown.Contains(file)){ list.SelectedItem=file;list.ScrollIntoView(file); }
        };
        var options = S.Archives;
        packs = Choice(options, Math.Max(0, Array.FindIndex(options, o => Initial is {Kind:"Files"} item ? VersionKey.Pack(o)==item.Scope : o.Id == 0x0a0000)));
        packs.SelectionChanged += (_, _) => { filter.Text = needle.Text = ""; Run(Load); };
        list.SelectionChanged += (_, _) => { if(list.IsVisible){ if(list.SelectedItem!=null)ClearReferences();picked = list.SelectedItem as Asset; Run(Preview); } };
        filter.Text = initial ?? "";
        Enter(filter, Filter);
        var toolbar=H("Auto,*,Auto,Auto,Auto",packs,filter,Btn("Search",Filter,true),Btn("Open path",OpenPath),
            Actions("Tools",("Select all",()=>{group.IsChecked=false;list.SelectAll();}),
                ("Clear selection",()=>{list.UnselectAll();folders.UnselectAll();picked=null;Run(Preview);}),
                ("Collapse all",()=>{if(folders.IsVisible)RebuildFolders();else group.IsChecked=true;}),
                ("Path hashes",Hashes),("Export proposal",()=>Run(Propose)),("Reset filters",()=>{needle.Text=filter.Text="";Filter();})));
        Enter(needle,()=>Run(SearchContents));
        var advanced=new Expander{Header="Search file contents",HorizontalAlignment=HorizontalAlignment.Stretch,
            Content=H("Auto,*,Auto",encoding,needle,Btn("Find",()=>Run(SearchContents)))};
        display.Content=Label("Select a file",14,Muted);
        var left=Card(V("Auto,Auto,*",H("*,Auto",count,group),advanced,new Grid{Children={list,folders}}),7);
        var right=Card(V("Auto,*",H("*,Auto,Auto",info,Btn("Copy path",()=>W.Copy(picked?.Path)),Btn("Extract",()=>Run(Extract))),display),9);
        View=V("Auto,*",toolbar,H("2*,3*",left,right));
        if(initial?.Contains('/')==true&&Initial==null)Run(async()=>{await Load();if(!Lifetime.IsCancellationRequested)OpenPath();});
        else Run(Load);
    }
    async Task SearchContents()
    {
        if (all.Length == 0) { W.Status("Wait for the pack to load."); return; }
        string term = needle.Text ?? "";
        byte[] bytes;
        try
        {
            bytes = encoding.SelectedIndex == 1
                ? Convert.FromHexString(string.Concat(term.Where(c => !char.IsWhiteSpace(c))))
                : Encoding.UTF8.GetBytes(term);
        }
        catch (FormatException) { W.Status("Use pairs of hex digits, for example 45 58 48 46."); return; }
        var query = filter.Text?.Trim() ?? "";
        var source = all;
        var ct = Begin("Scanning file contents…");
        var progress = new Progress<int>(n => { if (!ct.IsCancellationRequested) W.Status($"Scanned {n:N0} matching files…"); });
        var result = await Task.Run(() => Asset.SearchContents(
            source.Where(a => a.Path.Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray(), bytes, ct, progress), ct);
        ct.ThrowIfCancellationRequested();
        contentResults = true; filterVersion++;
        shown = result.Hits;
        list.ItemsSource = shown; RebuildFolders();
        count.Text = $"{shown.Length:N0} hits   /   {result.Skipped:N0} skipped";
        W.Status(count.Text + "   ·   Skips files over 48 MiB and unreadable entries.");
    }

    void OpenSheet()
    {
        var name = S.Excel.SheetNameFromPath(picked?.Path);
        if (name != null) W.Jump(name); else W.Status("Select an EXH or EXD file with a known name.");
    }
    async Task Propose()
    {
        if (picked is not { } item) { W.Status("Select a file and enter its proposed game path above."); return; }
        var input = filter.Text?.Trim() ?? "";
        if (!input.Contains('/') && !input.Contains((char)92)) input = item.Path;
        var ct = Begin("Verifying path against the archive…");
        var proposal = await Task.Run(() => PathProposal.Verify(item,input),ct);
        ct.ThrowIfCancellationRequested();
        if (await W.Save($"path-{proposal.Pack}-{proposal.FullHash}.json") is not string target) return;
        await File.WriteAllTextAsync(target,proposal.ToJson(),ct);
        W.Status($"Saved local proposal ({proposal.Evidence}). No data sent.");
    }
    void Hashes()
    {
        string value = (filter.Text?.Contains('/') == true ? filter.Text : picked?.Path ?? filter.Text ?? "").ToLowerInvariant().Trim().Replace('\\', '/');
        int slash = value.LastIndexOf('/');
        if (slash <= 0) { W.Status("Enter a full path in the search field."); return; }
        Begin("Path hashes");ClearPreview();display.Content = output;
        output.Text = $"{value}\n\nFolder    {SC.Hash.Compute(value[..slash]):X8}\nFile      {SC.Hash.Compute(value[(slash + 1)..]):X8}\nFull      {SC.Hash.Compute(value):X8}";
    }
    async Task Dds()
    {
        if (picked is not { } item || await Task.Run(()=>TextureDecoder.Open(item.Open(),item.Path)) is not {} tex) { W.Status("Select a texture."); return; }
        if (await W.Save(Path.GetFileNameWithoutExtension(item.Path) + ".dds") is not string path) return;
        var ct = Begin("Writing texture…"); await File.WriteAllBytesAsync(path, await Task.Run(() => ImageConverter.GetDDS(tex), ct), ct);
        W.Status("Saved " + path);
    }
    void OpenPath()
    {
        var path = filter.Text?.Trim().Replace('\\', '/').ToLowerInvariant() ?? "";
        if (!path.Contains('/')) return;
        Run(async () =>
        {
            list.UnselectAll(); folders.UnselectAll();
            var ct = Begin("Looking up path…");
            var f = await Task.Run(() => S.Packs.GetFile(path), ct); ct.ThrowIfCancellationRequested();
            var i = f.Index;
            picked = new(f.Pack, (i as SC.IndexFile)?.DirectoryKey, i.FileKey, path, i.Offset, i.DatFile);
            await Preview();
        });
    }
    CancellationTokenSource indexing = new();
    string applied = "";
    int filterVersion;
    bool contentResults;
    readonly Stack<string> references=new();
    readonly Stack<string> nextReferences=new();
    internal string? CurrentPath=>picked?.Path;
    internal bool CanBack=>references.Count>0;
    internal bool CanForward=>nextReferences.Count>0;
    void ClearReferences(){references.Clear();nextReferences.Clear();W.UpdateArrows();}
    internal bool TravelReference(int step)
    {
        if(!(step<0?references:nextReferences).TryPop(out var path))return false;
        if(CurrentPath is {} prior)(step<0?nextReferences:references).Push(prior);
        W.UpdateArrows();
        filter.Text=path;
        OpenPath();
        return true;
    }
    async Task Load()
    {
        if (packs.SelectedItem is not PackInfo pack) return;
        ClearReferences(); indexing.Cancel(); indexing.Dispose();
        indexing = CancellationTokenSource.CreateLinkedTokenSource(Lifetime.Token);
        var ct = indexing.Token;
        StopAudio(); ClearPreview(); sound=null;
        folders.Reset([]); Work.Cancel(); list.ItemsSource = null; picked = null; display.Content = null; all = shown = [];
        count.Text = "Reading index…"; info.Text = ""; applied = filter.Text?.Trim() ?? "";
        contentResults = false; filterVersion++;
        var db = W.Pref.Database;
        Dictionary<(byte,long),uint>? full=null;
        bool jump=Initial is {Kind:"Files"} && Initial.Scope==VersionKey.Pack(pack);
        Asset[] Restrict(Asset[] items) => !jump ? items : items.Where(x=>
            VersionFilter==null ? VersionKey.AssetId(x,full!)==Initial!.Id : VersionFilter.Keys.Contains(VersionKey.AssetId(x,full!))).ToArray();
        var raw = await Task.Run(() => {
            if(jump)full=ClientInventory.FullHashes(S.Packs.GetPack(pack.Identifier,pack.DVariant),ct);
            return Restrict(Asset.List(S, pack, "", ct));
        }, ct);
        ct.ThrowIfCancellationRequested();
        all = raw;
        ApplyFilter();
        if(jump && raw.Length==1 && pathsUnavailable())list.SelectedItem=raw[0];
        bool pathsUnavailable()=>W.Pref.Paths==null && !File.Exists(db);
        var paths = W.Pref.Paths;
        if (paths == null && !File.Exists(db)) { W.Status("Select a signed feed or hashlist.db to resolve paths."); return; }
        W.Status($"Resolving names for {all.Length:N0} files…");
        try
        {
            var resolved = await Task.Run(() =>
            {
                if (paths != null && File.Exists(Path.Combine(paths.Cache,"current.json")))
                {
                    try { return Restrict(Asset.List(S, pack,db,ct,paths.Feed())); }
                    catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException))
                    { Settings.Log("Path lookup failed, using Explorer DB: " + ex.Message); }
                }
                return Restrict(Asset.List(S, pack,db,ct));
            }, ct);
            ct.ThrowIfCancellationRequested();
            all = resolved;
            if(jump && !contentResults && picked==null && applied=="")
            {
                ApplyFilter();
                var match=resolved.FirstOrDefault(x=>VersionKey.AssetId(x,full!)==Initial!.Id);
                if(match!=null && list.IsVisible){ list.SelectedItem=match;list.ScrollIntoView(match); }
                return;
            }
            if (!contentResults && (picked == null || folders.IsVisible)) ApplyFilter();
            else if (!contentResults && picked != null && list.SelectedItems?.Count == 1 &&
                ReferenceEquals(list.SelectedItem, picked) && applied == "")
            {
                var prior = picked;
                var match = resolved.FirstOrDefault(a => a.Folder == prior.Folder && a.Key == prior.Key);
                if (match != null && sound == null)
                {
                    ApplyFilter();
                    list.SelectedItem = match;
                    list.ScrollIntoView(match);
                }
            }
            W.Status($"{all.Length:N0} files   ·   {all.Count(a => !a.Path.StartsWith('~')):N0} named   ·   " +
                (picked == null && !contentResults ? "Ready" : "Search to refresh names"));
        }
        catch (Exception ex) when (ex is SqliteException or InvalidDataException or InvalidCastException)
        {
            if (!ct.IsCancellationRequested) W.Status("Showing index hashes. " + Error(ex));
        }
    }
    int folderGeneration;
    void RebuildFolders()
    {
        var source=shown;
        int generation=++folderGeneration;
        folders.Reset([]);
        if(!folders.IsVisible)return;
        Run(async()=>{
            var roots=await Task.Run(()=>Part.Folders(source,0,source.Length,0).ToArray());
            if(generation==folderGeneration && shown==source && !Lifetime.IsCancellationRequested)folders.Reset(roots);
        });
    }
    void Filter()
    {
        applied = filter.Text?.Trim() ?? "";
        contentResults = false;
        ApplyFilter();
    }
    void ApplyFilter()
    {
        var q = applied;
        var source = all;
        int stamp = ++filterVersion;
        Run(async () =>
        {
            var hits = q.Length == 0 ? source : await Task.Run(() => source.Where(f => f.Path.Contains(q, StringComparison.OrdinalIgnoreCase)).ToArray());
            if (stamp != filterVersion || Lifetime.IsCancellationRequested) return;
            shown = hits; list.ItemsSource = hits; RebuildFolders(); count.Text = $"{hits.Length:N0} / {source.Length:N0} files";
        });
    }
    async Task ConvertFile()
    {
        if (picked is not { } item) return;
        var f = await Task.Run(item.Open);
        if (await Task.Run(()=>TextureDecoder.Open(f,item.Path)) is {} tex)
        {
            if (await W.Save(Path.GetFileNameWithoutExtension(item.Path) + ".png") is not string path) return;
            var ct = Begin("Saving PNG…"); await Task.Run(() => Pictures.SavePng(TextureDecoder.Decode(tex, 0, ct), path), ct);
            W.Status("Saved " + path);
        }
        else if (f is SaintCoinach.Graphics.ModelFile model)
        {
            if (await W.Save(Path.GetFileNameWithoutExtension(item.Path) + ".obj") is not string path) return;
            var ct = Begin("Saving mesh…"); await Task.Run(() => Scene.FromModel(model, ct).Export(path, ct), ct);
            W.Status("Saved " + path);
        }
        else if (sound!=null || item.Path.EndsWith(".scd", StringComparison.OrdinalIgnoreCase))
        {
            if (await W.Folder("Save decoded audio") is not string path) return;
            var ct = Begin("Decoding…");
            int saved = await Task.Run(() =>
            {
                int n = 0;
                foreach (var (i, a) in new SaintCoinach.Sound.ScdFile(f).Entries.Index())
                {
                    ct.ThrowIfCancellationRequested();
                    if (a == null) continue;
                    var bytes = a.GetDecoded(); string ext = WaveAudio.Extension(bytes);
                    using var stream = new FileStream(Path.Combine(path, Safe(Path.GetFileName(item.Path)) + $"-{i}.{ext}"), FileMode.CreateNew);
                    stream.Write(bytes); n++;
                }
                return n;
            }, ct);
            W.Status($"Saved {saved} audio tracks");
        }
        else W.Status("Convert supports textures, models and SCD audio.");
    }
    async Task Extract()
    {
        Asset[] items;
        if(folders.IsVisible && picked==null && folders.Current?.Range is {} range) items=range.ToArray();
        else if(folders.IsVisible) items=picked==null?[]:[picked];
        else
        {
            items=list.SelectedItems?.OfType<Asset>().ToArray()??[];
            if(items.Length<=1 && picked!=null) items=[picked];
        }
        if (items.Length == 0 || await W.Folder("Extract to new folder") is not string parent) return;
        string root = Path.Combine(parent, "Extract-" + Guid.NewGuid().ToString("N")[..10]);
        var ct = Begin($"Extracting {items.Length} files…");
        await Task.Run(() =>
        {
            foreach (var f in items)
            {
                ct.ThrowIfCancellationRequested();
                var path = Asset.ExportName(root, f.Path); Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                var bytes = Asset.Data(f.Open());
                using var stream = new FileStream(path, FileMode.CreateNew); stream.Write(bytes);
            }
        }, ct);
        W.Status("Extracted into " + root);
    }
    public override void Cancel() { base.Cancel(); preview?.Cancel(); model?.Cancel(); StopAudio(); indexing.Cancel(); filterVersion++; }
    public override void Dispose() { base.Dispose(); StopAudio(); indexing.Cancel(); indexing.Dispose(); ClearPreview(); }
}
