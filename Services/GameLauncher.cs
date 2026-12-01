using System.Diagnostics;
using CrossroadsGameLauncher.Models;
using Windows.System;

namespace CrossroadsGameLauncher.Services;

public static class GameLauncher
{
    public static async Task LaunchAsync(GameEntry game)
    {
        if (game.Platform.Equals("Steam", StringComparison.OrdinalIgnoreCase))
        {
            if (!long.TryParse(game.AppId, out _))
            {
                throw new InvalidOperationException("This Steam entry is missing a valid App ID. Edit or re-scan the game.");
            }

            bool launched = await Launcher.LaunchUriAsync(new Uri("steam://rungameid/" + game.AppId));

            if (!launched)
            {
                throw new InvalidOperationException("Windows could not open the Steam link. Check that Steam is installed.");
            }

            return;
        }

        if (game.Platform.Equals("Epic", StringComparison.OrdinalIgnoreCase))
        {
            string appIdentifier;

            if (!string.IsNullOrWhiteSpace(game.LaunchNamespace)
                && !string.IsNullOrWhiteSpace(game.CatalogItemId)
                && !string.IsNullOrWhiteSpace(game.AppId))
            {
                appIdentifier = game.LaunchNamespace + ":" + game.CatalogItemId + ":" + game.AppId;
            }
            else if (!string.IsNullOrWhiteSpace(game.InstallLocation))
            {
                appIdentifier = game.InstallLocation.Replace('\\', '/');
            }
            else
            {
                throw new InvalidOperationException("This Epic entry is missing its launch information. Re-scan your installed games.");
            }

            string escapedIdentifier = Uri.EscapeDataString(appIdentifier);
            Uri launchUri = new("com.epicgames.launcher://apps/" + escapedIdentifier + "?action=launch&silent=true");
            bool launched = await Launcher.LaunchUriAsync(launchUri);

            if (!launched)
            {
                throw new InvalidOperationException("Windows could not open the Epic Games link. Check that Epic Games Launcher is installed.");
            }

            return;
        }

        if (game.Platform.Equals("Ryujinx", StringComparison.OrdinalIgnoreCase))
        {
            LaunchRyujinxGame(game);
            return;
        }

        if (string.IsNullOrWhiteSpace(game.ExecutablePath) || !File.Exists(game.ExecutablePath))
        {
            throw new FileNotFoundException("The executable could not be found. Edit this game and choose its current .exe file.");
        }

        string workingDirectory = Path.GetDirectoryName(game.ExecutablePath)
                                  ?? Environment.CurrentDirectory;

        Process? process = Process.Start(new ProcessStartInfo
        {
            FileName = game.ExecutablePath,
            WorkingDirectory = workingDirectory,
            UseShellExecute = true
        });

        if (process is null)
        {
            throw new InvalidOperationException("Windows did not start the selected executable.");
        }
    }

    private static void LaunchRyujinxGame(GameEntry game)
    {
        if (string.IsNullOrWhiteSpace(game.ExecutablePath)
            || !string.Equals(Path.GetExtension(game.ExecutablePath), ".xci", StringComparison.OrdinalIgnoreCase)
            || !File.Exists(game.ExecutablePath))
        {
            throw new FileNotFoundException("The XCI game file could not be found. Edit this game and select its current .xci file.");
        }

        if (string.IsNullOrWhiteSpace(game.LauncherPath)
            || !string.Equals(Path.GetExtension(game.LauncherPath), ".exe", StringComparison.OrdinalIgnoreCase)
            || !File.Exists(game.LauncherPath))
        {
            throw new FileNotFoundException("Set a valid Ryujinx.exe path in the game editor or the Crossroads menu.");
        }

        string workingDirectory = Path.GetDirectoryName(game.LauncherPath)
                                  ?? Environment.CurrentDirectory;

        ProcessStartInfo startInfo = new()
        {
            FileName = game.LauncherPath,
            WorkingDirectory = workingDirectory,
            UseShellExecute = false
        };

        // ArgumentList handles spaces and quotation marks in both file paths.
        startInfo.ArgumentList.Add(game.ExecutablePath);
        startInfo.ArgumentList.Add("--fullscreen");

        Process? process = Process.Start(startInfo);

        if (process is null)
        {
            throw new InvalidOperationException("Windows did not start Ryujinx.");
        }
    }
}
