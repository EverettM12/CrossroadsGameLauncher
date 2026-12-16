using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Imaging;
using CrossroadsGameLauncher.Models;
using CrossroadsGameLauncher.Services;
using Windows.Storage;
using Windows.Storage.FileProperties;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace CrossroadsGameLauncher;

public sealed partial class MainPage : Page
{
    public ObservableCollection<GameEntry> Games { get; } = [];
    public ObservableCollection<GameEntry> VisibleGames { get; } = [];
    public ObservableCollection<GameGroup> PlatformGroups { get; } = [];

    private AppPreferences _preferences = new();
    private bool _hasLoaded;

    public MainPage()
    {
        InitializeComponent();
        UpdateLibraryDisplay();
        Loaded += MainPage_Loaded;
    }

    private void HomeTabButton_Click(object sender, RoutedEventArgs e)
    {
        HomePagePanel.Visibility = Visibility.Visible;
    }

    private void SortModeButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || Resources["SortModeFlyout"] is not MenuFlyout sortFlyout)
        {
            return;
        }

        sortFlyout.ShowAt(button, new Windows.Foundation.Point(0, button.ActualHeight));
    }

    private async void MainPage_Loaded(object sender, RoutedEventArgs e)
    {
        if (_hasLoaded)
        {
            return;
        }

        _hasLoaded = true;

        try
        {
            _preferences = await AppPreferencesStore.LoadAsync();
            _preferences.ScanFolders ??= [];
            _preferences.IgnoredGamePaths ??= [];
            _preferences.IgnoredGames ??= [];
            _preferences.CustomGameOrder ??= [];
            UpdateRyujinxExecutableIndicator();

            if (_preferences.GameSortMode is not ("LatestAdditions" or "Alphabetical" or "MostPlayed" or "Custom" or "Platform"))
            {
                _preferences.GameSortMode = "LatestAdditions";
            }

            SortModeButton.Content = GetSortModeLabel(_preferences.GameSortMode);

            if (string.IsNullOrWhiteSpace(_preferences.LuaToolsDirectory))
            {
                _preferences.LuaToolsDirectory = AppPreferences.DefaultLuaToolsDirectory;
            }

            List<GameEntry> savedGames = await GameLibraryStore.LoadAsync();
            bool titleChanged = false;
            bool ignoredGameRemoved = false;

            foreach (GameEntry game in savedGames)
            {
                if (game.AddedAtUtc is null)
                {
                    game.AddedAtUtc = DateTime.UtcNow;
                    titleChanged = true;
                }

                if (IsGameIgnored(game))
                {
                    ignoredGameRemoved = true;
                    continue;
                }

                if (game.Platform.Equals("Ryujinx", StringComparison.OrdinalIgnoreCase)
                    && game.ExecutablePath.EndsWith(".xci", StringComparison.OrdinalIgnoreCase))
                {
                    string fileTitle = Path.GetFileNameWithoutExtension(game.ExecutablePath);

                    if (string.Equals(game.Title, fileTitle, StringComparison.OrdinalIgnoreCase))
                    {
                        string cleanedTitle = GameTitleFormatter.CleanXciTitle(game.ExecutablePath);

                        if (!string.Equals(game.Title, cleanedTitle, StringComparison.Ordinal))
                        {
                            game.Title = cleanedTitle;
                            titleChanged = true;
                        }
                    }
                }

                Games.Add(game);
            }

            RefreshVisibleGames();

            if (titleChanged || ignoredGameRemoved)
            {
                await SaveLibraryAsync();
            }

            StatusText.Text = "Library loaded.";

            if (_preferences.ShowWelcomeOnNextLaunch)
            {
                await ShowWelcomeDialogAsync();
                _preferences.ShowWelcomeOnNextLaunch = false;
                await SavePreferencesAsync();
            }
        }
        catch (Exception exception)
        {
            await ShowMessageAsync("Library could not be loaded", exception.Message);
        }
    }

    private void LibrarySearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        RefreshVisibleGames();
    }

    private async void SortModeMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuFlyoutItem menuItem || menuItem.Tag is not string sortMode)
        {
            return;
        }

        if (sortMode is not ("LatestAdditions" or "Alphabetical" or "MostPlayed" or "Custom" or "Platform"))
        {
            return;
        }

        _preferences.GameSortMode = sortMode;
        SortModeButton.Content = GetSortModeLabel(sortMode);
        RefreshVisibleGames();
        await SavePreferencesAsync();
    }

    private static string GetSortModeLabel(string sortMode)
    {
        return sortMode switch
        {
            "Alphabetical" => "A-Z",
            "MostPlayed" => "Most Played",
            "Custom" => "Custom",
            "Platform" => "By Platform",
            _ => "Latest Additions"
        };
    }

    private async void GamesGrid_DragItemsCompleted(ListViewBase sender, DragItemsCompletedEventArgs e)
    {
        if (!string.Equals(_preferences.GameSortMode, "Custom", StringComparison.Ordinal))
        {
            return;
        }

        _preferences.CustomGameOrder = VisibleGames.Select(game => game.Id).ToList();
        await SavePreferencesAsync();
    }

    private async Task SavePreferencesAsync()
    {
        try
        {
            await AppPreferencesStore.SaveAsync(_preferences);
        }
        catch (Exception exception)
        {
            await ShowMessageAsync("Settings could not be saved", exception.Message);
        }
    }

    private async void AddGameButton_Click(object sender, RoutedEventArgs e)
    {

        GameEntry? game = await ShowGameDialogAsync();

        if (game is null)
        {
            return;
        }

        if (IsGameIgnored(game))
        {
            await ShowMessageAsync("Game is ignored", "Open the library menu → View Ignored to restore this game before adding it.");
            return;
        }

        if (Games.Any(existing => IsDuplicate(existing, game)))
        {
            await ShowMessageAsync("Game already in your library", "That game or file is already in Crossroads.");
            return;
        }

        Games.Add(game);
        RefreshVisibleGames();
        await SaveLibraryAsync();
    }

    private async void ScanButton_Click(object sender, RoutedEventArgs e)
    {
        await RunScanAsync(
            () => GameDiscovery.DiscoverInstalledGamesAsync(
                _preferences.IncludeLuaToolsGames,
                _preferences.LuaToolsDirectory),
            "installed games");
    }

    private async void ScanFolderButton_Click(object sender, RoutedEventArgs e)
    {

        try
        {
            FolderPicker picker = new();
            picker.FileTypeFilter.Add("*");

            if (App.MainWindow is not null)
            {
                InitializeWithWindow.Initialize(picker, App.MainWindow.WindowHandle);
            }

            StorageFolder? folder = await picker.PickSingleFolderAsync();

            if (folder is null)
            {
                return;
            }

            string folderPath = Path.GetFullPath(folder.Path);

            if (!_preferences.ScanFolders.Any(path =>
                    string.Equals(Path.GetFullPath(path), folderPath, StringComparison.OrdinalIgnoreCase)))
            {
                _preferences.ScanFolders.Add(folderPath);
                await SavePreferencesAsync();
            }

            await RunScanAsync(() => GameDiscovery.DiscoverFolder(folderPath), "folder");
        }
        catch (Exception exception)
        {
            await ShowMessageAsync("Folder scan failed", exception.Message);
        }
    }

    private Task RunScanAsync(
        Func<List<GameEntry>> scanAction,
        string sourceName,
        bool showCompletion = true)
    {
        return RunScanAsync(() => Task.Run(scanAction), sourceName, showCompletion);
    }

    private async Task RunScanAsync(
        Func<Task<List<GameEntry>>> scanAction,
        string sourceName,
        bool showCompletion = true)
    {
        
        RefreshButton.IsEnabled = false;
        ScanProgress.IsActive = true;
        StatusText.Text = "Scanning " + sourceName + "…";

        try
        {
            List<GameEntry> discoveredGames = await scanAction();
            int addedCount = 0;
            int ignoredCount = 0;
            bool metadataChanged = false;

            List<GameEntry> previouslyAddedIgnoredGames = Games.Where(IsGameIgnored).ToList();
            foreach (GameEntry ignoredGame in previouslyAddedIgnoredGames)
            {
                Games.Remove(ignoredGame);
            }

            foreach (GameEntry discovered in discoveredGames)
            {
                if (IsGameIgnored(discovered))
                {
                    ignoredCount++;
                    continue;
                }

                if (discovered.Platform.Equals("Ryujinx", StringComparison.OrdinalIgnoreCase)
                    && string.IsNullOrWhiteSpace(discovered.LauncherPath))
                {
                    discovered.LauncherPath = _preferences.RyujinxExecutablePath;
                }

                if (discovered.Platform.Equals("LuaTools", StringComparison.OrdinalIgnoreCase)
                    && !string.IsNullOrWhiteSpace(discovered.AppId))
                {
                    GameEntry? existingLuaToolsGame = Games.FirstOrDefault(existing =>
                        existing.Platform.Equals("LuaTools", StringComparison.OrdinalIgnoreCase)
                        && string.Equals(existing.AppId, discovered.AppId, StringComparison.OrdinalIgnoreCase));

                    if (existingLuaToolsGame is not null)
                    {
                        if (!string.Equals(existingLuaToolsGame.Title, discovered.Title, StringComparison.Ordinal)
                            || !string.IsNullOrEmpty(existingLuaToolsGame.Edition))
                        {
                            existingLuaToolsGame.Title = discovered.Title;
                            existingLuaToolsGame.Edition = "";
                            metadataChanged = true;
                        }

                        continue;
                    }
                }

                if (Games.Any(existing => IsDuplicate(existing, discovered)))
                {
                    continue;
                }

                Games.Add(discovered);
                addedCount++;
            }

            if (addedCount > 0 || previouslyAddedIgnoredGames.Count > 0 || metadataChanged)
            {
                RefreshVisibleGames();
                await SaveLibraryAsync();
            }

            StatusText.Text = "Added " + addedCount + " games. Ignored " + ignoredCount + ".";

            if (showCompletion)
            {
                await ShowMessageAsync(
                    "Scan complete",
                    "Discovered " + discoveredGames.Count + " games. Added " + addedCount
                    + " to your library. Ignored " + ignoredCount + " matching file paths.");
            }
        }
        catch (Exception exception)
        {
            StatusText.Text = "Scan could not be completed.";
            await ShowMessageAsync("Game scan failed", exception.Message);
        }
        finally
        {
            
            RefreshButton.IsEnabled = true;
            ScanProgress.IsActive = false;
        }
    }

    private async void SetRyujinxButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            FileOpenPicker picker = new();
            picker.FileTypeFilter.Add(".exe");

            if (App.MainWindow is not null)
            {
                InitializeWithWindow.Initialize(picker, App.MainWindow.WindowHandle);
            }

            StorageFile? file = await picker.PickSingleFileAsync();

            if (file is null)
            {
                return;
            }

            _preferences.RyujinxExecutablePath = file.Path;

            foreach (GameEntry game in Games.Where(game =>
                         game.Platform.Equals("Ryujinx", StringComparison.OrdinalIgnoreCase)))
            {
                game.LauncherPath = file.Path;
            }

            await SavePreferencesAsync();
            await SaveLibraryAsync();
            UpdateRyujinxExecutableIndicator();
            StatusText.Text = "Ryujinx path saved.";
        }
        catch (Exception exception)
        {
            await ShowMessageAsync("Ryujinx path could not be set", exception.Message);
        }
    }

    private async void RefreshButton_Click(object sender, RoutedEventArgs e)
    {
        await RunScanAsync(
            () => GameDiscovery.DiscoverAllGamesAsync(
                _preferences.ScanFolders,
                _preferences.IncludeLuaToolsGames,
                _preferences.LuaToolsDirectory),
            "all saved locations");
    }

    private async void AppSettingsButton_Click(object sender, RoutedEventArgs e)
    {
        StackPanel content = new()
        {
            Width = 500,
            Spacing = 12
        };

        content.Children.Add(new TextBlock
        {
            Text = "Choose folders to include with Refresh.",
            TextWrapping = TextWrapping.Wrap,
            Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["SecondaryTextBrush"]
        });

        StackPanel folderRows = new()
        {
            Spacing = 8
        };

        void RefreshFolderRows()
        {
            folderRows.Children.Clear();

            if (_preferences.ScanFolders.Count == 0)
            {
                folderRows.Children.Add(new TextBlock
                {
                    Text = "No saved scan folders.",
                    Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["MutedBrush"]
                });
                return;
            }

            foreach (string folderPath in _preferences.ScanFolders.ToList())
            {
                Grid row = new()
                {
                    ColumnSpacing = 8
                };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                TextBlock pathText = new()
                {
                    Text = folderPath,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    VerticalAlignment = VerticalAlignment.Center,
                    Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["PrimaryTextBrush"]
                };

                Button removeButton = new()
                {
                    Content = "Remove",
                    Padding = new Thickness(10, 5, 10, 5)
                };

                removeButton.Click += async (_, _) =>
                {
                    _preferences.ScanFolders.RemoveAll(path =>
                        string.Equals(path, folderPath, StringComparison.OrdinalIgnoreCase));

                    await SavePreferencesAsync();
                    RefreshFolderRows();
                };

                row.Children.Add(pathText);
                Grid.SetColumn(removeButton, 1);
                row.Children.Add(removeButton);
                folderRows.Children.Add(row);
            }
        }

        RefreshFolderRows();
        content.Children.Add(folderRows);

        content.Children.Add(new TextBlock
        {
            Text = "LuaTools games",
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["PrimaryTextBrush"]
        });

        content.Children.Add(new TextBlock
        {
            Text = "Import games from LuaTools .lua filenames.",
            TextWrapping = TextWrapping.Wrap,
            FontSize = 12,
            Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["SecondaryTextBrush"]
        });

        CheckBox includeLuaToolsCheckBox = new()
        {
            Content = "Include LuaTools games when scanning",
            IsChecked = _preferences.IncludeLuaToolsGames,
            Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["PrimaryTextBrush"]
        };

        includeLuaToolsCheckBox.Checked += async (_, _) =>
        {
            _preferences.IncludeLuaToolsGames = true;
            await SavePreferencesAsync();
            StatusText.Text = "LuaTools scanning enabled. Use Refresh to import its games.";
        };

        includeLuaToolsCheckBox.Unchecked += async (_, _) =>
        {
            _preferences.IncludeLuaToolsGames = false;
            await SavePreferencesAsync();
            StatusText.Text = "LuaTools scanning disabled.";
        };

        TextBox luaToolsDirectoryBox = new()
        {
            Header = "LuaTools plug-in folder",
            Text = _preferences.LuaToolsDirectory,
            IsReadOnly = true,
            TextWrapping = TextWrapping.NoWrap
        };

        Button browseLuaToolsDirectoryButton = new()
        {
            Content = "Browse",
            Padding = new Thickness(12, 8, 12, 8),
            VerticalAlignment = VerticalAlignment.Bottom
        };

        browseLuaToolsDirectoryButton.Click += async (_, _) =>
        {
            try
            {
                FolderPicker picker = new();
                picker.FileTypeFilter.Add("*");

                if (App.MainWindow is not null)
                {
                    InitializeWithWindow.Initialize(picker, App.MainWindow.WindowHandle);
                }

                StorageFolder? folder = await picker.PickSingleFolderAsync();

                if (folder is null)
                {
                    return;
                }

                _preferences.LuaToolsDirectory = Path.GetFullPath(folder.Path);
                luaToolsDirectoryBox.Text = _preferences.LuaToolsDirectory;
                await SavePreferencesAsync();
                StatusText.Text = "LuaTools folder saved. Use Refresh to scan it.";
            }
            catch (Exception exception)
            {
                await ShowMessageAsync("LuaTools folder could not be set", exception.Message);
            }
        };

        Grid luaToolsDirectoryRow = new() { ColumnSpacing = 8 };
        luaToolsDirectoryRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        luaToolsDirectoryRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        luaToolsDirectoryRow.Children.Add(luaToolsDirectoryBox);
        Grid.SetColumn(browseLuaToolsDirectoryButton, 1);
        luaToolsDirectoryRow.Children.Add(browseLuaToolsDirectoryButton);

        content.Children.Add(includeLuaToolsCheckBox);
        content.Children.Add(luaToolsDirectoryRow);

        content.Children.Add(new TextBlock
        {
            Text = "Ignored game files",
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["PrimaryTextBrush"]
        });

        content.Children.Add(new TextBlock
        {
            Text = "Exclude selected executable or XCI files from the library.",
            TextWrapping = TextWrapping.Wrap,
            FontSize = 12,
            Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["SecondaryTextBrush"]
        });

        TextBox ignoredPathBox = new()
        {
            Header = "Executable or XCI path",
            PlaceholderText = @"D:\Games\Example\Game.exe",
            TextWrapping = TextWrapping.NoWrap
        };

        Button browseIgnoredPathButton = new()
        {
            Content = "Browse",
            Padding = new Thickness(12, 8, 12, 8),
            VerticalAlignment = VerticalAlignment.Bottom
        };

        Button addIgnoredPathButton = new()
        {
            Content = "Ignore path",
            Padding = new Thickness(12, 8, 12, 8),
            VerticalAlignment = VerticalAlignment.Bottom
        };

        Grid ignoredPathEntryRow = new() { ColumnSpacing = 8 };
        ignoredPathEntryRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        ignoredPathEntryRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        ignoredPathEntryRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        ignoredPathEntryRow.Children.Add(ignoredPathBox);
        Grid.SetColumn(browseIgnoredPathButton, 1);
        ignoredPathEntryRow.Children.Add(browseIgnoredPathButton);
        Grid.SetColumn(addIgnoredPathButton, 2);
        ignoredPathEntryRow.Children.Add(addIgnoredPathButton);
        content.Children.Add(ignoredPathEntryRow);

        StackPanel ignoredPathRows = new() { Spacing = 8 };

        void RefreshIgnoredPathRows()
        {
            ignoredPathRows.Children.Clear();

            if (_preferences.IgnoredGamePaths.Count == 0)
            {
                ignoredPathRows.Children.Add(new TextBlock
                {
                    Text = "No ignored game files.",
                    Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["MutedBrush"]
                });
                return;
            }

            foreach (string ignoredPath in _preferences.IgnoredGamePaths.ToList())
            {
                Grid row = new() { ColumnSpacing = 8 };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                TextBlock pathText = new()
                {
                    Text = ignoredPath,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    VerticalAlignment = VerticalAlignment.Center,
                    Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["PrimaryTextBrush"]
                };

                Button removeButton = new()
                {
                    Content = "Remove",
                    Padding = new Thickness(10, 5, 10, 5)
                };

                removeButton.Click += async (_, _) =>
                {
                    _preferences.IgnoredGamePaths.RemoveAll(path => SamePath(path, ignoredPath));
                    await SavePreferencesAsync();
                    RefreshIgnoredPathRows();
                    StatusText.Text = "Ignore removed. Use Refresh to discover the game again.";
                };

                row.Children.Add(pathText);
                Grid.SetColumn(removeButton, 1);
                row.Children.Add(removeButton);
                ignoredPathRows.Children.Add(row);
            }
        }

        browseIgnoredPathButton.Click += async (_, _) =>
        {
            try
            {
                FileOpenPicker picker = new();
                picker.FileTypeFilter.Add(".exe");
                picker.FileTypeFilter.Add(".xci");

                if (App.MainWindow is not null)
                {
                    InitializeWithWindow.Initialize(picker, App.MainWindow.WindowHandle);
                }

                StorageFile? file = await picker.PickSingleFileAsync();
                if (file is not null)
                {
                    ignoredPathBox.Text = file.Path;
                }
            }
            catch (Exception exception)
            {
                await ShowMessageAsync("File picker could not be opened", exception.Message);
            }
        };

        addIgnoredPathButton.Click += async (_, _) =>
        {
            string enteredPath = ignoredPathBox.Text.Trim().Trim('"');
            if (string.IsNullOrWhiteSpace(enteredPath))
            {
                await ShowMessageAsync("Path required", "Enter or browse to an .exe or .xci file path.");
                return;
            }

            string extension = Path.GetExtension(enteredPath);
            if (!extension.Equals(".exe", StringComparison.OrdinalIgnoreCase)
                && !extension.Equals(".xci", StringComparison.OrdinalIgnoreCase))
            {
                await ShowMessageAsync("Unsupported file", "Ignored paths must point to an .exe or .xci file.");
                return;
            }

            string normalizedPath;
            try
            {
                normalizedPath = Path.GetFullPath(enteredPath);
            }
            catch (Exception exception)
            {
                await ShowMessageAsync("Invalid path", exception.Message);
                return;
            }

            if (_preferences.IgnoredGamePaths.Any(path => SamePath(path, normalizedPath)))
            {
                await ShowMessageAsync("Already ignored", "That file path is already on the ignored list.");
                return;
            }

            _preferences.IgnoredGamePaths.Add(normalizedPath);
            List<GameEntry> removedGames = Games.Where(IsGameIgnored).ToList();
            foreach (GameEntry removedGame in removedGames)
            {
                Games.Remove(removedGame);
            }

            await SavePreferencesAsync();
            if (removedGames.Count > 0)
            {
                RefreshVisibleGames();
                await SaveLibraryAsync();
            }

            ignoredPathBox.Text = "";
            RefreshIgnoredPathRows();
            StatusText.Text = "Ignored path added. Removed " + removedGames.Count + " matching library entries.";
        };

        RefreshIgnoredPathRows();
        content.Children.Add(ignoredPathRows);

        content.Children.Add(new TextBlock
        {
            Text = "Reset the library, saved folders, ignored paths, settings, artwork, and SteamGridDB connection.",
            TextWrapping = TextWrapping.Wrap,
            FontSize = 12,
            Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["SecondaryTextBrush"]
        });
        ContentDialog dialog = new()
        {
            Title = "App Settings",
            Content = new ScrollViewer
            {
                Content = content,
                MaxHeight = 520,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto
            },
            PrimaryButtonText = "Reset App",
            CloseButtonText = "Close",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = XamlRoot
        };

        ContentDialogResult result = await dialog.ShowAsync();

        if (result == ContentDialogResult.Primary)
        {
            await ConfirmResetAppAsync();
        }
    }

    private async Task ConfirmResetAppAsync()
    {
        StackPanel confirmationContent = new()
        {
            Width = 500,
            Spacing = 12
        };

        confirmationContent.Children.Add(new TextBlock
        {
            Text = "Resetting removes your library settings and artwork connection. Installed games and files are not deleted. Choose what you want to keep:",
            TextWrapping = TextWrapping.Wrap,
            Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["SecondaryTextBrush"]
        });

        CheckBox keepIgnoredItemsCheckBox = new()
        {
            Content = "Keep ignored games and ignored file paths",
            IsChecked = false,
            Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["PrimaryTextBrush"]
        };

        CheckBox keepCustomGamesCheckBox = new()
        {
            Content = "Keep custom games and their saved tile order",
            IsChecked = false,
            Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["PrimaryTextBrush"]
        };

        CheckBox keepSteamGridDbApiKeyCheckBox = new()
        {
            Content = "Keep SteamGridDB API key",
            IsChecked = false,
            IsEnabled = ArtworkService.HasApiKey(),
            Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["PrimaryTextBrush"]
        };

        confirmationContent.Children.Add(keepIgnoredItemsCheckBox);
        confirmationContent.Children.Add(keepCustomGamesCheckBox);
        confirmationContent.Children.Add(keepSteamGridDbApiKeyCheckBox);

        ContentDialog confirmation = new()
        {
            Title = "Reset Crossroads?",
            Content = confirmationContent,
            PrimaryButtonText = "Reset App",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = XamlRoot
        };

        ContentDialogResult result = await confirmation.ShowAsync();

        if (result != ContentDialogResult.Primary)
        {
            return;
        }

        try
        {
            bool keepIgnoredItems = keepIgnoredItemsCheckBox.IsChecked == true;
            bool keepCustomGames = keepCustomGamesCheckBox.IsChecked == true;
            bool keepSteamGridDbApiKey = keepSteamGridDbApiKeyCheckBox.IsChecked == true;

            Dictionary<string, int> savedCustomOrder = new(StringComparer.Ordinal);
            for (int index = 0; index < _preferences.CustomGameOrder.Count; index++)
            {
                savedCustomOrder[_preferences.CustomGameOrder[index]] = index;
            }

            // The saved custom order can contain every library entry. Only retain
            // manually added entries when the user chooses to keep custom games.
            List<GameEntry> gamesToKeep = keepCustomGames
                ? Games.Where(IsUserAddedGame)
                    .OrderBy(game => GetCustomOrderIndex(game, savedCustomOrder))
                    .ThenBy(game => Games.IndexOf(game))
                    .ToList()
                : [];

            List<string> customOrderToKeep = keepCustomGames
                ? gamesToKeep.Select(game => game.Id).ToList()
                : [];

            List<GameEntry> ignoredGamesToKeep = keepIgnoredItems
                ? _preferences.IgnoredGames.ToList()
                : [];

            List<string> ignoredPathsToKeep = keepIgnoredItems
                ? _preferences.IgnoredGamePaths.ToList()
                : [];

            Games.Clear();
            foreach (GameEntry game in gamesToKeep)
            {
                Games.Add(game);
            }

            _preferences = new AppPreferences
            {
                IgnoredGames = ignoredGamesToKeep,
                IgnoredGamePaths = ignoredPathsToKeep,
                CustomGameOrder = customOrderToKeep,
                GameSortMode = gamesToKeep.Count > 0 ? "Custom" : "LatestAdditions",
                ShowWelcomeOnNextLaunch = true
            };

            await GameLibraryStore.SaveAsync(Games);
            await AppPreferencesStore.SaveAsync(_preferences);

            if (!keepSteamGridDbApiKey)
            {
                CredentialStore.Remove("SteamGridDB");
            }

            CredentialStore.Remove("IGDB.ClientId");
            CredentialStore.Remove("IGDB.ClientSecret");

            string artworkDirectory = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Crossroads",
                "Artwork");

            if (gamesToKeep.Count == 0 && ignoredGamesToKeep.Count == 0 && Directory.Exists(artworkDirectory))
            {
                Directory.Delete(artworkDirectory, true);
            }

            SortModeButton.Content = GetSortModeLabel(_preferences.GameSortMode);
            RefreshVisibleGames();
            StatusText.Text = "Restarting Crossroads...";
            RestartApplication();
        }
        catch (Exception exception)
        {
            await ShowMessageAsync("Reset could not be completed", exception.Message);
        }
    }

    private static void RestartApplication()
    {
        string? executablePath = Environment.ProcessPath;

        if (string.IsNullOrWhiteSpace(executablePath) || !File.Exists(executablePath))
        {
            throw new InvalidOperationException("The Crossroads executable path could not be found, so the app could not restart automatically.");
        }

        Process? restartedProcess = Process.Start(new ProcessStartInfo
        {
            FileName = executablePath,
            UseShellExecute = true
        });

        if (restartedProcess is null)
        {
            throw new InvalidOperationException("Windows did not start the new Crossroads process.");
        }

        Application.Current.Exit();
    }

    private void UpdateRyujinxExecutableIndicator()
    {
        string configuredPath = _preferences.RyujinxExecutablePath;

        if (!string.IsNullOrWhiteSpace(configuredPath) && File.Exists(configuredPath))
        {
            RyujinxExecutableMenuItem.Text = "Ryujinx Executable — Set";
            RyujinxExecutableStatusIcon.Visibility = Visibility.Visible;
        }
        else if (!string.IsNullOrWhiteSpace(configuredPath))
        {
            RyujinxExecutableMenuItem.Text = "Ryujinx Executable — File Missing";
            RyujinxExecutableStatusIcon.Visibility = Visibility.Collapsed;
        }
        else
        {
            RyujinxExecutableMenuItem.Text = "Set Ryujinx Executable — Not Set";
            RyujinxExecutableStatusIcon.Visibility = Visibility.Collapsed;
        }
    }

    private static bool IsUserAddedGame(GameEntry game)
    {
        return game.Platform.Equals("Manual", StringComparison.OrdinalIgnoreCase)
               || game.Platform.Equals("Folder", StringComparison.OrdinalIgnoreCase)
               || game.Platform.Equals("Command", StringComparison.OrdinalIgnoreCase);
    }

    private async Task ShowWelcomeDialogAsync()
    {
        StackPanel content = new()
        {
            Width = 420,
            Spacing = 14
        };

        TextBlock welcomeText = new()
        {
            Text = "This free software is the place to access all of your games in one spot. Just scan your computer for Steam, Epic Games, Xbox, Ryujinx if you want, and LuaTools if you use that... Or just add your own games and applications.\n\nYou can upload custom game covers or use an API key from SteamGridDB to fetch images from in the app.",
            TextWrapping = TextWrapping.Wrap,
            FontSize = 14,
            Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["PrimaryTextBrush"]
        };

        TextBlock studioText = new()
        {
            Text = "M12 Studios 2026",
            FontSize = 12,
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["MutedBrush"]
        };

        content.Children.Add(welcomeText);
        content.Children.Add(studioText);

        ContentDialog dialog = new()
        {
            Title = "Welcome!",
            Content = content,
            PrimaryButtonText = "Get Started",
            CloseButtonText = "Close",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = XamlRoot
        };

        await dialog.ShowAsync();
    }

    private async void FillMissingGameCoversButton_Click(object sender, RoutedEventArgs e)
    {
        if (!ArtworkService.HasApiKey())
        {
            await ShowMessageAsync(
                "SteamGridDB is not configured",
                "Open the library menu and choose SteamGridDB Artwork Settings to add your API key.");
            return;
        }

        List<GameEntry> missingCoverGames = Games
            .Where(game => string.IsNullOrWhiteSpace(game.ArtworkPath) || !File.Exists(game.ArtworkPath))
            .ToList();

        if (missingCoverGames.Count == 0)
        {
            await ShowMessageAsync("Missing game covers", "Every game in the library already has cover art.");
            return;
        }

        ContentDialog confirmDialog = new()
        {
            Title = "Fill missing game covers?",
            Content = $"Fill cover art for {missingCoverGames.Count} game(s) without covers?",
            PrimaryButtonText = "Fill Covers",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = XamlRoot
        };

        if (await confirmDialog.ShowAsync() != ContentDialogResult.Primary)
        {
            return;
        }

        ScanProgress.IsActive = true;
        int filledCount = 0;
        int noMatchCount = 0;
        int noCoverCount = 0;
        int errorCount = 0;
        string? lastError = null;

        try
        {
            for (int index = 0; index < missingCoverGames.Count; index++)
            {
                GameEntry game = missingCoverGames[index];
                StatusText.Text = $"Filling missing covers ({index + 1}/{missingCoverGames.Count}): {game.Title}";

                try
                {
                    List<SteamGridDbGame> gameMatches = await ArtworkService.SearchGamesAsync(game.Title);

                    if (gameMatches.Count == 0)
                    {
                        noMatchCount++;
                        continue;
                    }

                    string normalizedTitle = game.Title.Trim();
                    SteamGridDbGame selectedGame = gameMatches.FirstOrDefault(candidate =>
                        string.Equals(candidate.Name.Trim(), normalizedTitle, StringComparison.OrdinalIgnoreCase))
                        ?? gameMatches[0];

                    List<SteamGridDbArtwork> artworkChoices = await ArtworkService.GetGridArtworkAsync(selectedGame.Id);
                    SteamGridDbArtwork? selectedArtwork = artworkChoices
                        .OrderByDescending(artwork => artwork.Score)
                        .ThenBy(artwork => artwork.Id)
                        .FirstOrDefault();

                    if (selectedArtwork is null)
                    {
                        noCoverCount++;
                        continue;
                    }

                    ArtworkCacheResult cachedArtwork = await ArtworkService.DownloadSelectedArtworkAsync(
                        game.Id,
                        selectedArtwork);

                    game.ArtworkPath = cachedArtwork.Path;
                    game.ArtworkSource = cachedArtwork.Source;
                    filledCount++;
                }
                catch (Exception exception)
                {
                    errorCount++;
                    lastError = $"{game.Title}: {exception.Message}";
                }
            }

            RefreshVisibleGames();
            await SaveLibraryAsync();

            StatusText.Text = $"Missing-cover fill complete: {filledCount} filled"
                + (noMatchCount > 0 ? $", {noMatchCount} no match" : "")
                + (noCoverCount > 0 ? $", {noCoverCount} no cover" : "")
                + (errorCount > 0 ? $", {errorCount} failed" : "")
                + ".";

            if (errorCount > 0)
            {
                await ShowMessageAsync(
                    "Some missing covers could not be filled",
                    lastError ?? "One or more SteamGridDB requests failed.");
            }
        }
        finally
        {
            ScanProgress.IsActive = false;
        }
    }

    private async void ConfigureArtworkButton_Click(object sender, RoutedEventArgs e)
    {
        PasswordBox apiKeyBox = new()
        {
            Header = "SteamGridDB API Key",
            Password = ArtworkService.GetApiKey() ?? "",
            PlaceholderText = "Paste your API key"
        };

        HyperlinkButton getKeyButton = new()
        {
            Content = "Get a SteamGridDB API key",
            NavigateUri = new Uri("https://www.steamgriddb.com/profile/preferences/api")
        };

        TextBlock description = new()
        {
            Text = "Choose covers manually or fill covers that are missing.",
            TextWrapping = TextWrapping.Wrap,
            FontSize = 12,
            Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["SecondaryTextBrush"]
        };

        StackPanel content = new()
        {
            Width = 430,
            Spacing = 12
        };

        content.Children.Add(description);
        content.Children.Add(apiKeyBox);
        content.Children.Add(getKeyButton);

        ContentDialog dialog = new()
        {
            Title = "SteamGridDB Settings",
            Content = content,
            PrimaryButtonText = "Save",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = XamlRoot
        };

        ContentDialogResult result = await dialog.ShowAsync();

        if (result != ContentDialogResult.Primary)
        {
            return;
        }

        ArtworkService.SaveApiKey(apiKeyBox.Password);

        StatusText.Text = string.IsNullOrWhiteSpace(apiKeyBox.Password)
            ? "SteamGridDB key cleared."
            : "SteamGridDB settings saved.";
    }

    private async void GamesGrid_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not GameEntry game)
        {
            return;
        }

        try
        {
            bool launched = await GameLauncher.LaunchAsync(game);

            if (launched)
            {
                App.MainWindow?.Minimize();
            }
        }
        catch (Exception exception)
        {
            await ShowMessageAsync("Couldn't launch " + game.Title, exception.Message);
        }
    }

    private void GameTile_PointerEntered(object sender, PointerRoutedEventArgs e)
    {
        if (sender is not Border tile)
        {
            return;
        }

        tile.Background = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["TileHoverBrush"];
        tile.BorderBrush = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["TileHoverBorderBrush"];
    }

    private void GameTile_PointerExited(object sender, PointerRoutedEventArgs e)
    {
        if (sender is not Border tile)
        {
            return;
        }

        tile.Background = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["SurfaceBrush"];
        tile.BorderBrush = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["BorderBrush"];
    }

    private void GameTile_RightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        if (sender is not FrameworkElement element || element.DataContext is not GameEntry game)
        {
            return;
        }

        MenuFlyout flyout = new();

        MenuFlyoutItem chooseArtworkItem = new()
        {
            Text = "Choose SteamGridDB Artwork",
            Tag = game
        };

        MenuFlyoutItem fillCoverItem = new()
        {
            Text = "Fill Game Cover",
            Tag = game
        };

        MenuFlyoutItem customImageItem = new()
        {
            Text = "Set Custom Image",
            Tag = game
        };

        MenuFlyoutItem editItem = new()
        {
            Text = "Edit Game",
            Tag = game
        };

        MenuFlyoutItem removeItem = new()
        {
            Text = "Remove from Library",
            Tag = game
        };

        MenuFlyoutItem ignoreItem = new()
        {
            Text = "Ignore Game",
            Tag = game
        };

        chooseArtworkItem.Click += ChooseSteamGridDbArtworkMenuItem_Click;
        fillCoverItem.Click += FillGameCoverMenuItem_Click;
        customImageItem.Click += CustomImageMenuItem_Click;
        editItem.Click += EditGameMenuItem_Click;
        removeItem.Click += RemoveGameMenuItem_Click;
        ignoreItem.Click += IgnoreGameMenuItem_Click;

        flyout.Items.Add(chooseArtworkItem);
        flyout.Items.Add(fillCoverItem);
        flyout.Items.Add(customImageItem);
        flyout.Items.Add(new MenuFlyoutSeparator());
        flyout.Items.Add(editItem);
        flyout.Items.Add(removeItem);
        flyout.Items.Add(new MenuFlyoutSeparator());
        flyout.Items.Add(ignoreItem);

        flyout.ShowAt(element, e.GetPosition(element));
        e.Handled = true;
    }

    private async void IgnoreGameMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuFlyoutItem menuItem || menuItem.Tag is not GameEntry game)
        {
            return;
        }

        bool alreadyIgnored = _preferences.IgnoredGames.Any(ignored =>
            string.Equals(ignored.Id, game.Id, StringComparison.Ordinal)
            || IsDuplicate(ignored, game));

        if (!alreadyIgnored)
        {
            _preferences.IgnoredGames.Add(game);
        }

        Games.Remove(game);
        RefreshVisibleGames();
        await SavePreferencesAsync();
        await SaveLibraryAsync();
        StatusText.Text = game.Title + " was added to ignored games.";
    }

    private async void ViewIgnoredButton_Click(object sender, RoutedEventArgs e)
    {
        double dialogWidth = Math.Max(400, Math.Min(920, XamlRoot.Size.Width - 64));
        double contentWidth = dialogWidth - 48;

        StackPanel content = new()
        {
            Width = contentWidth,
            Spacing = 14
        };

        StackPanel ignoredGameRows = new() { Spacing = 8 };
        StackPanel ignoredPathRows = new() { Spacing = 8 };

        TextBlock ignoredGamesHeading = new()
        {
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["PrimaryTextBrush"]
        };

        TextBlock ignoredPathsHeading = new()
        {
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["PrimaryTextBrush"]
        };

        void RefreshIgnoredRows()
        {
            ignoredGamesHeading.Text = "Ignored games (" + _preferences.IgnoredGames.Count + ")";
            ignoredPathsHeading.Text = "Ignored files (" + _preferences.IgnoredGamePaths.Count + ")";
            ignoredGameRows.Children.Clear();
            ignoredPathRows.Children.Clear();

            if (_preferences.IgnoredGames.Count == 0)
            {
                ignoredGameRows.Children.Add(new TextBlock
                {
                    Text = "No ignored games.",
                    Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["MutedBrush"]
                });
            }
            else
            {
                foreach (GameEntry ignoredGame in _preferences.IgnoredGames.ToList())
                {
                    Grid row = new() { ColumnSpacing = 10 };
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                    string gameDetails = !string.IsNullOrWhiteSpace(ignoredGame.ExecutablePath)
                        ? ignoredGame.ExecutablePath
                        : ignoredGame.Platform
                          + (string.IsNullOrWhiteSpace(ignoredGame.AppId) ? "" : " · " + ignoredGame.AppId);

                    TextBlock gameText = new()
                    {
                        Text = ignoredGame.Title + Environment.NewLine + gameDetails,
                        TextWrapping = TextWrapping.Wrap,
                        MaxWidth = contentWidth - 150,
                        FontSize = 12,
                        Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["PrimaryTextBrush"],
                        VerticalAlignment = VerticalAlignment.Center
                    };

                    Button restoreButton = new()
                    {
                        Content = "Restore",
                        Padding = new Thickness(10, 5, 10, 5),
                        VerticalAlignment = VerticalAlignment.Center
                    };

                    restoreButton.Click += async (_, _) =>
                    {
                        _preferences.IgnoredGames.Remove(ignoredGame);

                        if (!Games.Any(existing => IsDuplicate(existing, ignoredGame)))
                        {
                            Games.Add(ignoredGame);
                        }

                        await SavePreferencesAsync();
                        RefreshVisibleGames();
                        await SaveLibraryAsync();
                        RefreshIgnoredRows();
                        StatusText.Text = ignoredGame.Title + " was restored.";
                    };

                    row.Children.Add(gameText);
                    Grid.SetColumn(restoreButton, 1);
                    row.Children.Add(restoreButton);
                    ignoredGameRows.Children.Add(row);
                }
            }

            if (_preferences.IgnoredGamePaths.Count == 0)
            {
                ignoredPathRows.Children.Add(new TextBlock
                {
                    Text = "No ignored files.",
                    Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["MutedBrush"]
                });
            }
            else
            {
                foreach (string ignoredPath in _preferences.IgnoredGamePaths.ToList())
                {
                    Grid row = new() { ColumnSpacing = 10 };
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                    TextBlock pathText = new()
                    {
                        Text = ignoredPath,
                        TextWrapping = TextWrapping.Wrap,
                        MaxWidth = contentWidth - 150,
                        FontSize = 12,
                        Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["PrimaryTextBrush"],
                        VerticalAlignment = VerticalAlignment.Center
                    };

                    Button stopIgnoringButton = new()
                    {
                        Content = "Stop ignoring",
                        Padding = new Thickness(10, 5, 10, 5),
                        VerticalAlignment = VerticalAlignment.Center
                    };

                    stopIgnoringButton.Click += async (_, _) =>
                    {
                        _preferences.IgnoredGamePaths.RemoveAll(path => SamePath(path, ignoredPath));
                        await SavePreferencesAsync();
                        RefreshIgnoredRows();
                        StatusText.Text = "File ignore removed. Use Refresh to rediscover matching games.";
                    };

                    row.Children.Add(pathText);
                    Grid.SetColumn(stopIgnoringButton, 1);
                    row.Children.Add(stopIgnoringButton);
                    ignoredPathRows.Children.Add(row);
                }
            }
        }

        content.Children.Add(ignoredGamesHeading);
        content.Children.Add(ignoredGameRows);
        content.Children.Add(new Border
        {
            Height = 1,
            Background = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["BorderBrush"],
            Margin = new Thickness(0, 2, 0, 2)
        });
        content.Children.Add(ignoredPathsHeading);
        content.Children.Add(ignoredPathRows);
        RefreshIgnoredRows();

        ContentDialog dialog = new()
        {
            Title = "Ignored Items",
            Width = dialogWidth,
            MaxWidth = dialogWidth,
            Content = new ScrollViewer
            {
                Content = content,
                MaxHeight = 540,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto
            },
            CloseButtonText = "Close",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = XamlRoot
        };

        dialog.Resources["ContentDialogMaxWidth"] = dialogWidth;
        await dialog.ShowAsync();
    }

    private async void ChooseSteamGridDbArtworkMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuFlyoutItem menuItem || menuItem.Tag is not GameEntry game)
        {
            return;
        }

        await ChooseSteamGridDbArtworkAsync(game);
    }

    private async void FillGameCoverMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuFlyoutItem menuItem || menuItem.Tag is not GameEntry game)
        {
            return;
        }

        await FillGameCoverAsync(game);
    }

    private async void CustomImageMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuFlyoutItem menuItem || menuItem.Tag is not GameEntry game)
        {
            return;
        }

        try
        {
            FileOpenPicker picker = new();
            picker.FileTypeFilter.Add(".png");
            picker.FileTypeFilter.Add(".jpg");
            picker.FileTypeFilter.Add(".jpeg");
            picker.FileTypeFilter.Add(".webp");
            picker.FileTypeFilter.Add(".bmp");

            if (App.MainWindow is not null)
            {
                InitializeWithWindow.Initialize(picker, App.MainWindow.WindowHandle);
            }

            StorageFile? file = await picker.PickSingleFileAsync();

            if (file is null)
            {
                return;
            }

            string extension = Path.GetExtension(file.Name).ToLowerInvariant();

            if (extension is not ".png" and not ".jpg" and not ".jpeg" and not ".webp" and not ".bmp")
            {
                await ShowMessageAsync("Unsupported image", "Choose a PNG, JPG, JPEG, WEBP, or BMP image.");
                return;
            }

            string customArtworkDirectory = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Crossroads",
                "Artwork",
                "Custom");

            Directory.CreateDirectory(customArtworkDirectory);

            string destinationPath = Path.Combine(customArtworkDirectory, game.Id + extension);
            File.Copy(file.Path, destinationPath, true);

            game.ArtworkPath = destinationPath;
            game.ArtworkSource = "Custom";

            RefreshVisibleGames();
            await SaveLibraryAsync();
        }
        catch (Exception exception)
        {
            await ShowMessageAsync("Custom image could not be added", exception.Message);
        }
    }

    private async Task FillGameCoverAsync(GameEntry game)
    {
        if (!ArtworkService.HasApiKey())
        {
            await ShowMessageAsync(
                "SteamGridDB is not configured",
                "Open the library menu and choose SteamGridDB Artwork Settings to add your API key.");
            return;
        }

        ScanProgress.IsActive = true;
        StatusText.Text = "Finding a cover for " + game.Title + "…";

        try
        {
            List<SteamGridDbGame> gameMatches = await ArtworkService.SearchGamesAsync(game.Title);

            if (gameMatches.Count == 0)
            {
                await ShowMessageAsync(
                    "No SteamGridDB match",
                    "SteamGridDB did not return a matching game. You can choose artwork manually or set a custom image.");
                return;
            }

            string normalizedTitle = game.Title.Trim();
            SteamGridDbGame selectedGame = gameMatches.FirstOrDefault(candidate =>
                string.Equals(candidate.Name.Trim(), normalizedTitle, StringComparison.OrdinalIgnoreCase))
                ?? gameMatches[0];

            StatusText.Text = "Finding the highest-rated cover…";
            List<SteamGridDbArtwork> artworkChoices = await ArtworkService.GetGridArtworkAsync(selectedGame.Id);

            SteamGridDbArtwork? selectedArtwork = artworkChoices
                .OrderByDescending(artwork => artwork.Score)
                .ThenBy(artwork => artwork.Id)
                .FirstOrDefault();

            if (selectedArtwork is null)
            {
                await ShowMessageAsync(
                    "No covers available",
                    "SteamGridDB has no cover available for this game.");
                return;
            }

            StatusText.Text = "Downloading selected cover…";
            ArtworkCacheResult cachedArtwork = await ArtworkService.DownloadSelectedArtworkAsync(
                game.Id,
                selectedArtwork);

            game.ArtworkPath = cachedArtwork.Path;
            game.ArtworkSource = cachedArtwork.Source;

            RefreshVisibleGames();
            await SaveLibraryAsync();

            StatusText.Text = "Game cover filled from SteamGridDB.";
        }
        catch (Exception exception)
        {
            await ShowMessageAsync("Game cover could not be filled", exception.Message);
            StatusText.Text = "SteamGridDB cover fill failed.";
        }
        finally
        {
            ScanProgress.IsActive = false;
        }
    }

    private async Task ChooseSteamGridDbArtworkAsync(GameEntry game)
    {
        if (!ArtworkService.HasApiKey())
        {
            await ShowMessageAsync(
                "SteamGridDB is not configured",
                "Open the library menu and choose SteamGridDB Artwork Settings to add your API key.");
            return;
        }

        ScanProgress.IsActive = true;
        StatusText.Text = "Searching SteamGridDB…";

        try
        {
            List<SteamGridDbGame> gameMatches = await ArtworkService.SearchGamesAsync(game.Title);

            if (gameMatches.Count == 0)
            {
                await ShowMessageAsync(
                    "No SteamGridDB match",
                    "SteamGridDB did not return a matching game. You can keep the current image or set a custom one.");
                return;
            }

            SteamGridDbGame? selectedGame = await ChooseSteamGridDbGameAsync(gameMatches);

            if (selectedGame is null)
            {
                return;
            }

            StatusText.Text = "Loading available covers…";
            List<SteamGridDbArtwork> artworkChoices = await ArtworkService.GetGridArtworkAsync(selectedGame.Id);

            if (artworkChoices.Count == 0)
            {
                await ShowMessageAsync(
                    "No covers available",
                    "SteamGridDB has no cover available for this game.");
                return;
            }

            SteamGridDbArtwork? selectedArtwork = await ChooseSteamGridDbArtworkAsync(
                selectedGame,
                artworkChoices);

            if (selectedArtwork is null)
            {
                return;
            }

            StatusText.Text = "Caching selected artwork…";

            ArtworkCacheResult cachedArtwork = await ArtworkService.DownloadSelectedArtworkAsync(
                game.Id,
                selectedArtwork);

            game.ArtworkPath = cachedArtwork.Path;
            game.ArtworkSource = cachedArtwork.Source;

            RefreshVisibleGames();
            await SaveLibraryAsync();

            StatusText.Text = "Artwork updated from SteamGridDB.";
        }
        catch (Exception exception)
        {
            await ShowMessageAsync("SteamGridDB artwork could not be loaded", exception.Message);
            StatusText.Text = "SteamGridDB search failed.";
        }
        finally
        {
            ScanProgress.IsActive = false;
        }
    }

    private async Task<SteamGridDbGame?> ChooseSteamGridDbGameAsync(List<SteamGridDbGame> gameMatches)
    {
        if (gameMatches.Count == 1)
        {
            return gameMatches[0];
        }

        SteamGridDbGame? selectedGame = null;

        StackPanel choices = new()
        {
            Spacing = 7,
            Width = 470
        };

        choices.Children.Add(new TextBlock
        {
            Text = "Choose the correct SteamGridDB game entry.",
            TextWrapping = TextWrapping.Wrap,
            Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["SecondaryTextBrush"]
        });

        ContentDialog dialog = new()
        {
            Title = "Choose a game",
            Content = new ScrollViewer
            {
                Content = choices,
                MaxHeight = 440,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto
            },
            CloseButtonText = "Cancel",
            XamlRoot = XamlRoot
        };

        foreach (SteamGridDbGame candidate in gameMatches)
        {
            Button candidateButton = new()
            {
                Content = candidate.Name,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(12, 10, 12, 10),
                Background = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["SurfaceBrush"],
                Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["PrimaryTextBrush"],
                BorderBrush = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["BorderBrush"],
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6)
            };

            candidateButton.Click += (_, _) =>
            {
                selectedGame = candidate;
                dialog.Hide();
            };

            choices.Children.Add(candidateButton);
        }

        await dialog.ShowAsync();
        return selectedGame;
    }

    private async Task<SteamGridDbArtwork?> ChooseSteamGridDbArtworkAsync(
        SteamGridDbGame selectedGame,
        List<SteamGridDbArtwork> artworkChoices)
    {
        SteamGridDbArtwork? selectedArtwork = null;

        double pickerWidth = Math.Max(320, XamlRoot.Size.Width - 80);
        double pickerHeight = Math.Max(240, XamlRoot.Size.Height - 80);

        Grid artworkGrid = new()
        {
            ColumnSpacing = 12,
            RowSpacing = 14,
            Padding = new Thickness(4)
        };

        int columnCount = Math.Min(6, Math.Max(3, (int)Math.Floor((pickerWidth - 120) / 190)));

        for (int column = 0; column < columnCount; column++)
        {
            artworkGrid.ColumnDefinitions.Add(new ColumnDefinition
            {
                Width = new GridLength(1, GridUnitType.Star)
            });
        }

        int rowCount = (int)Math.Ceiling(artworkChoices.Count / (double)columnCount);

        for (int row = 0; row < rowCount; row++)
        {
            artworkGrid.RowDefinitions.Add(new RowDefinition
            {
                Height = GridLength.Auto
            });
        }

        ContentDialog dialog = new()
        {
            Title = "Choose artwork — " + selectedGame.Name,
            Width = pickerWidth,
            MaxWidth = pickerWidth,
            Height = pickerHeight,
            MaxHeight = pickerHeight,
            FullSizeDesired = true,
            CloseButtonText = "Cancel",
            XamlRoot = XamlRoot
        };

        dialog.Resources["ContentDialogMaxWidth"] = pickerWidth;
        dialog.Resources["ContentDialogMaxHeight"] = pickerHeight;

        StackPanel header = new()
        {
            Orientation = Orientation.Horizontal,
            Spacing = 12
        };

        Button openPageButton = new()
        {
            Content = "Open SteamGridDB page",
            Padding = new Thickness(12, 7, 12, 7)
        };

        openPageButton.Click += async (_, _) =>
        {
            try
            {
                bool opened = await Windows.System.Launcher.LaunchUriAsync(new Uri(selectedGame.PageUrl));

                if (!opened)
                {
                    StatusText.Text = "Windows could not open SteamGridDB.";
                }
            }
            catch
            {
                StatusText.Text = "Windows could not open SteamGridDB.";
            }
        };

        header.Children.Add(openPageButton);
        header.Children.Add(new TextBlock
        {
            Text = "Select a cover to replace this game's current image.",
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["SecondaryTextBrush"]
        });

        StackPanel dialogContent = new()
        {
            Spacing = 12,
            Width = pickerWidth - 64
        };

        dialogContent.Children.Add(header);
        dialogContent.Children.Add(artworkGrid);

        dialog.Content = new ScrollViewer
        {
            Content = dialogContent,
            Width = pickerWidth - 64,
            Height = pickerHeight - 140,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };

        for (int index = 0; index < artworkChoices.Count; index++)
        {
            SteamGridDbArtwork choice = artworkChoices[index];

            StackPanel tileContent = new()
            {
                Spacing = 5,
                HorizontalAlignment = HorizontalAlignment.Center
            };

            Image preview = new()
            {
                Width = 150,
                Height = 225,
                Stretch = Microsoft.UI.Xaml.Media.Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };

            try
            {
                preview.Source = new BitmapImage(new Uri(choice.ThumbnailUrl));
            }
            catch
            {
                // Keep the text tile selectable if a thumbnail fails.
            }

            tileContent.Children.Add(preview);
            tileContent.Children.Add(new TextBlock
            {
                Text = choice.Style,
                FontSize = 11,
                TextTrimming = TextTrimming.CharacterEllipsis,
                HorizontalTextAlignment = TextAlignment.Center,
                Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["PrimaryTextBrush"]
            });

            tileContent.Children.Add(new TextBlock
            {
                Text = string.IsNullOrWhiteSpace(choice.Author) ? "SteamGridDB" : choice.Author,
                FontSize = 10,
                TextTrimming = TextTrimming.CharacterEllipsis,
                HorizontalTextAlignment = TextAlignment.Center,
                Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["SecondaryTextBrush"]
            });

            Button artworkButton = new()
            {
                Content = tileContent,
                Width = 178,
                MinHeight = 265,
                Padding = new Thickness(8),
                Background = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["SurfaceBrush"],
                Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["PrimaryTextBrush"],
                BorderBrush = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["BorderBrush"],
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(7),
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                VerticalContentAlignment = VerticalAlignment.Stretch
            };

            artworkButton.Click += (_, _) =>
            {
                selectedArtwork = choice;
                dialog.Hide();
            };

            Grid.SetRow(artworkButton, index / columnCount);
            Grid.SetColumn(artworkButton, index % columnCount);
            artworkGrid.Children.Add(artworkButton);
        }

        await dialog.ShowAsync();
        return selectedArtwork;
    }

    private async void EditGameMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuFlyoutItem menuItem || menuItem.Tag is not GameEntry existing)
        {
            return;
        }

        GameEntry? edited = await ShowGameDialogAsync(existing);

        if (edited is null)
        {
            return;
        }

        if (IsGameIgnored(edited))
        {
            await ShowMessageAsync("Game is ignored", "Remove this file path from App Settings → Ignored game files before saving this game.");
            return;
        }

        if (Games.Any(game => game.Id != existing.Id && IsDuplicate(game, edited)))
        {
            await ShowMessageAsync("Game already in your library", "That game or file belongs to another entry in Crossroads.");
            return;
        }

        int index = Games.IndexOf(existing);

        if (index >= 0)
        {
            Games[index] = edited;
            RefreshVisibleGames();
            await SaveLibraryAsync();

        }
    }

    private async void RemoveGameMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuFlyoutItem menuItem || menuItem.Tag is not GameEntry game)
        {
            return;
        }

        ContentDialog dialog = new()
        {
            Title = "Remove " + game.Title + "?",
            Content = "Remove this game from Crossroads? The installed game files will not be affected.",
            PrimaryButtonText = "Remove",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = XamlRoot
        };

        ContentDialogResult result = await dialog.ShowAsync();

        if (result == ContentDialogResult.Primary)
        {
            Games.Remove(game);
            RefreshVisibleGames();
            await SaveLibraryAsync();
        }
    }

    private async Task<GameEntry?> ShowGameDialogAsync(GameEntry? existing = null)
    {
        bool platformManaged = existing is not null
                               && (existing.Platform.Equals("Steam", StringComparison.OrdinalIgnoreCase)
                                   || existing.Platform.Equals("Epic", StringComparison.OrdinalIgnoreCase)
                                   || existing.Platform.Equals("Xbox", StringComparison.OrdinalIgnoreCase));

        TextBox titleBox = new()
        {
            Header = "Game title",
            PlaceholderText = "Enter a game title",
            Text = existing?.Title ?? ""
        };

        TextBox editionBox = new()
        {
            Header = "Edition / subtitle (optional)",
            PlaceholderText = "e.g. Original, Remake, Director's Cut",
            Text = existing?.Edition ?? ""
        };

        CheckBox skipGameFileCheckBox = new()
        {
            Content = "Skip .exe / .xci (use cmd.exe)",
            IsChecked = existing?.UseCommandShell ?? false
        };

        TextBox gameFileBox = new()
        {
            Header = "Game file",
            PlaceholderText = "Select an .exe or .xci file",
            Text = existing?.ExecutablePath ?? "",
            IsReadOnly = true
        };

        TextBox launchArgumentsBox = new()
        {
            Header = "Launch arguments",
            PlaceholderText = "Optional arguments, e.g. /c \"\"D:\\Games\\game\\run.bat\"\"",
            Text = existing?.LaunchArguments ?? "",
            AcceptsReturn = false,
            TextWrapping = TextWrapping.NoWrap
        };

        TextBox launcherPathBox = new()
        {
            Header = "Launcher path (Ryujinx.exe)",
            PlaceholderText = "Select Ryujinx.exe",
            Text = existing?.LauncherPath ?? _preferences.RyujinxExecutablePath,
            IsReadOnly = true
        };

        Button browseGameButton = new()
        {
            Content = "Browse",
            Padding = new Thickness(14, 8, 14, 8),
            VerticalAlignment = VerticalAlignment.Bottom
        };

        Button browseLauncherButton = new()
        {
            Content = "Browse",
            Padding = new Thickness(14, 8, 14, 8),
            VerticalAlignment = VerticalAlignment.Bottom
        };

        TextBlock commandText = new()
        {
            Text = "XCI games open in Ryujinx in fullscreen.",
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["SecondaryTextBrush"]
        };

        TextBlock errorText = new()
        {
            Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["ErrorBrush"],
            TextWrapping = TextWrapping.Wrap
        };

        Grid gameFileRow = new() { ColumnSpacing = 10 };
        gameFileRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        gameFileRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        gameFileRow.Children.Add(gameFileBox);
        Grid.SetColumn(browseGameButton, 1);
        gameFileRow.Children.Add(browseGameButton);

        Grid launcherPathRow = new() { ColumnSpacing = 10 };
        launcherPathRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        launcherPathRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        launcherPathRow.Children.Add(launcherPathBox);
        Grid.SetColumn(browseLauncherButton, 1);
        launcherPathRow.Children.Add(browseLauncherButton);

        StackPanel launcherSection = new()
        {
            Spacing = 7,
            Visibility = Visibility.Collapsed
        };
        launcherSection.Children.Add(launcherPathRow);
        launcherSection.Children.Add(commandText);

        StackPanel content = new()
        {
            Spacing = 13,
            Width = 440
        };

        content.Children.Add(titleBox);
        content.Children.Add(editionBox);
        content.Children.Add(skipGameFileCheckBox);
        content.Children.Add(gameFileRow);
        content.Children.Add(launchArgumentsBox);
        content.Children.Add(launcherSection);
        content.Children.Add(errorText);

        if (platformManaged)
        {
            gameFileRow.Visibility = Visibility.Collapsed;
            skipGameFileCheckBox.Visibility = Visibility.Collapsed;
            launchArgumentsBox.Visibility = Visibility.Collapsed;
        }
        else
        {
            string existingExtension = Path.GetExtension(existing?.ExecutablePath ?? "");
            launcherSection.Visibility = existingExtension.Equals(".xci", StringComparison.OrdinalIgnoreCase)
                                         && skipGameFileCheckBox.IsChecked != true
                ? Visibility.Visible
                : Visibility.Collapsed;
            gameFileRow.Visibility = skipGameFileCheckBox.IsChecked == true
                ? Visibility.Collapsed
                : Visibility.Visible;
            launchArgumentsBox.Visibility = Visibility.Visible;
        }

        void UpdateFileModeVisibility()
        {
            bool useCommandMode = skipGameFileCheckBox.IsChecked == true;
            gameFileRow.Visibility = useCommandMode ? Visibility.Collapsed : Visibility.Visible;

            bool isXci = Path.GetExtension(gameFileBox.Text).Equals(".xci", StringComparison.OrdinalIgnoreCase);
            launcherSection.Visibility = !useCommandMode && isXci
                ? Visibility.Visible
                : Visibility.Collapsed;

            launchArgumentsBox.PlaceholderText = useCommandMode
                ? "cmd.exe arguments, e.g. /c \"\"D:\\Games\\game\\run.bat\"\""
                : "Optional arguments passed to the selected executable";
        }

        skipGameFileCheckBox.Checked += (_, _) => UpdateFileModeVisibility();
        skipGameFileCheckBox.Unchecked += (_, _) => UpdateFileModeVisibility();

        ContentDialog dialog = new()
        {
            Title = existing is null ? "Add Game" : "Edit Game",
            Content = new ScrollViewer
            {
                Content = content,
                MaxHeight = 560,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto
            },
            PrimaryButtonText = "Save",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = XamlRoot
        };

        browseGameButton.Click += async (_, _) =>
        {
            try
            {
                FileOpenPicker picker = new();
                picker.FileTypeFilter.Add(".exe");
                picker.FileTypeFilter.Add(".xci");

                if (App.MainWindow is not null)
                {
                    InitializeWithWindow.Initialize(picker, App.MainWindow.WindowHandle);
                }

                StorageFile? file = await picker.PickSingleFileAsync();

                if (file is not null)
                {
                    gameFileBox.Text = file.Path;
                    bool isXci = Path.GetExtension(file.Name).Equals(".xci", StringComparison.OrdinalIgnoreCase);

                    if (isXci)
                    {
                        titleBox.Text = GameTitleFormatter.CleanXciTitle(file.Path);

                        if (string.IsNullOrWhiteSpace(launcherPathBox.Text))
                        {
                            launcherPathBox.Text = _preferences.RyujinxExecutablePath;
                        }
                    }

                    UpdateFileModeVisibility();
                    errorText.Text = "";
                }
            }
            catch (Exception exception)
            {
                errorText.Text = "The file picker could not be opened. " + exception.Message;
            }
        };

        browseLauncherButton.Click += async (_, _) =>
        {
            try
            {
                FileOpenPicker picker = new();
                picker.FileTypeFilter.Add(".exe");

                if (App.MainWindow is not null)
                {
                    InitializeWithWindow.Initialize(picker, App.MainWindow.WindowHandle);
                }

                StorageFile? file = await picker.PickSingleFileAsync();

                if (file is not null)
                {
                    launcherPathBox.Text = file.Path;
                    errorText.Text = "";
                }
            }
            catch (Exception exception)
            {
                errorText.Text = "The launcher picker could not be opened. " + exception.Message;
            }
        };

        dialog.PrimaryButtonClick += (_, args) =>
        {
            string title = titleBox.Text.Trim();
            bool commandMode = skipGameFileCheckBox.IsChecked == true;
            string gameFilePath = gameFileBox.Text.Trim();
            string extension = Path.GetExtension(gameFilePath);
            bool isXci = extension.Equals(".xci", StringComparison.OrdinalIgnoreCase);
            bool isExe = extension.Equals(".exe", StringComparison.OrdinalIgnoreCase);

            if (string.IsNullOrWhiteSpace(title))
            {
                errorText.Text = "Enter a title for this game.";
                args.Cancel = true;
                return;
            }

            if (!platformManaged && commandMode && string.IsNullOrWhiteSpace(launchArgumentsBox.Text))
            {
                errorText.Text = "Enter the command and arguments to launch this game.";
                args.Cancel = true;
                return;
            }

            if (!platformManaged && !commandMode)
            {
                if (string.IsNullOrWhiteSpace(gameFilePath) || !File.Exists(gameFilePath) || (!isExe && !isXci))
                {
                    errorText.Text = "Choose an existing .exe or .xci game file, or enable Skip .exe / .xci.";
                    args.Cancel = true;
                    return;
                }

                if (isXci)
                {
                    string launcherPath = launcherPathBox.Text.Trim();

                    if (string.IsNullOrWhiteSpace(launcherPath)
                        || !Path.GetExtension(launcherPath).Equals(".exe", StringComparison.OrdinalIgnoreCase)
                        || !File.Exists(launcherPath))
                    {
                        errorText.Text = "Choose an existing Ryujinx.exe file for this XCI game.";
                        args.Cancel = true;
                        return;
                    }
                }
            }
        };

        ContentDialogResult result = await dialog.ShowAsync();

        if (result != ContentDialogResult.Primary)
        {
            return null;
        }

        bool useCommandShell = !platformManaged && skipGameFileCheckBox.IsChecked == true;
        string savedGamePath = platformManaged || useCommandShell ? "" : gameFileBox.Text.Trim();
        string savedExtension = Path.GetExtension(savedGamePath);
        bool savedIsXci = savedExtension.Equals(".xci", StringComparison.OrdinalIgnoreCase);

        string savedPlatform;

        if (platformManaged)
        {
            savedPlatform = existing!.Platform;
        }
        else if (useCommandShell)
        {
            savedPlatform = "Command";
        }
        else if (savedIsXci)
        {
            savedPlatform = "Ryujinx";
        }
        else if (existing?.Platform.Equals("Folder", StringComparison.OrdinalIgnoreCase) == true)
        {
            savedPlatform = "Folder";
        }
        else
        {
            savedPlatform = "Manual";
        }

        string? launcherPathSaved = savedIsXci
            ? launcherPathBox.Text.Trim()
            : existing?.LauncherPath;

        if (savedIsXci && !string.IsNullOrWhiteSpace(launcherPathSaved))
        {
            _preferences.RyujinxExecutablePath = launcherPathSaved;
            await SavePreferencesAsync();
        }

        return new GameEntry
        {
            Id = existing?.Id ?? Guid.NewGuid().ToString("N"),
            AddedAtUtc = existing?.AddedAtUtc ?? DateTime.UtcNow,
            Title = titleBox.Text.Trim(),
            Edition = editionBox.Text.Trim(),
            ExecutablePath = platformManaged ? existing!.ExecutablePath : savedGamePath,
            Platform = savedPlatform,
            AppId = existing?.AppId,
            ApplicationUserModelId = existing?.ApplicationUserModelId,
            LaunchNamespace = existing?.LaunchNamespace,
            CatalogItemId = existing?.CatalogItemId,
            InstallLocation = platformManaged ? existing!.InstallLocation : Path.GetDirectoryName(savedGamePath),
            LauncherPath = launcherPathSaved,
            UseCommandShell = useCommandShell,
            LaunchArguments = platformManaged ? existing!.LaunchArguments : launchArgumentsBox.Text.Trim(),
            ArtworkPath = existing?.ArtworkPath,
            ArtworkSource = existing?.ArtworkSource
        };
    }

    private async Task SaveLibraryAsync()
    {
        try
        {
            await GameLibraryStore.SaveAsync(Games);
        }
        catch (Exception exception)
        {
            await ShowMessageAsync("Changes could not be saved", exception.Message);
        }
    }

    private async Task ShowMessageAsync(string title, string message)
    {
        ContentDialog dialog = new()
        {
            Title = title,
            Content = message,
            CloseButtonText = "Close",
            XamlRoot = XamlRoot
        };

        await dialog.ShowAsync();
    }

    private void RefreshVisibleGames()
    {
        string searchText = LibrarySearchBox.Text.Trim();
        IEnumerable<GameEntry> matchingGames = Games;

        if (!string.IsNullOrWhiteSpace(searchText))
        {
            matchingGames = matchingGames.Where(game =>
                game.Title.Contains(searchText, StringComparison.OrdinalIgnoreCase)
                || game.Edition.Contains(searchText, StringComparison.OrdinalIgnoreCase));
        }

        switch (_preferences.GameSortMode)
        {
            case "LatestAdditions":
                matchingGames = matchingGames.OrderByDescending(game => game.AddedAtUtc);
                break;
            case "Alphabetical":
                matchingGames = matchingGames.OrderBy(game => game.Title, StringComparer.OrdinalIgnoreCase);
                break;
            case "Custom":
                Dictionary<string, int> customOrder = new(StringComparer.Ordinal);
                for (int index = 0; index < _preferences.CustomGameOrder.Count; index++)
                {
                    customOrder[_preferences.CustomGameOrder[index]] = index;
                }

                matchingGames = matchingGames
                    .OrderBy(game => GetCustomOrderIndex(game, customOrder))
                    .ThenBy(game => Games.IndexOf(game));
                break;
            case "MostPlayed":
                // Play-count tracking is intentionally not implemented yet; retain library order.
                break;
            case "Platform":
                matchingGames = matchingGames.OrderBy(game => GetPlatformGroupOrder(GetPlatformGroupName(game)))
                    .ThenBy(game => game.Title, StringComparer.OrdinalIgnoreCase);
                break;
        }

        List<GameEntry> sortedGames = matchingGames.ToList();

        VisibleGames.Clear();
        foreach (GameEntry game in sortedGames)
        {
            VisibleGames.Add(game);
        }

        bool showPlatformGroups = string.Equals(_preferences.GameSortMode, "Platform", StringComparison.Ordinal);
        if (showPlatformGroups)
        {
            PlatformGroups.Clear();

            foreach (IGrouping<string, GameEntry> group in sortedGames
                         .GroupBy(GetPlatformGroupName)
                         .OrderBy(group => GetPlatformGroupOrder(group.Key)))
            {
                PlatformGroups.Add(new GameGroup(
                    group.Key,
                    group.OrderBy(game => game.Title, StringComparer.OrdinalIgnoreCase)));
            }

            PlatformGroupedGames.Source = PlatformGroups;
            GamesGrid.ItemsSource = PlatformGroupedGames.View;
        }
        else
        {
            GamesGrid.ItemsPanel = (ItemsPanelTemplate)Resources["LibraryTileItemsPanel"];
            GamesGrid.ItemsSource = VisibleGames;
        }

        bool allowCustomReordering = string.Equals(_preferences.GameSortMode, "Custom", StringComparison.Ordinal)
                                     && string.IsNullOrWhiteSpace(searchText);
        GamesGrid.CanDragItems = allowCustomReordering;
        GamesGrid.CanReorderItems = allowCustomReordering;
        GamesGrid.AllowDrop = allowCustomReordering;
        UpdateLibraryDisplay();
    }

    private static string GetPlatformGroupName(GameEntry game)
    {
        if (game.Platform.Equals("Steam", StringComparison.OrdinalIgnoreCase)
            || game.Platform.Equals("LuaTools", StringComparison.OrdinalIgnoreCase))
        {
            return "Steam";
        }

        if (game.Platform.Equals("Epic", StringComparison.OrdinalIgnoreCase))
        {
            return "Epic Games";
        }

        if (game.Platform.Equals("Xbox", StringComparison.OrdinalIgnoreCase))
        {
            return "Xbox";
        }

        if (game.Platform.Equals("Ryujinx", StringComparison.OrdinalIgnoreCase))
        {
            return "Ryujinx";
        }

        return "Other Games";
    }

    private static int GetPlatformGroupOrder(string groupName)
    {
        return groupName switch
        {
            "Steam" => 0,
            "Epic Games" => 1,
            "Xbox" => 2,
            "Ryujinx" => 3,
            _ => 4
        };
    }

    private static int GetCustomOrderIndex(GameEntry game, Dictionary<string, int> customOrder)
    {
        if (customOrder.TryGetValue(game.Id, out int index))
        {
            return index;
        }

        return int.MaxValue;
    }

    private void UpdateLibraryDisplay()
    {
        LibraryCountText.Text = Games.Count == 1 ? "1 game" : Games.Count + " games";
        bool hasVisibleGames = VisibleGames.Count > 0;

        GamesGrid.Visibility = hasVisibleGames ? Visibility.Visible : Visibility.Collapsed;
        EmptyState.Visibility = hasVisibleGames ? Visibility.Collapsed : Visibility.Visible;

        if (Games.Count == 0)
        {
            EmptyStateTitle.Text = "Your library is empty";
            EmptyStateDescription.Text = "Open the library menu to add a game or scan your installed games.";
        }
        else
        {
            EmptyStateTitle.Text = "No games found";
            EmptyStateDescription.Text = "Try a different search.";
        }

    }

    private bool IsGameIgnored(GameEntry game)
    {
        if (_preferences.IgnoredGames.Any(ignoredGame =>
                string.Equals(ignoredGame.Id, game.Id, StringComparison.Ordinal)
                || IsDuplicate(ignoredGame, game)))
        {
            return true;
        }

        bool isPlatformManaged = game.Platform.Equals("Steam", StringComparison.OrdinalIgnoreCase)
                                 || game.Platform.Equals("Epic", StringComparison.OrdinalIgnoreCase)
                                 || game.Platform.Equals("Xbox", StringComparison.OrdinalIgnoreCase);

        foreach (string ignoredPath in _preferences.IgnoredGamePaths)
        {
            if (!string.IsNullOrWhiteSpace(game.ExecutablePath)
                && SamePath(game.ExecutablePath, ignoredPath))
            {
                return true;
            }

            bool isIgnoredExecutable = Path.GetExtension(ignoredPath)
                .Equals(".exe", StringComparison.OrdinalIgnoreCase);

            if (isIgnoredExecutable
                && isPlatformManaged
                && IsFileInside(ignoredPath, game.InstallLocation))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsDuplicate(GameEntry existing, GameEntry candidate)
    {

        if (existing.UseCommandShell && candidate.UseCommandShell)
        {
            return string.Equals(existing.Title, candidate.Title, StringComparison.OrdinalIgnoreCase)
                   && string.Equals(existing.LaunchArguments, candidate.LaunchArguments, StringComparison.Ordinal);
        }

        if (!string.IsNullOrWhiteSpace(candidate.ApplicationUserModelId)
            && existing.Platform.Equals("Xbox", StringComparison.OrdinalIgnoreCase)
            && string.Equals(existing.ApplicationUserModelId, candidate.ApplicationUserModelId, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        bool existingIsSteamEntry = existing.Platform.Equals("Steam", StringComparison.OrdinalIgnoreCase)
                                     || existing.Platform.Equals("LuaTools", StringComparison.OrdinalIgnoreCase);
        bool candidateIsSteamEntry = candidate.Platform.Equals("Steam", StringComparison.OrdinalIgnoreCase)
                                     || candidate.Platform.Equals("LuaTools", StringComparison.OrdinalIgnoreCase);

        if (!string.IsNullOrWhiteSpace(candidate.AppId)
            && (string.Equals(existing.Platform, candidate.Platform, StringComparison.OrdinalIgnoreCase)
                || (existingIsSteamEntry && candidateIsSteamEntry))
            && string.Equals(existing.AppId, candidate.AppId, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (SamePath(existing.ExecutablePath, candidate.ExecutablePath))
        {
            return true;
        }

        bool existingIsPlatformManaged = existing.Platform.Equals("Steam", StringComparison.OrdinalIgnoreCase)
                                         || existing.Platform.Equals("Epic", StringComparison.OrdinalIgnoreCase)
                                         || existing.Platform.Equals("Xbox", StringComparison.OrdinalIgnoreCase);

        bool candidateIsPlatformManaged = candidate.Platform.Equals("Steam", StringComparison.OrdinalIgnoreCase)
                                          || candidate.Platform.Equals("Epic", StringComparison.OrdinalIgnoreCase)
                                          || candidate.Platform.Equals("Xbox", StringComparison.OrdinalIgnoreCase);

        if (existingIsPlatformManaged && IsFileInside(candidate.ExecutablePath, existing.InstallLocation))
        {
            return true;
        }

        if (candidateIsPlatformManaged && IsFileInside(existing.ExecutablePath, candidate.InstallLocation))
        {
            return true;
        }

        return false;
    }

    private static bool SamePath(string first, string second)
    {
        if (string.IsNullOrWhiteSpace(first) || string.IsNullOrWhiteSpace(second))
        {
            return false;
        }

        try
        {
            return string.Equals(
                Path.GetFullPath(first).TrimEnd(Path.DirectorySeparatorChar),
                Path.GetFullPath(second).TrimEnd(Path.DirectorySeparatorChar),
                StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return string.Equals(first, second, StringComparison.OrdinalIgnoreCase);
        }
    }

    private static bool IsFileInside(string filePath, string? directoryPath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || string.IsNullOrWhiteSpace(directoryPath))
        {
            return false;
        }

        try
        {
            string fullFilePath = Path.GetFullPath(filePath);
            string fullDirectoryPath = Path.GetFullPath(directoryPath)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                + Path.DirectorySeparatorChar;

            return fullFilePath.StartsWith(fullDirectoryPath, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private void Artwork_Loaded(object sender, RoutedEventArgs e)
    {
        if (sender is not Microsoft.UI.Xaml.Controls.Image image)
        {
            return;
        }

        image.DataContextChanged -= Artwork_DataContextChanged;
        image.DataContextChanged += Artwork_DataContextChanged;
        _ = LoadArtworkAsync(image);
    }

    private void Artwork_DataContextChanged(FrameworkElement sender, Microsoft.UI.Xaml.DataContextChangedEventArgs args)
    {
        if (sender is Microsoft.UI.Xaml.Controls.Image image)
        {
            _ = LoadArtworkAsync(image);
        }
    }

    private static async Task LoadArtworkAsync(Microsoft.UI.Xaml.Controls.Image image)
    {
        SetArtworkFallback(image, true);
        image.Source = null;

        if (image.DataContext is not GameEntry game)
        {
            return;
        }

        try
        {
            if (!string.IsNullOrWhiteSpace(game.ArtworkPath) && File.Exists(game.ArtworkPath))
            {
                StorageFile artworkFile = await StorageFile.GetFileFromPathAsync(game.ArtworkPath);
                using Windows.Storage.Streams.IRandomAccessStream artworkStream = await artworkFile.OpenReadAsync();

                BitmapImage artworkBitmap = new();
                await artworkBitmap.SetSourceAsync(artworkStream);

                if (!ReferenceEquals(image.DataContext, game))
                {
                    return;
                }

                image.Source = artworkBitmap;
                SetArtworkFallback(image, false);
                return;
            }

            if (string.IsNullOrWhiteSpace(game.ExecutablePath)
                || !game.ExecutablePath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                || !File.Exists(game.ExecutablePath))
            {
                return;
            }

            StorageFile executableFile = await StorageFile.GetFileFromPathAsync(game.ExecutablePath);
            StorageItemThumbnail? thumbnail = await executableFile.GetThumbnailAsync(ThumbnailMode.SingleItem, 256);

            if (thumbnail is null || thumbnail.Size == 0)
            {
                return;
            }

            using (thumbnail)
            {
                BitmapImage bitmap = new();
                await bitmap.SetSourceAsync(thumbnail);

                if (!ReferenceEquals(image.DataContext, game))
                {
                    return;
                }

                image.Source = bitmap;
                SetArtworkFallback(image, false);
            }
        }
        catch
        {
            // If a cached image or executable icon is unavailable, retain the built-in fallback.
        }
    }

    private static void SetArtworkFallback(Microsoft.UI.Xaml.Controls.Image image, bool visible)
    {
        if (image.Parent is not Grid grid)
        {
            return;
        }

        foreach (UIElement child in grid.Children)
        {
            if (child is FontIcon fallback)
            {
                fallback.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            }
        }
    }
}
