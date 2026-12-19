using System.Security.Cryptography;
using SaintCoinach.Distribution;
namespace Godbert;

sealed partial class SettingsPage
{
    Control Sources()
    {
        var p=W.Pref;
        var paths=p.Paths??new PathSettings();
        var catalog=p.Catalog;
        var definitions=Input("Local folder or Hub feed · blank for GitHub",catalog.LocalFeed);
        var pathFeed=Input("Signed feed URL or folder",paths.Location);
        var reviews=Input("Review directory",paths.ReviewRoot);
        var versions=Input("History directory",p.VersionDirectory);
        var defKey=Input(catalog.PublicKey==""?"Public PEM file":"Trusted key installed · choose a file to replace");
        var pathKey=Input("Public PEM file",paths.KeyFile);
        var autoDef=new CheckBox{Content="Update active definition releases on startup",IsChecked=catalog.AutoUpdate};
        var autoPaths=new CheckBox{Content="Update path releases on startup",IsChecked=paths.AutoUpdate};
        Control Field(string title,TextBox box,bool folder=true)=>H("164,*,Auto",Label(title,14),box,Btn("Browse",()=>Run(async()=>{
            var file=folder?await W.Folder(title):await W.Pick(title);
            if(file!=null)box.Text=file;
        })));
        string PublicKey(string path)
        {
            var pem=File.ReadAllText(path);
            if(!pem.StartsWith("-----BEGIN PUBLIC KEY-----")||pem.Contains("PRIVATE KEY"))throw new InvalidDataException("Select a public PEM key.");
            using var key=ECDsa.Create();key.ImportFromPem(pem);
            return key.ExportSubjectPublicKeyInfoPem();
        }
        void SaveSources()
        {
            var location=definitions.Text?.Trim()??"";
            if(location!=""&&!SignedFeed.IsHub(location)&&!Path.IsPathFullyQualified(location))
                throw new ArgumentException("Enter an absolute definition folder or Hub feed.");
            var review=reviews.Text?.Trim()??"";
            var history=versions.Text?.Trim()??"";
            if(!Path.IsPathFullyQualified(review)||!Path.IsPathFullyQualified(history))throw new ArgumentException("Use absolute directory paths.");
            var nextKey=pathKey.Text?.Trim()??"";
            var key=string.IsNullOrWhiteSpace(defKey.Text)?catalog.PublicKey:PublicKey(defKey.Text.Trim());
            if(nextKey!=""&&nextKey!=paths.KeyFile)
            {
                PublicKey(nextKey);
                paths.Cache=Path.Combine(Settings.Folder,"paths",SignedFeed.Digest(File.ReadAllBytes(nextKey)));
            }
            catalog.PublicKey=key;catalog.LocalFeed=location;catalog.AutoUpdate=autoDef.IsChecked==true;
            paths.KeyFile=nextKey;paths.ReviewRoot=review;paths.Location=pathFeed.Text?.Trim()??"";
            paths.AutoUpdate=autoPaths.IsChecked==true;
            p.Paths=paths;p.VersionDirectory=history;
            W.ResetIdle();p.Save();Sharing.RefreshSources();W.Status("Sources saved");
        }
        return new ScrollViewer{Content=Col(Card(Col(Label("DEFINITIONS",13,Accent),
            Field("Release feed",definitions),Field("Trusted key",defKey,false),autoDef)),
            Card(Col(Label("PATHS",13,Accent),Field("Release feed",pathFeed),Field("Trusted key",pathKey,false),Field("Review directory",reviews),autoPaths)),
            Card(Col(Label("VERSIONS",13,Accent),Field("History directory",versions))),
            Card(Row(Label("Icon set remarks",14),Btn("Import IconRemarks.json",()=>Run(async()=>{
                if(await W.Pick("Legacy IconRemarks.json") is not {} file)return;
                var added=p.ImportRemarks(file);p.Save();
                W.Status($"Imported {added} icon set remarks. Existing remarks were preserved.");
            })))),
            Row(Btn("Save sources",()=>Run(()=>{SaveSources();return Task.CompletedTask;}),true),Btn("Copy history path",()=>W.Copy(p.VersionDirectory))))};
    }
}
