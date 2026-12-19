using System.IO.Compression;
using SaintCoinach.Schema.Editor;
using SaintCoinach.Schema.Editor.Views;
using SaintCoinach.Schema.Editor.ViewModels;

namespace Godbert;

static class SchemaHost
{
    public static DateTime LastEdit(string? path) => !Directory.Exists(path) ? DateTime.MinValue :
        Directory.EnumerateFiles(path,"*.json").Select(File.GetLastWriteTimeUtc).DefaultIfEmpty().Max();

    public static async Task<EditorSettings> SettingsFor(Session session, Settings pref)
    {
        var config = EditorSettings.Load(Path.Combine(Settings.Folder, "editor.json"));
        config.ClientView = true;
        config.ClientPath = pref.Root;
        config.Language = session.Lang.ToString();
        if (pref.Catalog.UseRelease && string.IsNullOrWhiteSpace(pref.Definitions))
        {
            config.Managed=false;
            config.DefinitionsPath=await Task.Run(()=>
            {
                var hub=pref.Catalog.Hub(pref.Root);
                hub.Initialize(pref.Catalog.Baseline(pref.Root));
                return hub.Checkout(pref.Catalog.Branch);
            });
        }
        else if (Directory.Exists(pref.Definitions))
        {
            if (config.DefinitionsPath != pref.Definitions) config.Managed = false;
            config.DefinitionsPath = pref.Definitions;
        }
        else
        {
            config.Managed = false;
            var folder = Path.Combine(Settings.Folder, "Definitions");
            if (!Directory.Exists(folder))
                await Task.Run(() =>
                {
                    using var zip = typeof(DefinitionGame).Assembly.GetManifestResourceStream("SaintCoinach.Sheets.zip")
                        ?? throw new InvalidDataException("Missing definition bundle.");
                    string temp = folder + "." + Guid.NewGuid().ToString("N");
                    try
                    {
                        ZipFile.ExtractToDirectory(zip, temp);
                        Directory.CreateDirectory(Path.Combine(temp,"config"));
                        foreach(var rule in Directory.EnumerateFiles(Path.Combine(AppContext.BaseDirectory,"config"),"*.json"))
                            File.Copy(rule,Path.Combine(temp,"config",Path.GetFileName(rule)),true);
                        if (!File.Exists(Path.Combine(temp, "Item.json"))) throw new InvalidDataException("Invalid definition bundle.");
                        try { Directory.Move(temp, folder); }
                        catch (IOException) when (Directory.Exists(folder)) { }
                    }
                    finally { if (Directory.Exists(temp)) Directory.Delete(temp, true); }
                });
            config.DefinitionsPath = folder;
        }
        config.Managed = false;
        if (string.Equals(config.OldDataPath, pref.Root, StringComparison.OrdinalIgnoreCase)) config.OldDataPath = null;
        return config;
    }

    public static async Task Start(MainWindow window, MainViewModel vm, EditorSettings config, string? sheet)
    {
        await window.StartAsync(config);
        if (sheet != null && vm.Sheets.FirstOrDefault(s => s.Name == sheet) is { } match)
            vm.SelectedSheetItem = match;
    }
}
