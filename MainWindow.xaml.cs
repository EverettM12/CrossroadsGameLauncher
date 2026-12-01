using System.Runtime.InteropServices;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using WinRT.Interop;

namespace CrossroadsGameLauncher;

public sealed partial class MainWindow : Window
{
    private const int SwMinimize = 6;
    private const int BaseDpi = 96;
    private const double InitialWidth = 1800;

    public IntPtr WindowHandle => WindowNative.GetWindowHandle(this);

    public MainWindow()
    {
        InitializeComponent();

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        AppWindow.SetIcon("Assets/AppIcon.ico");

        DisplayArea displayArea = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest);
        Windows.Graphics.RectInt32 workArea = displayArea.WorkArea;
        int width = Math.Min(
            (int)Math.Ceiling(InitialWidth * GetDpiForWindow(WindowHandle) / BaseDpi),
            workArea.Width);
        int height = Math.Min(AppWindow.Size.Height, workArea.Height);
        AppWindow.MoveAndResize(new Windows.Graphics.RectInt32(
            workArea.X + (workArea.Width - width) / 2,
            workArea.Y + (workArea.Height - height) / 2,
            width,
            height));

        RootFrame.Navigate(typeof(MainPage));
    }

    public void Minimize()
    {
        ShowWindow(WindowHandle, SwMinimize);
    }

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hWnd);
}
