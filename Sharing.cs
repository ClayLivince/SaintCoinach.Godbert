using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using SaintCoinach.Distribution;

namespace Godbert;

sealed record HubEntry(string Id,DateTime Received,int Size,InventoryHeader? Inventory=null)
{
    public override string ToString()=>(Inventory is {} h?$"{(h.Build==""?"Unversioned":h.Build)} · {h.Language}{(h.Partial?" · partial":"")}   ":"")+$"{Received.ToLocalTime():yyyy-MM-dd HH:mm}   {Id[..12]}   {Size:N0} bytes";
}

sealed class Sharing
{
    static readonly HttpClient Client=new(new HttpClientHandler{AllowAutoRedirect=false}){Timeout=TimeSpan.FromMinutes(5)};
    public readonly string Root;
    readonly AccessKeys access=new();
    public Sharing(Settings settings):this(settings.HubAddress){access=settings.Access;}
    public Sharing(string address)
    {
        if(!Uri.TryCreate(address,UriKind.Absolute,out var uri) || !SignedFeed.IsHub(address.TrimEnd('/')+"/v1/releases/paths") ||
           uri.UserInfo!="" || uri.Query!="" || uri.Fragment!="")throw new ArgumentException("Enter an HTTPS Hub URL or loopback HTTP address.");
        Root=uri.AbsoluteUri.TrimEnd('/');
    }
    static int Limit(string channel)=>channel switch {
        "definitions"=>8388608,"paths"=>1048576,"versions"=>InventoryWire.Limit,_=>throw new ArgumentException()
    };
    static void Check(HubEntry e,string channel)
    {
        if(!Regex.IsMatch(e.Id,@"\A[a-f0-9]{64}\z") || e.Size<1 || e.Size>Limit(channel))throw new InvalidDataException("Invalid Hub catalog");
    }
    HttpRequestMessage Request(string path,string? role=null)
    {
        var request=new HttpRequestMessage(HttpMethod.Get,Root+"/v1/"+path);
        if(role!=null)
        {
            string? token=access.Read(role,Root);
            if(string.IsNullOrWhiteSpace(token))throw new InvalidOperationException($"Enter the Hub {role} token in Workspace.");
            request.Headers.Authorization=new AuthenticationHeaderValue("Bearer",token);
        }
        return request;
    }
    async Task<byte[]> Get(string channel,string suffix,int max,CancellationToken ct)
    {
        using var req=Request(channel+suffix,channel=="versions"?null:"REVIEW");
        using var response=await Client.SendAsync(req,HttpCompletionOption.ResponseHeadersRead,ct);
        response.EnsureSuccessStatusCode();
        using var input=await response.Content.ReadAsStreamAsync(ct);
        using var output=new MemoryStream();
        byte[] buffer=new byte[65536];
        int n;
        while((n=await input.ReadAsync(buffer,ct))>0)
        {
            if(output.Length+n>max)throw new InvalidDataException("Hub response too large");
            output.Write(buffer,0,n);
        }
        return output.ToArray();
    }
    public async Task<HubEntry[]> List(string channel,CancellationToken ct)
    {
        var data=await Get(channel,"",8_388_608,ct);
        var entries=JsonSerializer.Deserialize<HubEntry[]>(data,JsonSerializerOptions.Web)??throw new InvalidDataException();
        foreach(var entry in entries)Check(entry,channel);
        return entries;
    }
    public async Task<byte[]> Fetch(string channel,HubEntry entry,CancellationToken ct)
    {
        Check(entry,channel);
        var data=await Get(channel,"/"+entry.Id,entry.Size,ct);
        if(data.Length!=entry.Size || SignedFeed.Digest(data)!=entry.Id)throw new InvalidDataException("Hub checksum failed");
        return data;
    }
    public async Task<string> Submit(string channel,byte[] bytes,CancellationToken ct)
    {
        if(bytes.Length>Limit(channel))throw new InvalidDataException("Submission too large");
        var id=SignedFeed.Digest(bytes);
        using var req=Request(channel+"/"+id,"WRITE");
        req.Method=HttpMethod.Put;req.Content=new ByteArrayContent(bytes);
        using var response=await Client.SendAsync(req,HttpCompletionOption.ResponseHeadersRead,ct);
        response.EnsureSuccessStatusCode();
        return id;
    }

    public async Task Publish(string channel,SignedFeed feed,CancellationToken ct)
    {
        var manifest=await File.ReadAllBytesAsync(Path.Combine(feed.Location,"manifest.json"),ct);
        var release=feed.Verify(manifest);
        async Task Send(string name,byte[] content)
        {
            using var req=Request("releases/"+channel+"/"+name,"REVIEW");
            req.Method=HttpMethod.Put;
            req.Headers.Add("X-Manifest-Bytes",manifest.Length.ToString());
            req.Content=new ByteArrayContent(content);
            using var response=await Client.SendAsync(req,HttpCompletionOption.ResponseHeadersRead,ct);
            response.EnsureSuccessStatusCode();
        }
        foreach(var shard in release.Shards)
        {
            var path=Path.Combine(feed.Location,shard.FileName());
            if(new FileInfo(path).Length!=shard.Size)throw new InvalidDataException("Invalid shard size");
            var data=await File.ReadAllBytesAsync(path,ct);
            if(SignedFeed.Digest(data)!=shard.Sha256)throw new InvalidDataException("Invalid shard digest");
            await Send(shard.FileName(),[..manifest,..data]);
        }
        await Send("manifest.json",manifest);
    }

    // Run on a worker. The immutable local snapshots form a durable retry queue.
    public async Task<string> Sync(Settings settings,CancellationToken ct)
    {
        var entries=await List("versions",ct);
        var known=entries.Select(e=>e.Id).ToHashSet();
        var local=VersionStore.Read(settings.VersionDirectory);
        var seen=local.Where(s=>s.Info.Stamp.StartsWith("shared-")).Select(s=>s.Info.Stamp[7..]).ToHashSet();
        int sent=0,received=0,failed=0;
        foreach(var s in local.Where(s=>!s.Info.Stamp.StartsWith("shared-")))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var f=new FileInfo(s.File);
                var marker=Path.Combine(Settings.Folder,"inventory-cache",SignedFeed.Digest(Encoding.UTF8.GetBytes(
                    $"SC1|{f.FullName}|{f.Length}|{f.LastWriteTimeUtc.Ticks}")));
                string id=File.Exists(marker)?File.ReadAllText(marker):"";
                if(known.Contains(id)){seen.Add(id);continue;}
                if(!settings.ShareVersions)continue;
                var data=VersionStore.Encode(s,ct);
                id=SignedFeed.Digest(data);
                if(!known.Contains(id)){await Submit("versions",data,ct);known.Add(id);sent++;}
                seen.Add(id);
                Directory.CreateDirectory(Path.GetDirectoryName(marker)!);
                File.WriteAllText(marker,id);
            }
            catch(Exception ex) when(ex is not (OperationCanceledException or OutOfMemoryException))
            {failed++;Settings.Log("Hub upload: "+ex.Message);}
        }
        if(settings.PullVersions)
        {
            foreach(var entry in entries.Where(e=>!seen.Contains(e.Id)).Take(2))
            {
                try
                {
                    var data=await Fetch("versions",entry,ct);
                    VersionStore.Import(settings.VersionDirectory,entry,data,ct);
                    received++;
                }
                catch(Exception ex) when(ex is not (OperationCanceledException or OutOfMemoryException))
                {failed++;Settings.Log("Hub download: "+ex.Message);}
            }
        }
        return $"Hub · {entries.Length+sent} inventories · sent {sent} · received {received} · failed {failed}";
    }
}
