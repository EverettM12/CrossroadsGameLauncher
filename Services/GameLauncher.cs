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

            bool launched = await Launcher.LaunchUriAsync(new Uri($"steam://rungameid/{game.AppId}"));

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
                appIdentifier = $"{game.LaunchNamespace}:{game.CatalogItemId}:{game.AppId}";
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
            Uri launchUri = new($"com.epicgames.launcher://apps/{escapedIdentifier}?action=launch&silent=true");
            bool launched = await Launcher.LaunchUriAsync(launchUri);

            if (!launched)
            {
                throw new InvalidOperationException("Windows could not open the Epic Games link. Check that Epic Games Launcher is installed.");
            }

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
}
