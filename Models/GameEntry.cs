namespace CrossroadsGameLauncher.Models;

public sealed class GameEntry
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Title { get; set; } = "";
    public string ExecutablePath { get; set; } = "";
    public string Platform { get; set; } = "Manual";

    // Steam uses AppId. Epic uses AppId with its namespace and catalog ID.
    public string? AppId { get; set; }
    public string? LaunchNamespace { get; set; }
    public string? CatalogItemId { get; set; }
    public string? InstallLocation { get; set; }

    // For XCI entries, ExecutablePath is the XCI and LauncherPath is Ryujinx.exe.
    public string? LauncherPath { get; set; }

    // Artwork is copied into the local cache; Custom images are never auto-replaced.
    public string? ArtworkPath { get; set; }
    public string? ArtworkSource { get; set; }
}
