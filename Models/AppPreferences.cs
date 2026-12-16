namespace CrossroadsGameLauncher.Models;

public sealed class AppPreferences
{
    public string RyujinxExecutablePath { get; set; } = "";
    public List<string> ScanFolders { get; set; } = [];
    public List<string> IgnoredGamePaths { get; set; } = [];
    public List<GameEntry> IgnoredGames { get; set; } = [];
    public bool IncludeLuaToolsGames { get; set; }
    public string GameSortMode { get; set; } = "LatestAdditions";
    public List<string> CustomGameOrder { get; set; } = [];
    public bool ShowWelcomeOnNextLaunch { get; set; }

    public string LuaToolsDirectory { get; set; } = DefaultLuaToolsDirectory;
    public string SteamId64 { get; set; } = "";

    public static string DefaultLuaToolsDirectory =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            "Steam",
            "config",
            "stplug-in");
}
