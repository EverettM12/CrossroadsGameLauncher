using System.Diagnostics;
using CrossroadsGameLauncher.Models;
using Windows.System;

namespace CrossroadsGameLauncher.Services;

public static class GameLauncher
{
    private static readonly object LaunchStateLock = new();
    private static readonly HashSet<string> LaunchesInProgress = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, Process> RunningProcesses = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, DateTime> LastLaunchAttemptsUtc = new(StringComparer.Ordinal);
    private static readonly TimeSpan RepeatLaunchGuard = TimeSpan.FromSeconds(3);

    public static async Task<bool> LaunchAsync(GameEntry game)
    {
        string gameKey = string.IsNullOrWhiteSpace(game.Id) ? game.Title : game.Id;

        if (!TryBeginLaunch(gameKey))
        {
            return false;
        }

        Process? launchedProcess = null;
        bool launchSucceeded = false;

        try
        {
            launchedProcess = await LaunchCoreAsync(game);
            launchSucceeded = true;
            return true;
        }
        finally
        {
            lock (LaunchStateLock)
            {
                if (launchedProcess is not null)
                {
                    RunningProcesses[gameKey] = launchedProcess;
                }

                LaunchesInProgress.Remove(gameKey);

                if (!launchSucceeded)
                {
                    LastLaunchAttemptsUtc.Remove(gameKey);
                }
            }
        }
    }

    private static bool TryBeginLaunch(string gameKey)
    {
        lock (LaunchStateLock)
        {
            if (LaunchesInProgress.Contains(gameKey))
            {
                return false;
            }

            if (RunningProcesses.TryGetValue(gameKey, out Process? runningProcess))
            {
                bool hasExited;

                try
                {
                    hasExited = runningProcess.HasExited;
                }
                catch
                {
                    // Treat an unreadable process state as active to avoid launching a duplicate.
                    return false;
                }

                if (!hasExited)
                {
                    return false;
                }

                runningProcess.Dispose();
                RunningProcesses.Remove(gameKey);
            }

            DateTime now = DateTime.UtcNow;

            if (LastLaunchAttemptsUtc.TryGetValue(gameKey, out DateTime lastAttempt)
                && now - lastAttempt < RepeatLaunchGuard)
            {
                return false;
            }

            LastLaunchAttemptsUtc[gameKey] = now;
            LaunchesInProgress.Add(gameKey);
            return true;
        }
    }

    private static async Task<Process?> LaunchCoreAsync(GameEntry game)
    {
        if (game.UseCommandShell)
        {
            return LaunchCommandGame(game);
        }

        if (game.Platform.Equals("Steam", StringComparison.OrdinalIgnoreCase)
            || game.Platform.Equals("LuaTools", StringComparison.OrdinalIgnoreCase))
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

            return null;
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

            return null;
        }

        if (game.Platform.Equals("Xbox", StringComparison.OrdinalIgnoreCase))
        {
            return LaunchXboxGame(game);
        }

        if (game.Platform.Equals("Ryujinx", StringComparison.OrdinalIgnoreCase))
        {
            return LaunchRyujinxGame(game);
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

        return process;
    }

    private static Process LaunchCommandGame(GameEntry game)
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

        return process;
    }

    private static Process LaunchXboxGame(GameEntry game)
    {
        if (string.IsNullOrWhiteSpace(game.ApplicationUserModelId))
        {
            throw new InvalidOperationException("This Xbox entry is missing its registered app identity. Re-scan your installed games.");
        }

        string explorerPath = Path.Combine(Environment.SystemDirectory, "explorer.exe");

        if (!File.Exists(explorerPath))
        {
            throw new FileNotFoundException("Windows Explorer could not be found.");
        }

        Process? process = Process.Start(new ProcessStartInfo
        {
            FileName = explorerPath,
            Arguments = "\"shell:AppsFolder\\" + game.ApplicationUserModelId + "\"",
            UseShellExecute = true
        });

        if (process is null)
        {
            throw new InvalidOperationException("Windows could not open the Xbox game.");
        }

        return process;
    }

    private static Process LaunchRyujinxGame(GameEntry game)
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

        string arguments = "\"" + game.ExecutablePath + "\" --fullscreen";

        if (!string.IsNullOrWhiteSpace(game.LaunchArguments))
        {
            arguments += " " + game.LaunchArguments;
        }

        ProcessStartInfo startInfo = new()
        {
            FileName = game.LauncherPath,
            Arguments = arguments,
            WorkingDirectory = workingDirectory,
            UseShellExecute = false
        };

        Process? process = Process.Start(startInfo);

        if (process is null)
        {
            throw new InvalidOperationException("Windows did not start Ryujinx.");
        }

        return process;
    }
}
