using Microsoft.UI.Xaml;

namespace RGVMonitor.App;

public partial class App : Application
{
    private Window? _window;

    public App()
    {
        RGVMonitor.Core.StartupTrace.Begin();
        InitializeComponent();
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        _window = new MainWindow();
        _window.Activate();
    }
}
