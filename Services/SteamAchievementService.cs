using System.Net.Http;
using System.Text.Json;
using CrossroadsGameLauncher.Models;

namespace CrossroadsGameLauncher.Services;

public static class SteamAchievementService
{
    private static readonly HttpClient Client = new()
    {
        Timeout = TimeSpan.FromSeconds(15)
    };

    public static async Task<SteamGameAchievements> GetGameAchievementsAsync(
        string appId,
        string steamId64,
        string apiKey)
    {
        if (!uint.TryParse(appId, out uint parsedAppId))
        {
            return new SteamGameAchievements { Status = "This Steam entry does not have a valid AppID." };
        }

        if (steamId64.Length != 17 || !steamId64.All(char.IsDigit))
        {
            throw new InvalidOperationException("The SteamID64 must contain 17 digits.");
        }

        string schemaUrl = "https://api.steampowered.com/ISteamUserStats/GetSchemaForGame/v2/"
                           + "?key=" + Uri.EscapeDataString(apiKey)
                           + "&appid=" + parsedAppId
                           + "&l=english";
        string playerUrl = "https://api.steampowered.com/ISteamUserStats/GetPlayerAchievements/v1/"
                           + "?key=" + Uri.EscapeDataString(apiKey)
                           + "&steamid=" + steamId64
                           + "&appid=" + parsedAppId
                           + "&l=english";

        using JsonDocument schema = JsonDocument.Parse(await Client.GetStringAsync(schemaUrl));
        using JsonDocument player = JsonDocument.Parse(await Client.GetStringAsync(playerUrl));

        if (!schema.RootElement.TryGetProperty("game", out JsonElement gameInfo)
            || !gameInfo.TryGetProperty("availableGameStats", out JsonElement gameStats)
            || !gameStats.TryGetProperty("achievements", out JsonElement definitions)
            || definitions.ValueKind != JsonValueKind.Array)
        {
            return new SteamGameAchievements { Status = "No achievement data is published for this game." };
        }

        JsonElement playerStats = player.RootElement.GetProperty("playerstats");
        if (playerStats.TryGetProperty("success", out JsonElement success)
            && success.ValueKind == JsonValueKind.False)
        {
            string message = playerStats.TryGetProperty("error", out JsonElement error)
                ? error.GetString() ?? "Steam could not return achievement progress."
                : "Steam could not return achievement progress.";
            throw new InvalidOperationException(message);
        }

        Dictionary<string, bool> unlockedByApiName = new(StringComparer.OrdinalIgnoreCase);
        if (playerStats.TryGetProperty("achievements", out JsonElement playerAchievements)
            && playerAchievements.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement achievement in playerAchievements.EnumerateArray())
            {
                string? apiName = achievement.TryGetProperty("apiname", out JsonElement name)
                    ? name.GetString()
                    : null;
                bool isUnlocked = achievement.TryGetProperty("achieved", out JsonElement achieved)
                                  && achieved.ValueKind == JsonValueKind.Number
                                  && achieved.GetInt32() == 1;

                if (!string.IsNullOrWhiteSpace(apiName))
                {
                    unlockedByApiName[apiName] = isUnlocked;
                }
            }
        }

        SteamGameAchievements result = new();
        foreach (JsonElement definition in definitions.EnumerateArray())
        {
            string apiName = definition.TryGetProperty("name", out JsonElement name)
                ? name.GetString() ?? ""
                : "";
            if (string.IsNullOrWhiteSpace(apiName))
            {
                continue;
            }

            string displayName = definition.TryGetProperty("displayName", out JsonElement display)
                ? display.GetString() ?? apiName
                : apiName;
            string description = definition.TryGetProperty("description", out JsonElement desc)
                ? desc.GetString() ?? ""
                : "";
            bool isUnlocked = unlockedByApiName.TryGetValue(apiName, out bool achieved) && achieved;

            result.Achievements.Add(new SteamAchievement
            {
                Name = displayName,
                Description = description,
                IsUnlocked = isUnlocked
            });
        }

        result.Status = result.TotalCount == 0
            ? "No achievement data is published for this game."
            : result.UnlockedCount + " of " + result.TotalCount + " unlocked";

        return result;
    }
}
