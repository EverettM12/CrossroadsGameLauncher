using Microsoft.UI.Xaml;

namespace CrossroadsGameLauncher;

public partial class App : Application
{
    private MainWindow? _window;

    internal static MainWindow? MainWindow { get; private set; }

    public App()
    {
        InitializeComponent();
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        _window = new MainWindow();
        MainWindow = _window;
        _window.Activate();
    }
}
