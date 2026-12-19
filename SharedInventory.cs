using System.IO.Compression;
using System.Text;
using System.Text.Json;
using SaintCoinach.Distribution;

namespace Godbert;

static partial class VersionStore
{
    static string PathKey(string id)=>id.Contains('/')?SignedFeed.Digest(Encoding.UTF8.GetBytes(id)):id;
    static bool IsPath(string kind,string scope)=>kind=="Studio" && scope is "PAP files" or "AVFX files";
    public static byte[] Encode(Snapshot snapshot,CancellationToken ct)
    {
        using var memory=new MemoryStream();
        using(var gzip=new GZipStream(memory,CompressionLevel.Fastest,true))
        using(var output=new StreamWriter(gzip,new UTF8Encoding(false),65536){NewLine="\n"})
        using(var db=Open(snapshot.File))
        {
            var meta=snapshot.Info;
            string build=meta.Build.Length<=40 && meta.Build.All(c=>char.IsAsciiDigit(c)||c=='.')?meta.Build:"";
            output.WriteLine($"SC1\t{build}\t{meta.Language}\t{(meta.Partial?1:0)}\t{(meta.TablesOnly?1:0)}");
            using var query=Sql(db,"SELECT id FROM items WHERE kind=$p0 AND scope=$p1 ORDER BY id","","");
            query.Prepare();
            foreach(var g in Scopes(snapshot))
            {
                ct.ThrowIfCancellationRequested();
                List<string>? hashes=IsPath(g.Kind,g.Scope)?new():null;
                output.WriteLine($"#{g.Kind}\t{g.Scope}\t{(g.Warning==""?0:1)}");
                query.Parameters[0].Value=g.Kind;
                query.Parameters[1].Value=g.Scope;
                using var reader=query.ExecuteReader();
                while(reader.Read())
                {
                    ct.ThrowIfCancellationRequested();
                    if(hashes==null)output.WriteLine(reader.GetString(0));
                    else hashes.Add(PathKey(reader.GetString(0)));
                }
                if(hashes!=null)foreach(var id in hashes.Order(StringComparer.Ordinal))output.WriteLine(id);
            }
        }
        var bytes=memory.ToArray();
        InventoryWire.Read(bytes,ct);
        return bytes;
    }

    public static void Import(string directory,HubEntry entry,byte[] bytes,CancellationToken ct)
    {
        if(bytes.Length!=entry.Size || SignedFeed.Digest(bytes)!=entry.Id)throw new InvalidDataException("Inventory checksum failed");
        Directory.CreateDirectory(directory);
        string dest=Path.Combine(directory,"shared-"+entry.Id+".gbversion");
        if(File.Exists(dest))return;
        string temp=dest+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            using(var db=Open(temp,true))
            {
                using(var init=Sql(db,Schema))init.ExecuteNonQuery();
                using var tx=db.BeginTransaction();
                using var insert=Sql(db,"INSERT INTO items VALUES($p0,$p1,$p2,'')","","","");
                insert.Transaction=tx;insert.Prepare();
                string kind="",scope="",warning="";
                long total=0,n=0;
                void Flush()
                {
                    if(kind=="")return;
                    using var save=Sql(db,"INSERT INTO coverage VALUES($p0,$p1,$p2,$p3)",kind,scope,n,warning);
                    save.Transaction=tx;save.ExecuteNonQuery();
                }
                var header=InventoryWire.Read(bytes,ct,(k,s,w)=>{
                    Flush();kind=k;scope=s;n=0;warning=w?"Incomplete on contributor client":"";
                    insert.Parameters[0].Value=k;insert.Parameters[1].Value=s;
                },id=>{
                    insert.Parameters[2].Value=id;
                    insert.ExecuteNonQuery();n++;total++;
                });
                Flush();
                string label=header.Build==""?"Unversioned":header.Build;
                var info=new VersionInfo(label+" · "+entry.Id[..8],"Community",header.Build,"shared-"+entry.Id,
                    header.Language,entry.Received,header.Partial,header.TablesOnly,total);
                using var meta=Sql(db,"INSERT INTO metadata VALUES(1,$p0)",JsonSerializer.Serialize(info));
                meta.Transaction=tx;meta.ExecuteNonQuery();tx.Commit();
            }
            ct.ThrowIfCancellationRequested();
            try {File.Move(temp,dest);} catch(IOException) when(File.Exists(dest)){}
        }
        finally{File.Delete(temp);}
    }
}
