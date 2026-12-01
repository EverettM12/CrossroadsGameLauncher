namespace CrossroadsGameLauncher.Models;

public sealed class AppPreferences
{
    public string RyujinxExecutablePath { get; set; } = "";
    public List<string> ScanFolders { get; set; } = [];
    public List<string> IgnoredGamePaths { get; set; } = [];
}
