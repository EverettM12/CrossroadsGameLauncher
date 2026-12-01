namespace CrossroadsGameLauncher.Models;

public sealed class AppPreferences
{
    public string RyujinxExecutablePath { get; set; } = "";
    public List<string> ScanFolders { get; set; } = [];
    public List<string> IgnoredGamePaths { get; set; } = [];
    public bool IncludeLuaToolsGames { get; set; }

    public string LuaToolsDirectory { get; set; } = DefaultLuaToolsDirectory;

    public static string DefaultLuaToolsDirectory =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            "Steam",
            "config",
            "stplug-in");
}
