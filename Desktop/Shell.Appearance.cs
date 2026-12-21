using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Styling;
using Godbert.Controls;

namespace Godbert.Desktop;

sealed partial class Shell
{
    static string? preference;

    static void SetTheme(string value)
    {
        preference = value;
        var app = Application.Current!;
        app.RequestedThemeVariant = value switch
        {
            "Light" => ThemeVariant.Light,
            "Dark" => ThemeVariant.Dark,
            _ => OperatingSystem.IsWindows() ? ThemeVariant.Default : ThemeVariant.Dark,
        };
        ApplyPalette(app.ActualThemeVariant == ThemeVariant.Light);
    }

    void InitializeTheme()
    {
        if (preference == null)
        {
            var app = Application.Current!;
            app.ActualThemeVariantChanged += (_, _) =>
                ApplyPalette(app.ActualThemeVariant == ThemeVariant.Light);
            SetTheme(Preferences.Theme);
        }
        Preferences.Theme = preference!;
    }

    Button ThemeButton()
    {
        void Change(string value)
        {
            SetTheme(value);
            if (Application.Current!.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime life)
                foreach (var shell in life.Windows.OfType<Shell>())
                    shell.Preferences.Theme = value;
            Preferences.Theme = value;
            Preferences.Save();
        }
        var button = new Button();
        void Update()
        {
            bool light = ActualThemeVariant == ThemeVariant.Light;
            Glyph.Set(
                button,
                light ? "\uF186" : "\uF185",
                light ? UiText.Shell_SwitchToDarkTheme : UiText.Shell_SwitchToLightTheme
            );
        }
        ActualThemeVariantChanged += (_, _) => Update();
        Update();
        button.Click += (_, _) => Change(ActualThemeVariant == ThemeVariant.Light ? "Dark" : "Light");
        var system = new MenuItem
        {
            Header = OperatingSystem.IsWindows()
                ? UiText.Shell_FollowWindowsTheme
                : UiText.Shell_UseDefaultTheme,
        };
        system.Click += (_, _) => Change("System");
        button.ContextMenu = new ContextMenu { ItemsSource = new[] { system } };
        return button;
    }
}
