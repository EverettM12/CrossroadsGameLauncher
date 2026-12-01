using System.Text.Json;
using CrossroadsGameLauncher.Models;

namespace CrossroadsGameLauncher.Services;

public static class AppPreferencesStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private static string PreferencesDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Crossroads");

    private static string PreferencesPath => Path.Combine(PreferencesDirectory, "settings.json");

    public static async Task<AppPreferences> LoadAsync()
    {
        if (!File.Exists(PreferencesPath))
        {
            return new AppPreferences();
        }

        await using FileStream stream = File.OpenRead(PreferencesPath);
        return await JsonSerializer.DeserializeAsync<AppPreferences>(stream, JsonOptions)
               ?? new AppPreferences();
    }

    public static async Task SaveAsync(AppPreferences preferences)
    {
        Directory.CreateDirectory(PreferencesDirectory);

        string temporaryPath = PreferencesPath + ".tmp";
        string json = JsonSerializer.Serialize(preferences, JsonOptions);

        await File.WriteAllTextAsync(temporaryPath, json);
        File.Move(temporaryPath, PreferencesPath, true);
    }
}
