namespace CrossroadsGameLauncher.Models;

public sealed class AppPreferences
{
    public bool HasDismissedWelcomeHeader { get; set; }
    public string RyujinxExecutablePath { get; set; } = "";
}
