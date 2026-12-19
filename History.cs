using System.Text.Json;
namespace Godbert;

static class History
{
    static readonly object Sync = new();
    public static Dictionary<int, string> Read(Session session, int[] icons, bool update, string? directory=null)
    {
        string client = session.Lang switch
        {
            Language.ChineseSimplified => "ShanDa",
            Language.Korean => "ACTOZ",
            Language.ChineseTraditional or Language.TraditionalChinese => "Userjoy",
            _ => "SquareEnix"
        };
        var firstSeen = new Dictionary<int, string>();
        var snapshots=VersionStore.Read(directory);
        var signature=VersionStore.Stamp(session);
        var here=snapshots.FirstOrDefault(s=>s.Info.Stamp==signature);
        var tracked=new Dictionary<int,string>();
        if(here!=null)
        {
            foreach(var snapshot in snapshots.Where(s=>s.Info.Client==here.Info.Client && s.Info.Language==here.Info.Language &&
                s.Info.Captured<=here.Info.Captured).OrderBy(s=>s.Info.Captured))
                foreach(var entry in VersionStore.Find(snapshot,null,"Icons","Icon","",false,CancellationToken.None))
                    if(int.TryParse(entry.Id,out int icon))tracked.TryAdd(icon,snapshot.Info.Label);
        }
        if (session.Partial) return tracked;
        string legacy = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Godbert", "patches.json");
        var path = Path.Combine(Settings.Folder, "IconVersions", client + ".json");
        lock (Sync)
        {
            if (File.Exists(legacy))
            {
                try
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(legacy));
                    if (doc.RootElement.TryGetProperty(client, out var section) && section.TryGetProperty("icon", out var values))
                        foreach (var prop in values.EnumerateObject())
                            if (int.TryParse(prop.Name, out int id) && prop.Value.GetString() is string label) firstSeen[id] = label;
                }
                catch (Exception e) { Settings.Log(e.Message); }
            }
            foreach(var pair in tracked)firstSeen.TryAdd(pair.Key,pair.Value);
            if (File.Exists(path))
            {
                var saved = JsonSerializer.Deserialize<Dictionary<int, string>>(File.ReadAllText(path));
                if (saved != null) foreach (var pair in saved) firstSeen.TryAdd(pair.Key, pair.Value);
            }
            if (update)
            {
                // Record observation dates for new icons, never infer a patch from a copied .ver file.
                string stamp = "Seen " + DateTime.Now.ToString("yyyy-MM-dd");
                bool changed = false;
                foreach (int id in icons) changed |= firstSeen.TryAdd(id, stamp);
                if (changed)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(firstSeen));
                    File.Move(path + ".tmp", path, true);
                }
            }
        }
        return firstSeen;
    }
}
