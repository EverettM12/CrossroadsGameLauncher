namespace CrossroadsGameLauncher.Models;

public sealed class SteamAchievement
{
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public bool IsUnlocked { get; set; }
}

public sealed class SteamGameAchievements
{
    public List<SteamAchievement> Achievements { get; set; } = [];
    public int TotalCount => Achievements.Count;
    public int UnlockedCount => Achievements.Count(item => item.IsUnlocked);
    public string Status { get; set; } = "";
}
