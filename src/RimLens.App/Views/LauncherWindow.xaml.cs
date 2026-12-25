using System.Windows;
using System.Windows.Input;

namespace RimLens.App.Views;

public partial class LauncherWindow : Window
{
    public LauncherWindow()
    {
        InitializeComponent();
    }

    private void OnEnterSimpleMode(object sender, MouseButtonEventArgs e)
    {
        var simple = new SimpleModeWindow();
        Application.Current.MainWindow = simple;
        simple.Show();
        Close();
    }

    private void OnEnterProMode(object sender, MouseButtonEventArgs e)
    {
        var pro = new MainWindow();
        Application.Current.MainWindow = pro;
        pro.Show();
        Close();
    }

    private void OnOpenGlobalSettings(object sender, RoutedEventArgs e)
    {
        var settings = Services.AppSettingsStore.Load();
        var dlg = new GlobalSettingsWindow(settings) { Owner = this };
        dlg.ShowDialog();
    }
}
