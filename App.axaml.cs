using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Godbert.Desktop;
using Godbert.Diagnostics;

namespace Godbert;

public sealed partial class App : Application
{
    [STAThread]
    static int Main(string[] args)
    {
        SQLitePCL.Batteries_V2.Init();
        return AppBuilder
            .Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .StartWithClassicDesktopLifetime(args);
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
                    try
                    {
                        await Checks.Run(root, output);
                        life.Shutdown(0);
                    }
                    catch (Exception e)
                    {
                        File.AppendAllText(output, e.ToString());
                        life.Shutdown(1);
                    }
                });
            }
            else
                life.MainWindow = new Shell(args.FirstOrDefault());
        }
        base.OnFrameworkInitializationCompleted();
    }
}
