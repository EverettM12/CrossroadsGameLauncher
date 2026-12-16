using System.Text.Json.Serialization;

namespace CrossroadsGameLauncher.Models;

public sealed class GameEntry
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public DateTime? AddedAtUtc { get; set; }
    public string Title { get; set; } = "";
    public string Edition { get; set; } = "";
    public string ExecutablePath { get; set; } = "";
    public string Platform { get; set; } = "Manual";

    // Steam uses AppId. Epic uses AppId with its namespace and catalog ID.
    public string? AppId { get; set; }

    // Xbox PC games launch through their registered AppsFolder identity.
    public string? ApplicationUserModelId { get; set; }

    public string? LaunchNamespace { get; set; }
    public string? CatalogItemId { get; set; }
    public string? InstallLocation { get; set; }

    // XCI games are launched by Ryujinx.exe with the XCI as its argument.
    public string? LauncherPath { get; set; }

    // Command games use cmd.exe and the raw command arguments supplied by the user.
    public bool UseCommandShell { get; set; }
    public string LaunchArguments { get; set; } = "";

    public string? ArtworkPath { get; set; }
    public string? ArtworkSource { get; set; }

    [JsonIgnore]
    public string AchievementCompletionBadge { get; set; } = "";
}
