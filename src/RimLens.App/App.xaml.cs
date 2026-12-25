using System.Windows;
using RimLens.App.Services;
using RimLens.App.Views;

namespace RimLens.App;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var settings = AppSettingsStore.Load();

        Window startWindow = settings.StartupMode?.ToLowerInvariant() switch
        {
            "simple" => new SimpleModeWindow(),
            "pro" => new MainWindow(),
            _ => new LauncherWindow()
        };

        MainWindow = startWindow;
        startWindow.Show();
    }
}
