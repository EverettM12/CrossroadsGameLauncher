using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using CrossroadsGameLauncher.Models;

namespace CrossroadsGameLauncher.Services;

public static class GameDiscovery
{
    private static readonly Regex VdfPairRegex = new(
        @"""(?<key>[^""]+)""\s*""(?<value>[^""]*)""",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly HttpClient SteamStoreClient = new()
    {
        Timeout = TimeSpan.FromSeconds(15)
    };

    private static readonly SemaphoreSlim SteamStoreLookupThrottle = new(4, 4);

    public static async Task<List<GameEntry>> DiscoverInstalledGamesAsync(
        bool includeLuaTools = false,
        string? luaToolsDirectory = null)
    {
        List<GameEntry> games = await Task.Run(() =>
        {
            List<GameEntry> discovered = [];
            DiscoverSteamGames(discovered);
            DiscoverEpicGames(discovered);
            return discovered;
        });

        if (includeLuaTools)
        {
            games.AddRange(await DiscoverLuaToolsGamesAsync(luaToolsDirectory));
        }

        return games;
    }

    public static async Task<List<GameEntry>> DiscoverAllGamesAsync(
        IEnumerable<string> savedFolders,
        bool includeLuaTools = false,
        string? luaToolsDirectory = null)
    {
        List<GameEntry> games = await DiscoverInstalledGamesAsync(includeLuaTools, luaToolsDirectory);

        foreach (string folder in savedFolders.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!Directory.Exists(folder))
            {
                continue;
            }

            try
            {
                List<GameEntry> folderGames = await Task.Run(() => DiscoverFolder(folder));
                games.AddRange(folderGames);
            }
            catch
            {
                // A missing or inaccessible saved folder should not stop other sources.
            }
        }

        return games;
    }

    public static List<GameEntry> DiscoverFolder(string folderPath)
    {
        List<GameEntry> games = [];
        Queue<string> folders = new();
        HashSet<string> visitedFolders = new(StringComparer.OrdinalIgnoreCase);
        HashSet<string> visitedFiles = new(StringComparer.OrdinalIgnoreCase);

        if (!Directory.Exists(folderPath))
        {
            throw new DirectoryNotFoundException("The selected folder could not be found.");
        }

        folders.Enqueue(Path.GetFullPath(folderPath));

        while (folders.Count > 0)
        {
            string currentFolder = folders.Dequeue();

            if (!visitedFolders.Add(currentFolder))
            {
                continue;
            }

            try
            {
                foreach (string subfolder in Directory.EnumerateDirectories(currentFolder))
                {
                    try
                    {
                        if ((File.GetAttributes(subfolder) & FileAttributes.ReparsePoint) == 0)
                        {
                            folders.Enqueue(subfolder);
                        }
                    }
                    catch
                    {
                        // Skip inaccessible folders and directory links.
                    }
                }
            }
            catch
            {
                // Continue with any other folders already queued.
            }

            try
            {
                foreach (string filePath in Directory.EnumerateFiles(currentFolder))
                {
                    string extension = Path.GetExtension(filePath);

                    if (!extension.Equals(".exe", StringComparison.OrdinalIgnoreCase)
                        && !extension.Equals(".xci", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    if (!visitedFiles.Add(filePath))
                    {
                        continue;
                    }

                    string fileName = Path.GetFileName(filePath);

                    if (extension.Equals(".exe", StringComparison.OrdinalIgnoreCase))
                    {
                        if (fileName.Equals("Ryujinx.exe", StringComparison.OrdinalIgnoreCase)
                            || fileName.StartsWith("unins", StringComparison.OrdinalIgnoreCase)
                            || fileName.Contains("vcredist", StringComparison.OrdinalIgnoreCase)
                            || fileName.Contains("crashreporter", StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }

                        games.Add(new GameEntry
                        {
                            Title = Path.GetFileNameWithoutExtension(filePath),
                            ExecutablePath = filePath,
                            Platform = "Folder",
                            InstallLocation = currentFolder
                        });
                    }
                    else
                    {
                        games.Add(new GameEntry
                        {
                            Title = GameTitleFormatter.CleanXciTitle(filePath),
                            ExecutablePath = filePath,
                            Platform = "Ryujinx",
                            InstallLocation = currentFolder
                        });
                    }
                }
            }
            catch
            {
                // Continue scanning the other queued folders.
            }
        }

        return games;
    }

    public static async Task<List<GameEntry>> DiscoverLuaToolsGamesAsync(string? luaToolsDirectory = null)
    {
        List<GameEntry> games = [];

        string folderPath = string.IsNullOrWhiteSpace(luaToolsDirectory)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                "Steam",
                "config",
                "stplug-in")
            : luaToolsDirectory.Trim();

        try
        {
            folderPath = Path.GetFullPath(folderPath);
        }
        catch
        {
            return games;
        }

        if (!Directory.Exists(folderPath))
        {
            return games;
        }

        string[] luaFiles;

        try
        {
            luaFiles = Directory.EnumerateFiles(
                folderPath,
                "*.lua",
                SearchOption.TopDirectoryOnly).ToArray();
        }
        catch
        {
            return games;
        }

        HashSet<string> importedAppIds = new(StringComparer.OrdinalIgnoreCase);

        foreach (string filePath in luaFiles)
        {
            string fileName = Path.GetFileNameWithoutExtension(filePath);
            string appId = fileName.EndsWith("_public", StringComparison.OrdinalIgnoreCase)
                ? fileName[..^7]
                : fileName;

            if (!uint.TryParse(appId, out _)
                || !importedAppIds.Add(appId))
            {
                continue;
            }

            games.Add(new GameEntry
            {
                // Use the file name temporarily if Steam has no store listing for this AppID.
                Title = fileName,
                Edition = "",
                ExecutablePath = "",
                Platform = "LuaTools",
                AppId = appId,
                InstallLocation = folderPath
            });
        }

        Task[] nameLookups = games.Select(async game =>
        {
            string? storeName = await GetSteamStoreGameNameAsync(game.AppId!);

            if (!string.IsNullOrWhiteSpace(storeName))
            {
                game.Title = storeName;
            }
        }).ToArray();

        await Task.WhenAll(nameLookups);
        return games;
    }

    private static async Task<string?> GetSteamStoreGameNameAsync(string appId)
    {
        await SteamStoreLookupThrottle.WaitAsync();

        try
        {
            string requestUrl = "https://store.steampowered.com/api/appdetails?appids="
                                + Uri.EscapeDataString(appId)
                                + "&filters=basic";

            using HttpRequestMessage request = new(HttpMethod.Get, requestUrl);
            request.Headers.UserAgent.ParseAdd("TheCrossroadsLauncher/1.0");

            using HttpResponseMessage response = await SteamStoreClient.SendAsync(request);

            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            await using Stream responseStream = await response.Content.ReadAsStreamAsync();
            using JsonDocument document = await JsonDocument.ParseAsync(responseStream);

            if (!document.RootElement.TryGetProperty(appId, out JsonElement appResult)
                || !appResult.TryGetProperty("success", out JsonElement success)
                || success.ValueKind != JsonValueKind.True
                || !appResult.TryGetProperty("data", out JsonElement data)
                || !data.TryGetProperty("name", out JsonElement name)
                || name.ValueKind != JsonValueKind.String)
            {
                return null;
            }

            return name.GetString();
        }
        catch (HttpRequestException)
        {
            return null;
        }
        catch (JsonException)
        {
            return null;
        }
        catch (TaskCanceledException)
        {
            return null;
        }
        finally
        {
            SteamStoreLookupThrottle.Release();
        }
    }

    private static void DiscoverSteamGames(List<GameEntry> games)
    {
        HashSet<string> steamRoots = new(StringComparer.OrdinalIgnoreCase);

        AddRegistrySteamRoot(steamRoots, @"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath");
        AddRegistrySteamRoot(steamRoots, @"HKEY_CURRENT_USER\Software\Valve\Steam", "InstallPath");
        AddRegistrySteamRoot(steamRoots, @"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath");
        AddRegistrySteamRoot(steamRoots, @"HKEY_LOCAL_MACHINE\SOFTWARE\Valve\Steam", "InstallPath");
        AddSteamRoot(steamRoots, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Steam"));
        AddSteamRoot(steamRoots, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Steam"));

        HashSet<string> libraries = new(StringComparer.OrdinalIgnoreCase);

        foreach (string root in steamRoots)
        {
            libraries.Add(root);

            string libraryFile = Path.Combine(root, "steamapps", "libraryfolders.vdf");

            if (!File.Exists(libraryFile))
            {
                continue;
            }

            try
            {
                string content = File.ReadAllText(libraryFile);

                foreach (Match match in VdfPairRegex.Matches(content))
                {
                    if (string.Equals(match.Groups["key"].Value, "path", StringComparison.OrdinalIgnoreCase))
                    {
                        AddSteamRoot(libraries, UnescapeVdf(match.Groups["value"].Value));
                    }
                }

                foreach (Match match in Regex.Matches(
                    content,
                    @"""(?<index>\d+)""\s*""(?<path>[A-Za-z]:[^""]+)""",
                    RegexOptions.IgnoreCase))
                {
                    AddSteamRoot(libraries, UnescapeVdf(match.Groups["path"].Value));
                }
            }
            catch
            {
                // Continue with the other Steam libraries.
            }
        }

        HashSet<string> importedAppIds = new(StringComparer.OrdinalIgnoreCase);

        foreach (string library in libraries)
        {
            string steamAppsDirectory = Path.Combine(library, "steamapps");

            if (!Directory.Exists(steamAppsDirectory))
            {
                continue;
            }

            IEnumerable<string> manifests;

            try
            {
                manifests = Directory.EnumerateFiles(steamAppsDirectory, "appmanifest_*.acf", SearchOption.TopDirectoryOnly).ToArray();
            }
            catch
            {
                continue;
            }

            foreach (string manifestPath in manifests)
            {
                try
                {
                    string content = File.ReadAllText(manifestPath);
                    string? appId = ReadVdfValue(content, "appid");
                    string? title = ReadVdfValue(content, "name");
                    string? installDirectory = ReadVdfValue(content, "installdir");
                    string? stateFlags = ReadVdfValue(content, "StateFlags");

                    if (string.IsNullOrWhiteSpace(appId)
                        || string.IsNullOrWhiteSpace(title)
                        || string.IsNullOrWhiteSpace(installDirectory))
                    {
                        continue;
                    }

                    if (int.TryParse(stateFlags, out int flags) && (flags & 4) == 0)
                    {
                        continue;
                    }

                    if (title.Contains("Steamworks Common Redistributables", StringComparison.OrdinalIgnoreCase)
                        || title.Contains("Steam Linux Runtime", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    string installPath = Path.Combine(steamAppsDirectory, "common", installDirectory);

                    if (!Directory.Exists(installPath) || !importedAppIds.Add(appId))
                    {
                        continue;
                    }

                    games.Add(new GameEntry
                    {
                        Title = title,
                        Platform = "Steam",
                        AppId = appId,
                        InstallLocation = installPath,
                        ExecutablePath = FindTopLevelExecutable(installPath)
                    });
                }
                catch
                {
                    // Ignore corrupt or inaccessible manifests.
                }
            }
        }
    }

    private static void DiscoverEpicGames(List<GameEntry> games)
    {
        string manifestDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "Epic",
            "EpicGamesLauncher",
            "Data",
            "Manifests");

        if (!Directory.Exists(manifestDirectory))
        {
            return;
        }

        IEnumerable<string> manifests;

        try
        {
            manifests = Directory.EnumerateFiles(manifestDirectory, "*.item", SearchOption.TopDirectoryOnly).ToArray();
        }
        catch
        {
            return;
        }

        HashSet<string> importedApps = new(StringComparer.OrdinalIgnoreCase);

        foreach (string manifestPath in manifests)
        {
            try
            {
                using JsonDocument document = JsonDocument.Parse(File.ReadAllText(manifestPath));
                JsonElement root = document.RootElement;

                if (GetBoolean(root, "bIsIncompleteInstall") == true
                    || GetBoolean(root, "bIsApplication") == false
                    || !string.IsNullOrWhiteSpace(GetString(root, "MainGameAppName")))
                {
                    continue;
                }

                string? title = GetString(root, "DisplayName");
                string? appName = GetString(root, "AppName");
                string? installLocation = GetString(root, "InstallLocation");

                if (string.IsNullOrWhiteSpace(title)
                    || string.IsNullOrWhiteSpace(appName)
                    || string.IsNullOrWhiteSpace(installLocation)
                    || !Directory.Exists(installLocation)
                    || !importedApps.Add(appName))
                {
                    continue;
                }

                string? launchExecutable = GetString(root, "LaunchExecutable");
                string executablePath = "";

                if (!string.IsNullOrWhiteSpace(launchExecutable))
                {
                    string candidatePath = Path.IsPathRooted(launchExecutable)
                        ? launchExecutable
                        : Path.Combine(installLocation, launchExecutable.Replace('/', Path.DirectorySeparatorChar));

                    if (File.Exists(candidatePath))
                    {
                        executablePath = candidatePath;
                    }
                }

                games.Add(new GameEntry
                {
                    Title = title,
                    Platform = "Epic",
                    AppId = appName,
                    LaunchNamespace = GetString(root, "CatalogNamespace"),
                    CatalogItemId = GetString(root, "CatalogItemId"),
                    InstallLocation = installLocation,
                    ExecutablePath = executablePath
                });
            }
            catch
            {
                // Ignore corrupt or inaccessible manifests.
            }
        }
    }

    private static void AddRegistrySteamRoot(HashSet<string> roots, string registryPath, string valueName)
    {
        try
        {
            AddSteamRoot(roots, Registry.GetValue(registryPath, valueName, null) as string);
        }
        catch
        {
            // Registry access can be restricted.
        }
    }

    private static void AddSteamRoot(HashSet<string> roots, string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        try
        {
            string fullPath = Path.GetFullPath(path.Trim().Trim('"'));

            if (Directory.Exists(fullPath))
            {
                roots.Add(fullPath);
            }
        }
        catch
        {
            // Ignore invalid registry paths.
        }
    }

    private static string? ReadVdfValue(string content, string key)
    {
        foreach (Match match in VdfPairRegex.Matches(content))
        {
            if (string.Equals(match.Groups["key"].Value, key, StringComparison.OrdinalIgnoreCase))
            {
                return UnescapeVdf(match.Groups["value"].Value);
            }
        }

        return null;
    }

    private static string UnescapeVdf(string value)
    {
        return value.Replace("\\\\", "\\").Replace("\\\"", "\"");
    }

    private static string FindTopLevelExecutable(string installPath)
    {
        try
        {
            return Directory.EnumerateFiles(installPath, "*.exe", SearchOption.TopDirectoryOnly)
                .OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault() ?? "";
        }
        catch
        {
            return "";
        }
    }

    private static string? GetString(JsonElement element, string propertyName)
    {
        return element.TryGetProperty(propertyName, out JsonElement value)
               && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
    }

    private static bool? GetBoolean(JsonElement element, string propertyName)
    {
        if (!element.TryGetProperty(propertyName, out JsonElement value))
        {
            return null;
        }

        return value.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => null
        };
    }
}
