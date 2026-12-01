using System.Text.Json;
using CrossroadsGameLauncher.Models;

namespace CrossroadsGameLauncher.Services;

public static class GameLibraryStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private static string LibraryDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Crossroads");

    private static string LibraryPath => Path.Combine(LibraryDirectory, "games.json");

    public static async Task<List<GameEntry>> LoadAsync()
    {
        if (!File.Exists(LibraryPath))
        {
            return [];
        }

        await using FileStream stream = File.OpenRead(LibraryPath);
        return await JsonSerializer.DeserializeAsync<List<GameEntry>>(stream, JsonOptions) ?? [];
    }

    public static async Task SaveAsync(IEnumerable<GameEntry> games)
    {
        Directory.CreateDirectory(LibraryDirectory);

        string temporaryPath = LibraryPath + ".tmp";
        string json = JsonSerializer.Serialize(games, JsonOptions);

        await File.WriteAllTextAsync(temporaryPath, json);
        File.Move(temporaryPath, LibraryPath, true);
    }
}
