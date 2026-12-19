using Microsoft.Data.Sqlite;
using System.Text.Json;
using System.Security.Cryptography;
using System.Text;

namespace Godbert;

sealed record VersionKey(string Kind, string Scope, string Id, string Caption = "")
{
    public override string ToString() => $"{Scope}    {Id}    {Caption}".Trim();
    public static string StudioId(Subject s) => s.Model is StudioSource { Kind:"file" } f ? f.Value.ToLowerInvariant()
        : s.Sheet + ":" + s.Id;
    public static string Pack(PackInfo info) => info.Id.ToString("x6") + (info.DVariant ? ".d" : "");
    public static string AssetId(Asset file, Dictionary<(byte,long),uint> full) =>
        file.Folder == null ? file.Key.ToString("x8") : full.TryGetValue((file.Dat,file.Offset),out var hash)
            ? hash.ToString("x8") : $"{file.Folder:x8}/{file.Key:x8}";
}

sealed record VersionInfo(string Label, string Client, string Build, string Stamp, string Language,
    DateTime Captured, bool Partial, bool TablesOnly, long Count)
{
    public override string ToString() => $"{Label} · {Client} · {Language} · {Captured.ToLocalTime():yy-MM-dd HH:mm}" +
        (Partial ? " · partial" : TablesOnly ? " · EXD" : "");
}
sealed record Snapshot(string File, VersionInfo Info)
{
    public bool Shared=>Info.Stamp.StartsWith("shared-",StringComparison.Ordinal);
    public override string ToString() => Info.ToString();
}
sealed record Coverage(string Kind,string Scope,long Count,string Warning)
{
    public override string ToString() => $"{(Scope==""?"All groups":Scope)}  ·  {Count:N0}" + (Warning.Length == 0 ? "" : "  ⚠");
}

static partial class VersionStore
{
    const string Schema=@"PRAGMA journal_mode=OFF; PRAGMA synchronous=OFF; PRAGMA cache_size=-49152;
                    CREATE TABLE metadata(format INTEGER,value TEXT);
                    CREATE TABLE coverage(kind TEXT,scope TEXT,n INTEGER,warning TEXT,PRIMARY KEY(kind,scope)) WITHOUT ROWID;
                    CREATE TABLE items(kind TEXT,scope TEXT,id TEXT,caption TEXT,PRIMARY KEY(kind,scope,id)) WITHOUT ROWID;";
    public static string Home => Directory.Exists(Path.Combine(AppContext.BaseDirectory,"LocalVersions"))
        ? Path.Combine(AppContext.BaseDirectory,"LocalVersions") : Path.Combine(Settings.Folder,"Versions");
    public static string Stamp(Session s)
    {
        var root = s.Packs.DataDirectory.FullName;
        var text = new StringBuilder(ClientInventory.Build(s.Packs)).Append('|').Append(s.Lang);
        foreach (var f in s.Packs.IndexFiles().OrderBy(x=>x.FullName,StringComparer.Ordinal))
            text.Append('|').Append(Path.GetRelativePath(root,f.FullName)).Append(':').Append(f.Length).Append(':').Append(f.LastWriteTimeUtc.Ticks);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())));
    }

    static SqliteConnection Open(string file,bool write=false)
    {
        var db = new SqliteConnection(new SqliteConnectionStringBuilder {
            DataSource=file, Pooling=false, Mode=write ? SqliteOpenMode.ReadWriteCreate : SqliteOpenMode.ReadOnly
        }.ToString());
        db.Open();
        return db;
    }
    static SqliteCommand Sql(SqliteConnection db,string sql,params object[] args)
    {
        var cmd = db.CreateCommand();
        cmd.CommandText = sql;
        for(int i=0;i<args.Length;i++)cmd.Parameters.AddWithValue("$p"+i,args[i]);
        return cmd;
    }
    public static Snapshot[] Read(string? directory=null)
    {
        var root=directory??Home;
        var result=new List<Snapshot>();
        if(!Directory.Exists(root)) return [];
        foreach(var file in Directory.EnumerateFiles(root,"*.gbversion"))
        {
            try
            {
                using var db=Open(file);
                using var cmd=Sql(db,"SELECT value FROM metadata WHERE format=1");
                if(cmd.ExecuteScalar() is string json && JsonSerializer.Deserialize<VersionInfo>(json) is {} info)
                    result.Add(new(file,info));
            }
            catch(Exception e) { Settings.Log($"{file}: {e.Message}"); }
        }
        return result.OrderByDescending(x=>x.Info.Captured).ToArray();
    }

    public static List<Coverage> Scopes(Snapshot snapshot)
    {
        using var db=Open(snapshot.File);
        using var cmd=Sql(db,"SELECT kind,scope,n,warning FROM coverage ORDER BY kind,scope");
        using var reader=cmd.ExecuteReader();
        var result=new List<Coverage>();
        while(reader.Read()) result.Add(new(reader.GetString(0),reader.GetString(1),reader.GetInt64(2),reader.GetString(3)));
        return result;
    }

    static string Difference(SqliteConnection db,Snapshot source,Snapshot baseline,string kind)
    {
        const string normal="NOT EXISTS (SELECT 1 FROM prior.items b WHERE b.kind=a.kind AND b.scope=a.scope AND b.id=a.id)";
        if(kind!="Studio" || source.Shared==baseline.Shared)return normal;
        db.CreateFunction<string,string>("pathkey",PathKey,true);
        return @"CASE WHEN a.scope IN ('PAP files','AVFX files') THEN
            (a.scope,pathkey(a.id)) NOT IN (SELECT scope,pathkey(id) FROM prior.items WHERE kind='Studio' AND scope IN ('PAP files','AVFX files'))
            ELSE "+normal+" END";
    }
    public static Dictionary<string,long> Counts(Snapshot selected, Snapshot baseline, string kind, CancellationToken ct)
    {
        using var db=Open(selected.File);
        using(var attach=Sql(db,"ATTACH DATABASE $p0 AS prior",baseline.File))attach.ExecuteNonQuery();
        using var cmd=Sql(db,"SELECT a.scope,count(*) FROM items a WHERE a.kind=$p0 AND "+Difference(db,selected,baseline,kind)+" GROUP BY a.scope",kind);
        using var interrupt=ct.Register(()=>SQLitePCL.raw.sqlite3_interrupt(db.Handle!));
        using var reader=cmd.ExecuteReader();
        var result=new Dictionary<string,long>();
        while(reader.Read()){ct.ThrowIfCancellationRequested();result[reader.GetString(0)]=reader.GetInt64(1);}
        return result;
    }

    public static string Timeline(IEnumerable<Snapshot> snapshots,VersionKey item,CancellationToken ct)
    {
        var report=new StringBuilder();
        bool seen=false;
        foreach(var snapshot in snapshots.OrderBy(s=>s.Info.Captured))
        {
            ct.ThrowIfCancellationRequested();
            using var db=Open(snapshot.File);
            bool path=IsPath(item.Kind,item.Scope);
            bool hashLocal=path && !snapshot.Shared && !item.Id.Contains('/');
            if(hashLocal)db.CreateFunction<string,string>("pathkey",PathKey,true);
            using var cmd=Sql(db,"SELECT caption FROM items WHERE kind=$p0 AND scope=$p1 AND "+(hashLocal?"pathkey(id)":"id")+"=$p2",
                item.Kind,item.Scope,path && snapshot.Shared?PathKey(item.Id):item.Id);
            string state;
            if(cmd.ExecuteScalar() is string caption)
            {
                state=(seen?"Present  ":"First observed  ")+caption;
                seen=true;
            }
            else
            {
                using var section=Sql(db,"SELECT warning FROM coverage WHERE kind=$p0 AND scope=$p1",item.Kind,item.Scope);
                state=section.ExecuteScalar() is "" && !snapshot.Info.Partial ? "Not listed" : "Not observed / incomplete";
            }
            report.AppendLine(snapshot.ToString()).AppendLine(state).AppendLine();
        }
        return report.ToString();
    }

    // Compare membership, not mutable labels, pack offsets, translations or decoded file contents.
    public static IEnumerable<VersionKey> Find(Snapshot selected,Snapshot? baseline,string kind,string scope,
        string query,bool exact,CancellationToken ct,int skip=0,int limit=-1)
    {
        using var db=Open(selected.File);
        if(baseline!=null)
        {
            using var attach=Sql(db,"ATTACH DATABASE $p0 AS prior",baseline.File);
            attach.ExecuteNonQuery();
        }
        var sql="SELECT a.scope,a.id,a.caption FROM items a WHERE a.kind=$p0";
        var args=new List<object>{kind};
        if(scope!=""){ sql+=" AND a.scope=$p1";args.Add(scope); }
        if(query!="")
        {
            var p="$p"+args.Count; args.Add(query);
            sql+=exact ? $" AND a.id={p}" : $" AND (instr(lower(a.id),lower({p})) OR instr(lower(a.caption),lower({p})) OR instr(lower(a.scope),lower({p})))";
        }
        if(baseline!=null)sql+=" AND "+Difference(db,selected,baseline,kind);
        sql+=$" ORDER BY a.scope,a.id LIMIT {limit} OFFSET {skip}";
        using var cmd=Sql(db,sql,args.ToArray());
        using var interrupt=ct.Register(()=>SQLitePCL.raw.sqlite3_interrupt(db.Handle!));
        using var r=cmd.ExecuteReader();
        while(r.Read())
        {
            ct.ThrowIfCancellationRequested();
            yield return new(kind,r.GetString(0),r.GetString(1),r.GetString(2));
        }
    }

    public static Snapshot Capture(Session s,Settings settings,string label,string directory,Action<string> progress,CancellationToken ct)
    {
        if(string.IsNullOrWhiteSpace(label))throw new ArgumentException("Enter the build or patch name.");
        Directory.CreateDirectory(directory);
        var file=Path.Combine(directory,Guid.NewGuid().ToString("N")+".gbversion");
        var temp=file+".tmp";
        var stamp=Stamp(s);
        var start=DateTime.UtcNow;
        long count=0;
        VersionInfo info;
        try
        {
            using(var db=Open(temp,true))
            {
                using(var init=Sql(db,Schema))
                    init.ExecuteNonQuery();
                using var tx=db.BeginTransaction();
                using var insert=Sql(db,"INSERT OR IGNORE INTO items VALUES($p0,$p1,$p2,$p3)","","","","");
                insert.Transaction=tx;insert.Prepare();
                void Section(string kind,string scope,Func<Action<string,string>,string> read)
                {
                    ct.ThrowIfCancellationRequested();
                    long before=count;
                    string warning;
                    insert.Parameters[0].Value=kind;insert.Parameters[1].Value=scope;
                    try
                    {
                        warning=read((id,caption)=>{
                            ct.ThrowIfCancellationRequested();
                            insert.Parameters[2].Value=id;
                            insert.Parameters[3].Value=caption;
                            count+=insert.ExecuteNonQuery();
                        });
                    }
                    catch(Exception e) when(e is not (OperationCanceledException or OutOfMemoryException or SqliteException))
                    { warning=Error(e); }
                    using var save=Sql(db,"INSERT INTO coverage VALUES($p0,$p1,$p2,$p3)",kind,scope,count-before,warning);
                    save.Transaction=tx;save.ExecuteNonQuery();
                }
                var names=s.Excel.InstalledSheets.Order(StringComparer.Ordinal).ToArray();
                Section("Sheets","EXH",add=>{
                    foreach(var n in names) add(n,"");
                    return "";
                });
                using(var create=Sql(db,"CREATE TABLE exh_layouts(name TEXT PRIMARY KEY,layout BLOB NOT NULL) WITHOUT ROWID")){
                    create.Transaction=tx;create.ExecuteNonQuery();
                }
                using var layout=Sql(db,"INSERT INTO exh_layouts VALUES($p0,$p1)","",Array.Empty<byte>());
                layout.Transaction=tx;
                int index=0;
                foreach(var name in names)
                {
                    if(index++%20==0)progress($"Tables {index}/{names.Length} · {name} · {count:N0} entries");
                    Section("Rows",name,add=>{
                        var header=s.Excel.GetHeader(name);
                        layout.Parameters[0].Value=name;
                        layout.Parameters[1].Value=EncodeLayout(Layout(s,name));
                        layout.ExecuteNonQuery();
                        var lang=s.Excel.AvailableLanguage(header,s.Lang);
                        var sheet=s.Excel.GetSheet(name,lang);
                        foreach(var (row,sub) in ClientInventory.Keys(sheet,ct))
                            add(sub==null ? row.ToString() : $"{row}.{sub}","");
                        int missing=header.MissingPages(s.Packs,lang);
                        return missing>0 ? $"{missing} missing EXD pages" : lang!=Language.None && lang!=s.Lang ? $"Fallback: {lang}" : "";
                    });
                }
                if(!s.TablesOnly)
                {
                    progress("Indexing icons and sets…");
                    int[]? icons=null;
                    Section("Icons","Icon",add=>{
                        icons=Pictures.Scan(s,ct);
                        foreach(int id in icons)add(id.ToString(),$"{id/1000:D3}000");
                        return "";
                    });
                    Section("Icon sets","Set",add=>{
                        if(icons==null)return "Icons unavailable";
                        foreach(var set in icons.GroupBy(n=>n/1000))
                            add($"{set.Key:D3}000",settings.Notes.GetValueOrDefault(set.Key.ToString())??"");
                        return "";
                    });
                    Section("Maps","Map",add=>{
                        foreach(var map in s.Tables.Map)
                            if(!string.IsNullOrEmpty(map.Id.ToString()))add(map.RowId.ToString(),map.Id.ToString());
                        return "";
                    });
                    var library=new StudioLibrary(s,settings);
                    for(int i=0;i<StudioLibrary.Categories.Length;i++)
                    {
                        var category=StudioLibrary.Categories[i];
                        progress("Studio · "+category);
                        Section("Studio",category,add=>{
                            foreach(var entry in i<5 ? Subject.Browse(s,i,ct) : library.Browse(i,ct))
                                add(VersionKey.StudioId(entry),entry.Name);
                            return i>=14 ? "Resolved paths only" : s.Partial ? "Partial client: only enumerable subjects" : "";
                        });
                    }
                }
                var feed=settings.Paths is {} paths && File.Exists(Path.Combine(paths.Cache,"current.json")) ? paths.Feed() : null;
                foreach(var pack in s.Archives)
                {
                    progress($"SqPack · {pack.Name} · {count:N0} entries");
                    Section("Files",VersionKey.Pack(pack),add=>{
                        using var packs=new SC.PackCollection(s.Packs.DataDirectory);
                        Asset[] entries;
                        string warning="";
                        try { entries=Asset.List(packs,pack,settings.Database,ct,feed); }
                        catch(Exception e) when(e is not (OperationCanceledException or OutOfMemoryException))
                        {
                            warning="Unresolved names: "+Error(e);
                            entries=Asset.List(packs,pack,"",ct);
                        }
                        var hashes=ClientInventory.FullHashes(packs.GetPack(pack.Identifier,pack.DVariant),ct);
                        foreach(var f in entries) add(VersionKey.AssetId(f,hashes),f.Path.StartsWith('~')?"":f.Path);
                        return warning;
                    });
                }
                ct.ThrowIfCancellationRequested();
                if(Stamp(s)!=stamp)throw new IOException("Client changed during capture. Scan again after patching.");
                info=new(label.Trim(),Path.GetFileName(settings.Root),ClientInventory.Build(s.Packs),stamp,s.Lang.ToString(),start,s.Partial,s.TablesOnly,count);
                using var meta=Sql(db,"INSERT INTO metadata VALUES(1,$p0)",JsonSerializer.Serialize(info));
                meta.Transaction=tx;meta.ExecuteNonQuery();
                tx.Commit();
            }
            ct.ThrowIfCancellationRequested();
            File.Move(temp,file);
            return new(file,info);
        }
        finally { if(File.Exists(temp)) File.Delete(temp); }
    }
}
