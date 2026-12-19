using Avalonia.Styling;
using Avalonia.Controls.ApplicationLifetimes;

namespace Godbert;

static partial class Ui
{
    static class Palette
    {
        internal static readonly Dictionary<string,string> Light=new(){
            ["#FFFFFF"]="#182333", ["#A4B4C9"]="#526274", ["#26F3D995"]="#35B17C0F", ["#19FFFFFF"]="#22182333",
            ["#1C2431"]="#EDF1F6", ["#111721"]="#FAFBFD", ["#F3D995"]="#805906",
            ["#514732"]="#F8E7BD", ["#77E5AC"]="#096537", ["#99CFFF"]="#0758A3",
            ["#93C5FD"]="#1454AB", ["#86E0C2"]="#00684D", ["#FBC783"]="#944800",
            ["#CE9AF7"]="#6F3297", ["#93A5B8"]="#43526B", ["#B8C7D7"]="#354054"
        };
        internal static readonly Dictionary<string,SolidColorBrush> Brushes=new();
        internal static bool IsLight;
    }
    public static readonly IBrush Ink=ColorOf("#FFFFFF"), Gold=ColorOf("#F3D995"), NavActive=ColorOf("#514732");
    public static IBrush ColorOf(string hex)
    {
        if(!Palette.Light.TryGetValue(hex,out var light))return Brush.Parse(hex);
        if(!Palette.Brushes.TryGetValue(hex,out var brush))
            Palette.Brushes[hex]=brush=new SolidColorBrush(Color.Parse(Palette.IsLight?light:hex));
        return brush;
    }
    internal static void ApplyPalette(bool light)
    {
        Palette.IsLight=light;
        foreach(var (key,brush) in Palette.Brushes)
            brush.Color=Color.Parse(light?Palette.Light[key]:key);
    }
}

sealed partial class Shell
{
    static string? preference;
    static void SetTheme(string value)
    {
        preference=value;
        var app=Application.Current!;
        app.RequestedThemeVariant=value switch{
            "Light"=>ThemeVariant.Light, "Dark"=>ThemeVariant.Dark,
            _=>OperatingSystem.IsWindows()?ThemeVariant.Default:ThemeVariant.Dark
        };
        ApplyPalette(app.ActualThemeVariant==ThemeVariant.Light);
    }
    void InitializeTheme()
    {
        if(preference==null){
            var app=Application.Current!;
            app.ActualThemeVariantChanged+=(_,_)=>ApplyPalette(app.ActualThemeVariant==ThemeVariant.Light);
            SetTheme(Pref.Theme);
        }
        Pref.Theme=preference!;
    }
    Button ThemeButton()
    {
        void Change(string value){
            SetTheme(value);
            if(Application.Current!.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime life)
                foreach(var shell in life.Windows.OfType<Shell>())shell.Pref.Theme=value;
            Pref.Theme=value;
            Pref.Save();
        }
        var button=new Button();
        void Update(){
            bool light=ActualThemeVariant==ThemeVariant.Light;
            Glyph.Set(button,light?"\uF186":"\uF185",light?"Switch to dark theme":"Switch to light theme");
        }
        ActualThemeVariantChanged+=(_,_)=>Update();
        Update();
        button.Click+=(_,_)=>Change(ActualThemeVariant==ThemeVariant.Light?"Dark":"Light");
        var system=new MenuItem{Header=OperatingSystem.IsWindows()?"Follow Windows theme":"Use default theme"};
        system.Click+=(_,_)=>Change("System");
        button.ContextMenu=new ContextMenu{ItemsSource=new[]{system}};
        return button;
    }
}
