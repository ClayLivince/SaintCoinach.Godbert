using System.Security.Cryptography;
using System.Text.Json;
using SaintCoinach.Distribution;
using SaintCoinach.Paths;
namespace Godbert;

static class HubChecks
{
    public static async Task Run(Settings settings,string game,Action<string> log)
    {
        var ct=CancellationToken.None;
        var folder=Environment.GetCommandLineArgs()[^2];
        var test=File.ReadAllLines(Path.Combine(folder,"client.test"));
        settings.HubAddress=test[0];
        settings.Access.Store("REVIEW",test[2],test[0]);
        var hub=new Sharing(settings);
        if(!new Uri(hub.Root).IsLoopback)throw new InvalidOperationException("Tests require a loopback server");

        string At(string name)=>Path.Combine(folder,name);
        void Check(bool ok,string what){if(!ok)throw new Exception(what);log(what+" OK");}
        settings.Root=Settings.ClientRoot(game);
        settings.Definitions=Environment.GetCommandLineArgs().Last() is var defs && defs!="-" ? defs : "";
        settings.Language=Language.ChineseSimplified;
        if(settings.Paths is {} p)await p.Feed().Update(ct);
        settings.VersionDirectory=At("first");
        settings.Notes["783"]="PRIVATE-CHECK";
        Check(Shell.CaptureMissing(settings,ct),"First background capture");
        Check(!Shell.CaptureMissing(settings,ct),"Skip unchanged");
        settings.ShareVersions=true;
        settings.Access.Store("WRITE",Guid.NewGuid().ToString("N"),hub.Root);
        log(await hub.Sync(settings,ct));
        Check((await hub.List("versions",ct)).Length==0,"Bad key rejected");
        settings.Access.Store("WRITE",test[1],hub.Root);
        settings.Save();
        var restored=Settings.Load();
        Check(restored.Access.Read("WRITE",hub.Root)==test[1] && restored.Access.Read("WRITE",hub.Root+"/other")=="" &&
            !JsonSerializer.Serialize(restored).Contains(test[1]),"Protected credentials");
        log(await hub.Sync(settings,ct));
        log(await hub.Sync(settings,ct));
        var source=VersionStore.Read(settings.VersionDirectory).Single();
        var entry=(await hub.List("versions",ct)).Single();
        var bytes=await hub.Fetch("versions",entry,ct);
        log($"Wire {bytes.Length} vs local {new FileInfo(source.File).Length}");
        using(var input=new System.IO.Compression.GZipStream(new MemoryStream(bytes),System.IO.Compression.CompressionMode.Decompress))
        using(var r=new StreamReader(input))
        {
            string text=r.ReadToEnd();
            Check(!text.Contains("PRIVATE-CHECK")&&!text.Contains("exd/root.exl")&&!text.Contains("\t"+source.Info.Client+"\t"),"Redaction");
        }
        settings.VersionDirectory=At("second");
        settings.PullVersions=true;
        log(await hub.Sync(settings,ct));log(await hub.Sync(settings,ct));
        var other=VersionStore.Read(settings.VersionDirectory).Single();
        foreach(var kind in new[]{"Files","Rows","Maps","Sheets","Icons","Icon sets","Studio"})
            Check(VersionStore.Counts(other,source,kind,ct).Count==0 &&
                VersionStore.Counts(source,other,kind,ct).Count==0,kind+" round trip");
        var proposal=new Proposal(1,[Candidate.Create("0a0000","exd/root.exl","both")]);
        var submission=new Submission("demo","Review",[new Change("Item.json",null,"{}"u8.ToArray())]);
        foreach(var channel in new[]{"paths","definitions"})
        {
            var data=channel=="paths"?JsonSerializer.SerializeToUtf8Bytes(proposal,Proposal.Json):JsonSerializer.SerializeToUtf8Bytes(submission);
            await hub.Submit(channel,data,ct);await hub.Submit(channel,data,ct);
            var item=(await hub.List(channel,ct)).Single();
            Check((await hub.Fetch(channel,item,ct)).SequenceEqual(data),channel+" proposal");
            try{await hub.Submit(channel,[0],ct);throw new Exception("Bad proposal accepted");}
            catch(HttpRequestException e) when(e.StatusCode==System.Net.HttpStatusCode.BadRequest){log("Rejected invalid "+channel);}
        }
        using var signer=ECDsa.Create();
        var pub=signer.ExportSubjectPublicKeyInfoPem();
        Directory.CreateDirectory(At("defs"));File.WriteAllText(At("defs/Item.json"),"{}");
        new DefinitionFeed(At("signed/definitions"),pub,At("cache"),_=>{}).Publish(At("defs"),signer.ExportPkcs8PrivateKeyPem(),"test");
        Directory.CreateDirectory(At("seed"));Directory.CreateDirectory(At("approved"));
        File.WriteAllText(At("seed/0a0000.txt"),"exd/root.exl\n");
        File.WriteAllText(At("test.pem"),signer.ExportPkcs8PrivateKeyPem());
        Publisher.Publish(At("seed"),At("approved"),At("signed/paths"),At("test.pem"),1,"test");
        File.WriteAllText(At("definitions-public.pem"),pub);
        File.WriteAllText(At("paths-public.pem"),pub);
        await hub.Publish("definitions",new DefinitionFeed(At("signed/definitions"),pub,"",_=>{}),ct);
        await hub.Publish("paths",new PathFeed(At("signed/paths"),pub,""),ct);
        Check((await new PathFeed(hub.Root+"/v1/releases/paths",pub,At("pathcache")).Update(ct)).Sequence==1,"Signed path feed");
        Check((await new DefinitionFeed(hub.Root+"/v1/releases/definitions",pub,At("defcache"),_=>{}).Update(ct)).Sequence==1,"Signed definition feed");
        log("DONE");
    }
}
