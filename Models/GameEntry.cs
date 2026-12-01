namespace CrossroadsGameLauncher.Models;

public sealed class GameEntry
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Title { get; set; } = "";
    public string ExecutablePath { get; set; } = "";
    public string Platform { get; set; } = "Manual";

    // Steam uses AppId. Epic uses AppId (artifact name) together with its namespace and catalog ID.
    public string? AppId { get; set; }
    public string? LaunchNamespace { get; set; }
    public string? CatalogItemId { get; set; }
    public string? InstallLocation { get; set; }
}
