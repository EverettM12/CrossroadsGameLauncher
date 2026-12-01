using System.Diagnostics;
using CrossroadsGameLauncher.Models;
using Windows.System;

namespace CrossroadsGameLauncher.Services;

public static class GameLauncher
{
    public static async Task LaunchAsync(GameEntry game)
    {
        if (game.UseCommandShell)
        {
            LaunchCommandGame(game);
            return;
        }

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
            Arguments = game.LaunchArguments ?? "",
            WorkingDirectory = workingDirectory,
            UseShellExecute = true
        });

        if (process is null)
        {
            throw new InvalidOperationException("Windows did not start the selected executable.");
        }
    }

    private static void LaunchCommandGame(GameEntry game)
    {
        if (string.IsNullOrWhiteSpace(game.LaunchArguments))
        {
            throw new InvalidOperationException("Enter a command in Launch arguments before launching this game.");
        }

        string commandProcessor = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.System),
            "cmd.exe");

        if (!File.Exists(commandProcessor))
        {
            throw new FileNotFoundException("Windows Command Prompt (cmd.exe) could not be found.");
        }

        Process? process = Process.Start(new ProcessStartInfo
        {
            FileName = commandProcessor,
            Arguments = game.LaunchArguments,
            WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.System),
            UseShellExecute = false,
            CreateNoWindow = true
        });

        if (process is null)
        {
            throw new InvalidOperationException("Windows did not start the custom command.");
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

        startInfo.ArgumentList.Add(game.ExecutablePath);
        startInfo.ArgumentList.Add("--fullscreen");

        if (!string.IsNullOrWhiteSpace(game.LaunchArguments))
        {
            // Supplementary user arguments are parsed as one Windows command-line tail.
            startInfo.Arguments += " " + game.LaunchArguments;
        }

        Process? process = Process.Start(startInfo);

        if (process is null)
        {
            throw new InvalidOperationException("Windows did not start Ryujinx.");
        }
    }
}
