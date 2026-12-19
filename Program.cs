global using Avalonia;
global using Avalonia.Controls;
global using Avalonia.Layout;
global using Avalonia.Media;
global using Avalonia.Threading;
global using Avalonia.Media.Imaging;
global using Avalonia.Input;
global using Avalonia.Platform.Storage;
global using SaintCoinach.Definitions;
global using SaintCoinach.Ex;
global using static Godbert.Ui;
global using Xiv = SaintCoinach.Xiv;
global using SC = SaintCoinach.IO;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using System.Text.Json;

namespace Godbert;

public sealed partial class App : Application
{
    [STAThread]
    static int Main(string[] args)
    {
        SQLitePCL.Batteries_V2.Init();
        return AppBuilder.Configure<App>().UsePlatformDetect().WithInterFont().StartWithClassicDesktopLifetime(args);
    }
    public override void Initialize() => AvaloniaXamlLoader.Load(this);
    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime life)
        {
            var args = life.Args ?? [];
            if (args is ["--check", var root, var output, ..])
            {
                life.ShutdownMode = ShutdownMode.OnExplicitShutdown;
                Dispatcher.UIThread.Post(async () =>
                {
                    try { await Checks.Run(root, output); life.Shutdown(0); }
                    catch (Exception e) { File.AppendAllText(output, e.ToString()); life.Shutdown(1); }
                });
            }
            else life.MainWindow = new Shell(args.FirstOrDefault());
        }
        base.OnFrameworkInitializationCompleted();
    }
}

sealed class Settings
{
    public DefinitionCatalog Catalog { get; set; } = new();
    public PathSettings? Paths { get; set; }
    public string Root { get; set; } = "";
    public bool IdleScan { get; set; } = true;
    public bool ShareVersions { get; set; }
    public bool PullVersions { get; set; }
    public string HubAddress { get; set; } = "";
    public AccessKeys Access {get;set;}=new();
    public string VersionDirectory { get; set; } = VersionStore.Home;
    public string Database { get; set; } = "";
    public string Definitions { get; set; } = "";
    public Dictionary<string,string> ClientDefinitions { get; set; } = new();
    public string? DefaultDefinitions { get; set; }
    public string DefinitionsFor(string root) => ClientDefinitions.GetValueOrDefault(root.ToUpperInvariant()) ?? DefaultDefinitions ?? Definitions;
    public void RememberDefinitions()
    {
        if (Root.Length != 0) ClientDefinitions[Root.ToUpperInvariant()] = Definitions;
    }
    public List<string> Clients { get; set; } = [];
    public bool ManagedClients { get; set; }
    public Settings ConnectionCopy() => (Settings)MemberwiseClone();

    public static string ClientRoot(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("Choose a game directory.");
        var dir = new DirectoryInfo(path.Trim().Trim('"'));
        if (dir.Name.Equals("ffxiv", StringComparison.OrdinalIgnoreCase) && dir.Parent?.Name.Equals("sqpack", StringComparison.OrdinalIgnoreCase) == true)
            dir = dir.Parent;
        if (dir.Name.Equals("sqpack", StringComparison.OrdinalIgnoreCase) && dir.Parent != null && Directory.Exists(Path.Combine(dir.FullName,"ffxiv")))
            dir = dir.Parent;
        if (dir.Name.Equals("game", StringComparison.OrdinalIgnoreCase) && dir.Parent != null && Directory.Exists(Path.Combine(dir.FullName,"sqpack","ffxiv")))
            dir = dir.Parent;
        return Path.TrimEndingDirectorySeparator(dir.FullName);
    }
    internal void NormalizeClients()
    {
        // Only migrate the exact development defaults. Preserve the active client and any user additions.
        if (!ManagedClients && Clients.Take(4).SequenceEqual(new[] { "D:/Games/FFXIV/DawnTrail", "D:/Games/SquareEnix",
            "D:/Projects/FFXIV/0aCli/kr", "D:/Projects/FFXIV/0aCli/tc" }, StringComparer.OrdinalIgnoreCase))
            Clients.RemoveRange(0, 4);
        ManagedClients = true;
        DefaultDefinitions ??= Definitions;
        static string Normalize(string path)
        {
            try { return ClientRoot(path); } catch (Exception) { return path; }
        }
        if (!string.IsNullOrWhiteSpace(Root)) Root = Normalize(Root);
        Clients = Clients.Append(Root).Where(p => !string.IsNullOrWhiteSpace(p)).Select(Normalize)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }
    public Language Language { get; set; }
    public Dictionary<string,TableLayout> TableLayouts {get;set;}=new();
    public List<string> Bookmarks { get; set; } = [];
    public Dictionary<string,CharacterPreset> Characters {get;set;}=new();
    public string SelectedCharacter {get;set;}="";
    public string SelectedRider {get;set;}="";
    public Dictionary<int,string> Passengers {get;set;}=[];
    public HashSet<string> StarredIconSets {get;set;}=[];
    public Dictionary<string, string> Notes { get; set; } = [];
    public bool FolderView { get; set; } = true;
    public string Theme {get;set;} = "System";
    public bool CompactSidebar { get; set; }
    public double IconSetsWidth { get; set; }=230;
    public double IconPreviewWidth { get; set; }=300;
    public double IconWindowWidth { get; set; }=640;
    public double IconWindowHeight { get; set; }=540;
    public bool DataIconHighRes { get; set; }
    public bool HighRes { get; set; }
    public bool Hq { get; set; }
    public static readonly string Folder = Environment.GetCommandLineArgs().Contains("--check") ?
        Path.Combine(Path.GetTempPath(), "Godbert.Checks", Environment.ProcessId.ToString()) : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Godbert.V2");
    static string Config => Path.Combine(Folder, "settings.json");
    public static Settings Load()
    {
        var settings=ReadSettings();
        settings.NormalizeClients();
        settings.ImportRemarks(Path.Combine(AppContext.BaseDirectory,"IconRemarks.json"));
        var dir=Path.Combine(AppContext.BaseDirectory,"catalog");
        // Public release keys ship independently of any network response.
        var defKey=Path.Combine(dir,"definitions-public.pem");
        if(settings.Catalog.PublicKey=="" && File.Exists(defKey))
        {
            settings.Catalog.PublicKey=File.ReadAllText(defKey);
            settings.Catalog.AutoUpdate=settings.Catalog.UseRelease=true;
        }
        var pathKey=Path.Combine(dir,"paths-public.pem");
        if(settings.Paths==null && File.Exists(pathKey))
        {
            const string project="ClayLivince/SaintCoinach.Paths";
            settings.Paths=new PathSettings{Repository=project,Location="https://github.com/"+project+"/releases/latest/download",
                KeyFile=pathKey,AutoUpdate=true,Cache=Path.Combine(Folder,"paths",SaintCoinach.Distribution.SignedFeed.Digest(File.ReadAllBytes(pathKey)))};
        }
        var key=Path.Combine(dir,"public.pem");
        if((settings.Paths==null || settings.Paths.Location=="" || settings.Paths.Location.EndsWith("catalog") && !File.Exists(settings.Paths.KeyFile)) &&
           File.Exists(key) && File.Exists(Path.Combine(dir,"manifest.json")))
            settings.Paths=new PathSettings{Location=dir,KeyFile=key,AutoUpdate=false,
                Cache=Path.Combine(Folder,"paths",SaintCoinach.Distribution.SignedFeed.Digest(File.ReadAllBytes(key)))};
        return settings;
    }
    public int ImportRemarks(string file)
    {
        if(!File.Exists(file))return 0;
        int added=0;
        try
        {
            using var doc=JsonDocument.Parse(File.ReadAllText(file));
            foreach(var entry in doc.RootElement.EnumerateObject())
            {
                if(!int.TryParse(entry.Name,out int id)||id<0||id%1000!=0)continue;
                string Field(string key)=>entry.Value.ValueKind==JsonValueKind.Object &&
                    entry.Value.TryGetProperty(key,out var value)&&value.ValueKind==JsonValueKind.String?value.GetString()?.Trim()??"":"";
                var remark=string.Join(" — ",new[]{Field("label"),Field("note")}.Where(t=>t!="").Distinct());
                if(remark!="" && Notes.TryAdd((id/1000).ToString(),remark))added++;
            }
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException){Log(ex.Message);}
        return added;
    }
    static Settings ReadSettings()
    {
        try
        {
            if (File.Exists(Config))
                return JsonSerializer.Deserialize<Settings>(File.ReadAllText(Config)) ?? new();
            var local = Path.Combine(AppContext.BaseDirectory, "Godbert.local.json");
            if (File.Exists(local))
                return new Settings { Paths = JsonSerializer.Deserialize<Settings>(File.ReadAllText(local))?.Paths };
        }
        catch (Exception e) { Log(e.Message); }
        return new();
    }
    public void Save()=>TrySave();
    public bool TrySave()
    {
        try
        {
            RememberDefinitions();
            Directory.CreateDirectory(Folder);
            File.WriteAllText(Config + ".tmp", JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(Config + ".tmp", Config, true);
            return true;
        }
        catch (Exception e) { Log(e.Message);return false; }
    }
    public static void Log(string message)
    {
        try { Directory.CreateDirectory(Folder); File.AppendAllText(Path.Combine(Folder, "godbert.log"), $"{DateTime.Now:u}  {message}\n"); } catch { }
    }
}

sealed class LoadingLayer : Border
{
    int pending;
    public LoadingLayer()
    {
        IsVisible=false;
        Background=ColorOf("#60101720");
        var box=Card(Col(Label("Loading…"),new ProgressBar{IsIndeterminate=true,Width=112,Height=4}));
        box.HorizontalAlignment=HorizontalAlignment.Center;
        box.VerticalAlignment=VerticalAlignment.Center;
        Child=box;
    }
    public IDisposable BeginLoad()
    {
        pending++;
        IsVisible=true;
        return new Scope(this);
    }
    sealed class Scope(LoadingLayer owner) : IDisposable
    {
        public void Dispose()=>owner.IsVisible=--owner.pending>0;
    }
}

static partial class Ui
{

    public static readonly IBrush Muted = ColorOf("#A4B4C9"), Accent = ColorOf("#F3D995"), PanelBg = ColorOf("#1C2431"), CanvasBg = ColorOf("#111721");
    public static TextBlock Label(string text = "", double size = 14, IBrush? brush = null) =>
        new() { Text = text, FontSize = size, Foreground = brush ?? Ink, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    public static TextBox Input(string placeholder = "", string? value = null) => new() { PlaceholderText = placeholder, Text = value, MinWidth = 80 };
    public static Button Btn(string text, Action action, bool primary = false)
    {
        var b = new Button { Content = text, VerticalAlignment = VerticalAlignment.Center };
        if (primary) b.Classes.Add("accent");
        b.Click += (_, _) => action();
        return b;
    }
    public static Button Actions(string label,params (string Label,Action Run)[] entries)
    {
        var flyout=new MenuFlyout();
        foreach(var (text,run) in entries)
        {
            var option=new MenuItem{Header=text};
            option.Click+=(_,_)=>run();
            flyout.Items.Add(option);
        }
        return new Button{Content=label+"  ▾",Flyout=flyout,VerticalAlignment=VerticalAlignment.Center};
    }
    public static StackPanel Row(params Control[] nodes) => Stack(Orientation.Horizontal, nodes);
    public static StackPanel Col(params Control[] nodes) => Stack(Orientation.Vertical, nodes);
    static StackPanel Stack(Orientation orientation, Control[] nodes)
    {
        var p = new StackPanel { Orientation = orientation, Spacing = 8 };
        foreach (var n in nodes) p.Children.Add(n);
        return p;
    }
    public static Grid H(string columns, params Control[] nodes) => Arrange(columns, false, nodes);
    public static Grid V(string rows, params Control[] nodes) => Arrange(rows, true, nodes);
    static Grid Arrange(string sizes, bool vertical, Control[] nodes)
    {
        var grid = new Grid();
        if (vertical) { grid.RowDefinitions = new(sizes); grid.RowSpacing = 9; }
        else { grid.ColumnDefinitions = new(sizes); grid.ColumnSpacing = 10; }
        for (int i = 0; i < nodes.Length; i++)
        {
            if (vertical) Grid.SetRow(nodes[i], i); else Grid.SetColumn(nodes[i], i);
            grid.Children.Add(nodes[i]);
        }
        return grid;
    }
    public static Border Card(Control child, int pad = 12) => new() { Child = child, Background = PanelBg, CornerRadius = new(8), Padding = new(pad), ClipToBounds = true };
    public static ComboBox Choice<T>(IEnumerable<T> items, int index = 0) => new() { ItemsSource = items.ToArray(), SelectedIndex = index, MinWidth = 85 };
    public static TextBox Output() => new() { IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, FontFamily = "Cascadia Mono,Consolas,monospace", FontSize = 13 };
    public static void Enter(TextBox box, Action action) => box.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; action(); } };
    public static string Safe(string s) => string.Concat(s.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c)).TrimEnd('.', ' ');
    public static string Error(Exception ex) => ex.GetBaseException().Message;
    public static string Short(string s, int max = 200) => s.Length > max ? s[..max] + "…" : s;
}

sealed class Session : IDisposable
{
    public DefinitionGame Game { get; }
    public Language Lang { get; }
    public PackInfo[] Archives { get; }
    public bool Partial { get; }
    public bool TablesOnly => Archives.Length > 0 && Archives.All(p => p.Id >> 16 == 0x0a);
    public ExCollection Excel => Game.GetExcel(Lang);
    public SC.PackCollection Packs => Excel.PackCollection;
    public Xiv.SheetCatalog Tables => Game.Tables.In(Lang);
    readonly MaterialSources? materials;
    public Session(string path, string definitions, Language requested,IEnumerable<string>? clients=null)
    {
        Game = DefinitionGame.OpenLocal(string.IsNullOrWhiteSpace(definitions) ? null : definitions, Language.None, new GameClient(path) { AllowPartialSheets = true, AllowInferredColumns = true });
        try
        {
            Lang = Game.Languages.Contains(requested) ? requested : Game.DefaultLanguage;
            Archives = PackInfo.Find(this).ToArray();
            foreach (var warning in Game.ReleaseWarnings) Settings.Log(warning);
            try { Partial = !Excel.SheetExists("Item") || !Excel.GetInstalledLanguages("Item").Contains(Lang); }
            catch (Exception e) when (e is not OutOfMemoryException) { Partial = true; Settings.Log(e.Message); }
            if(Partial&&clients!=null)
                materials=new(Packs,clients.Select(c=>Path.Combine(c,"game","sqpack")));
        }
        catch { Game.Dispose(); throw; }
    }
    Task<ILookup<(ushort Model,string Clip),MonsterAction>>? actions;
    public Task<ILookup<(ushort Model,string Clip),MonsterAction>> MonsterActions()
    {
        lock(animationLifetime)
            return actions??=Task.Run(()=>MonsterAction.ByModel(Game,Lang,animationLifetime.Token));
    }
    Xiv.MountIndex? mounts;
    Xiv.MountIndex Mounts(CancellationToken ct)=>mounts??=Xiv.MountIndex.Build(Tables,ct,Settings.Log);
    internal string? MountName(int row,CancellationToken ct)=>Mounts(ct).Name(row);
    internal string? MountName(string path,CancellationToken ct)=>Mounts(ct).Name(path);
    internal bool MultiMount(int row,string path,CancellationToken ct)=>Mounts(ct).IsMulti(row,path);
    internal volatile int AnimationProgress;
    readonly CancellationTokenSource animationLifetime=new();
    Task<ILookup<ushort,PapFile.MonsterAnimation>>? animations;
    public Task<ILookup<ushort,PapFile.MonsterAnimation>> MonsterAnimations()
    {
        lock(animationLifetime)
        {
            if(animations==null || animations.IsFaulted)
                animations=Task.Run(()=>PapFile.MonsterAnimations(Packs,animationLifetime.Token,Path.Combine(Settings.Folder,"Animations"),percent=>AnimationProgress=percent));
            return animations;
        }
    }
    string[]? levels;
    internal string[] Levels(CancellationToken ct)
    {
        if(levels!=null)return levels;
        var paths=Archives.Where(a=>a.Id>>16==2)
            .SelectMany(a=>SaintCoinach.Graphics.Territory.DiscoverLevels(Packs.GetPack(a.Identifier,a.DVariant),ct))
            .Distinct().Order(StringComparer.Ordinal).ToArray();
        ct.ThrowIfCancellationRequested();
        return levels=paths;
    }
    public void Dispose()
    {
        animationLifetime.Cancel();
        materials?.Dispose();
        var running=Task.WhenAll((Task?)animations??Task.CompletedTask,(Task?)actions??Task.CompletedTask);
        if(!running.IsCompleted)
            _=running.ContinueWith(_=>Game.Dispose(),TaskScheduler.Default);
        else Game.Dispose();
    }
}
