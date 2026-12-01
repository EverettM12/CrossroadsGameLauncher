using System.Collections.ObjectModel;
using System.IO;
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

    private AppPreferences _preferences = new();
    private bool _hasLoaded;

    public MainPage()
    {
        InitializeComponent();
        UpdateLibraryDisplay();
        Loaded += MainPage_Loaded;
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

            if (_preferences.HasDismissedWelcomeHeader)
            {
                WelcomeHeader.Visibility = Visibility.Collapsed;
            }

            List<GameEntry> savedGames = await GameLibraryStore.LoadAsync();

            foreach (GameEntry game in savedGames)
            {
                Games.Add(game);
            }

            RefreshVisibleGames();

            if (ArtworkService.HasConfiguredProvider)
            {
                _ = CacheMissingArtworkAsync(Games.ToList());
            }
        }
        catch (Exception exception)
        {
            await ShowMessageAsync("Library could not be loaded", exception.Message);
        }
    }

    private void LibrarySearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(LibrarySearchBox.Text))
        {
            DismissWelcomeHeader();
        }

        RefreshVisibleGames();
    }

    private void DismissWelcomeHeader()
    {
        if (_preferences.HasDismissedWelcomeHeader)
        {
            return;
        }

        _preferences.HasDismissedWelcomeHeader = true;
        WelcomeHeader.Visibility = Visibility.Collapsed;
        _ = SavePreferencesAsync();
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
        DismissWelcomeHeader();

        GameEntry? game = await ShowGameDialogAsync();

        if (game is null)
        {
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
        _ = CacheMissingArtworkAsync(new List<GameEntry> { game });
    }

    private async void ScanButton_Click(object sender, RoutedEventArgs e)
    {
        DismissWelcomeHeader();
        await RunScanAsync(GameDiscovery.DiscoverInstalledGames, "Steam and Epic");
    }

    private async void ScanFolderButton_Click(object sender, RoutedEventArgs e)
    {
        DismissWelcomeHeader();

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

            string folderPath = folder.Path;
            await RunScanAsync(() => GameDiscovery.DiscoverFolder(folderPath), "folder");
        }
        catch (Exception exception)
        {
            await ShowMessageAsync("Folder scan failed", exception.Message);
        }
    }

    private async Task RunScanAsync(Func<List<GameEntry>> scanAction, string sourceName)
    {
        MenuButton.IsEnabled = false;
        ScanProgress.IsActive = true;
        StatusText.Text = "Scanning " + sourceName + "…";

        try
        {
            List<GameEntry> discoveredGames = await Task.Run(scanAction);
            int addedCount = 0;
            List<GameEntry> addedGames = [];

            foreach (GameEntry discovered in discoveredGames)
            {
                if (discovered.Platform.Equals("Ryujinx", StringComparison.OrdinalIgnoreCase)
                    && string.IsNullOrWhiteSpace(discovered.LauncherPath))
                {
                    discovered.LauncherPath = _preferences.RyujinxExecutablePath;
                }

                if (Games.Any(existing => IsDuplicate(existing, discovered)))
                {
                    continue;
                }

                Games.Add(discovered);
                addedGames.Add(discovered);
                addedCount++;
            }

            if (addedCount > 0)
            {
                RefreshVisibleGames();
                await SaveLibraryAsync();
            }

            StatusText.Text = "Added " + addedCount + " of " + discoveredGames.Count + " discovered games.";

            if (addedGames.Count > 0)
            {
                _ = CacheMissingArtworkAsync(addedGames);
            }

            await ShowMessageAsync(
                "Scan complete",
                "Discovered " + discoveredGames.Count + " games. Added " + addedCount + " to your library.");
        }
        catch (Exception exception)
        {
            StatusText.Text = "Scan could not be completed.";
            await ShowMessageAsync("Game scan failed", exception.Message);
        }
        finally
        {
            MenuButton.IsEnabled = true;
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
            StatusText.Text = "Ryujinx path saved.";
        }
        catch (Exception exception)
        {
            await ShowMessageAsync("Ryujinx path could not be set", exception.Message);
        }
    }

    private async void ConfigureArtworkButton_Click(object sender, RoutedEventArgs e)
    {
        TextBox igdbClientIdBox = new()
        {
            Header = "Twitch Client ID",
            Text = ArtworkService.GetIgdbClientId() ?? "",
            PlaceholderText = "Optional"
        };

        PasswordBox igdbClientSecretBox = new()
        {
            Header = "Twitch Client Secret",
            Password = ArtworkService.GetIgdbClientSecret() ?? "",
            PlaceholderText = "Optional"
        };

        PasswordBox steamGridDbKeyBox = new()
        {
            Header = "SteamGridDB API Key",
            Password = ArtworkService.GetSteamGridDbKey() ?? "",
            PlaceholderText = "Optional"
        };

        TextBlock description = new()
        {
            Text = "SteamGridDB is checked first. IGDB is used as a fallback. Add either provider or both. Credentials are stored in Windows Credential Locker; they are not written to the game library file.",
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
        content.Children.Add(steamGridDbKeyBox);
        content.Children.Add(igdbClientIdBox);
        content.Children.Add(igdbClientSecretBox);

        ContentDialog dialog = new()
        {
            Title = "Artwork API Settings",
            Content = content,
            PrimaryButtonText = "Save",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = XamlRoot
        };

        dialog.PrimaryButtonClick += (_, args) =>
        {
            bool hasClientId = !string.IsNullOrWhiteSpace(igdbClientIdBox.Text);
            bool hasClientSecret = !string.IsNullOrWhiteSpace(igdbClientSecretBox.Password);

            if (hasClientId != hasClientSecret)
            {
                description.Text = "Enter both Twitch fields for IGDB, or leave both blank.";
                args.Cancel = true;
            }
        };

        ContentDialogResult result = await dialog.ShowAsync();

        if (result != ContentDialogResult.Primary)
        {
            return;
        }

        ArtworkService.SaveCredentials(
            steamGridDbKeyBox.Password,
            igdbClientIdBox.Text,
            igdbClientSecretBox.Password);

        StatusText.Text = "Artwork settings saved.";

        if (ArtworkService.HasConfiguredProvider)
        {
            _ = CacheMissingArtworkAsync(Games.ToList());
        }
    }

    private async void GameTile_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement element || element.DataContext is not GameEntry game)
        {
            return;
        }

        try
        {
            await GameLauncher.LaunchAsync(game);
            App.MainWindow?.Minimize();
        }
        catch (Exception exception)
        {
            await ShowMessageAsync("Couldn't launch " + game.Title, exception.Message);
        }
    }

    private void GameTile_RightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        if (sender is not FrameworkElement element || element.DataContext is not GameEntry game)
        {
            return;
        }

        MenuFlyout flyout = new();

        MenuFlyoutItem findArtworkItem = new()
        {
            Text = "Find Artwork Online",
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

        findArtworkItem.Click += FindArtworkMenuItem_Click;
        customImageItem.Click += CustomImageMenuItem_Click;
        editItem.Click += EditGameMenuItem_Click;
        removeItem.Click += RemoveGameMenuItem_Click;

        flyout.Items.Add(findArtworkItem);
        flyout.Items.Add(customImageItem);
        flyout.Items.Add(new MenuFlyoutSeparator());
        flyout.Items.Add(editItem);
        flyout.Items.Add(removeItem);

        flyout.ShowAt(element, e.GetPosition(element));
        e.Handled = true;
    }

    private async void FindArtworkMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuFlyoutItem menuItem || menuItem.Tag is not GameEntry game)
        {
            return;
        }

        await DownloadArtworkForGameAsync(game, true);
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

    private async Task DownloadArtworkForGameAsync(GameEntry game, bool replaceExisting)
    {
        if (!ArtworkService.HasConfiguredProvider)
        {
            await ShowMessageAsync(
                "Artwork services are not configured",
                "Open the library menu and choose Artwork API Settings to add a SteamGridDB key or IGDB Twitch application credentials.");
            return;
        }

        StatusText.Text = "Finding artwork for " + game.Title + "…";
        ScanProgress.IsActive = true;

        try
        {
            ArtworkResult? result = await ArtworkService.CacheArtworkAsync(game, replaceExisting);

            if (result is null)
            {
                await ShowMessageAsync(
                    "No artwork found",
                    "No exact match with available cover artwork was found. You can set a custom image from your computer.");
                return;
            }

            game.ArtworkPath = result.Path;
            game.ArtworkSource = result.Source;
            RefreshVisibleGames();
            await SaveLibraryAsync();
            StatusText.Text = "Artwork saved from " + result.Source + ".";
        }
        catch (Exception exception)
        {
            await ShowMessageAsync("Artwork could not be downloaded", exception.Message);
        }
        finally
        {
            ScanProgress.IsActive = false;
        }
    }

    private async Task CacheMissingArtworkAsync(IEnumerable<GameEntry> gamesToCheck)
    {
        if (!ArtworkService.HasConfiguredProvider)
        {
            return;
        }

        foreach (GameEntry game in gamesToCheck)
        {
            if (string.Equals(game.ArtworkSource, "Custom", StringComparison.OrdinalIgnoreCase)
                || (!string.IsNullOrWhiteSpace(game.ArtworkPath) && File.Exists(game.ArtworkPath)))
            {
                continue;
            }

            try
            {
                ArtworkResult? result = await ArtworkService.CacheArtworkAsync(game);

                if (result is null)
                {
                    continue;
                }

                game.ArtworkPath = result.Path;
                game.ArtworkSource = result.Source;

                RefreshVisibleGames();
                await SaveLibraryAsync();
            }
            catch
            {
                // Missing or unavailable provider artwork should not affect the library.
            }
        }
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

            if (string.IsNullOrWhiteSpace(edited.ArtworkPath)
                || !File.Exists(edited.ArtworkPath))
            {
                _ = CacheMissingArtworkAsync(new List<GameEntry> { edited });
            }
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
            Content = "This only removes the entry from Crossroads. It will not uninstall or delete the actual game.",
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
                                   || existing.Platform.Equals("Epic", StringComparison.OrdinalIgnoreCase));

        TextBox titleBox = new()
        {
            Header = "Game title",
            PlaceholderText = "Enter a game title",
            Text = existing?.Title ?? ""
        };

        TextBox gameFileBox = new()
        {
            Header = "Game file",
            PlaceholderText = "Select an .exe or .xci file",
            Text = existing?.ExecutablePath ?? "",
            IsReadOnly = true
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
            Text = "Ryujinx will be started with the selected XCI file and --fullscreen.",
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["SecondaryTextBrush"]
        };

        TextBlock errorText = new()
        {
            Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["ErrorBrush"],
            TextWrapping = TextWrapping.Wrap
        };

        Grid gameFileRow = new()
        {
            ColumnSpacing = 10
        };
        gameFileRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        gameFileRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        gameFileRow.Children.Add(gameFileBox);
        Grid.SetColumn(browseGameButton, 1);
        gameFileRow.Children.Add(browseGameButton);

        Grid launcherPathRow = new()
        {
            ColumnSpacing = 10
        };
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
            Width = 430
        };

        content.Children.Add(titleBox);
        content.Children.Add(gameFileRow);
        content.Children.Add(launcherSection);
        content.Children.Add(errorText);

        if (platformManaged)
        {
            gameFileRow.Visibility = Visibility.Collapsed;
        }
        else
        {
            string existingExtension = Path.GetExtension(existing?.ExecutablePath ?? "");
            launcherSection.Visibility = existingExtension.Equals(".xci", StringComparison.OrdinalIgnoreCase)
                ? Visibility.Visible
                : Visibility.Collapsed;
        }

        ContentDialog dialog = new()
        {
            Title = existing is null ? "Add Game" : "Edit Game",
            Content = content,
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
                    launcherSection.Visibility = isXci ? Visibility.Visible : Visibility.Collapsed;

                    if (isXci && string.IsNullOrWhiteSpace(launcherPathBox.Text))
                    {
                        launcherPathBox.Text = _preferences.RyujinxExecutablePath;
                    }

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

            if (!platformManaged)
            {
                if (string.IsNullOrWhiteSpace(gameFilePath) || !File.Exists(gameFilePath) || (!isExe && !isXci))
                {
                    errorText.Text = "Choose an existing .exe or .xci game file.";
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

        string savedGamePath = platformManaged ? existing!.ExecutablePath : gameFileBox.Text.Trim();
        string savedExtension = Path.GetExtension(savedGamePath);
        bool savedIsXci = savedExtension.Equals(".xci", StringComparison.OrdinalIgnoreCase);

        string savedPlatform;

        if (existing is not null && platformManaged)
        {
            savedPlatform = existing.Platform;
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
            Title = titleBox.Text.Trim(),
            ExecutablePath = savedGamePath,
            Platform = savedPlatform,
            AppId = existing?.AppId,
            LaunchNamespace = existing?.LaunchNamespace,
            CatalogItemId = existing?.CatalogItemId,
            InstallLocation = platformManaged
                ? existing!.InstallLocation
                : Path.GetDirectoryName(savedGamePath),
            LauncherPath = launcherPathSaved,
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

        VisibleGames.Clear();

        IEnumerable<GameEntry> matchingGames = Games;

        if (!string.IsNullOrWhiteSpace(searchText))
        {
            matchingGames = matchingGames.Where(game =>
                game.Title.Contains(searchText, StringComparison.OrdinalIgnoreCase));
        }

        foreach (GameEntry game in matchingGames)
        {
            VisibleGames.Add(game);
        }

        UpdateLibraryDisplay();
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
            EmptyStateDescription.Text = "Open the menu to add a game or scan your installed games.";
        }
        else
        {
            EmptyStateTitle.Text = "No games found";
            EmptyStateDescription.Text = "Try a different search.";
        }
    }

    private static bool IsDuplicate(GameEntry existing, GameEntry candidate)
    {
        if (!string.IsNullOrWhiteSpace(candidate.AppId)
            && string.Equals(existing.Platform, candidate.Platform, StringComparison.OrdinalIgnoreCase)
            && string.Equals(existing.AppId, candidate.AppId, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (SamePath(existing.ExecutablePath, candidate.ExecutablePath))
        {
            return true;
        }

        bool existingIsPlatformManaged = existing.Platform.Equals("Steam", StringComparison.OrdinalIgnoreCase)
                                         || existing.Platform.Equals("Epic", StringComparison.OrdinalIgnoreCase);

        bool candidateIsPlatformManaged = candidate.Platform.Equals("Steam", StringComparison.OrdinalIgnoreCase)
                                          || candidate.Platform.Equals("Epic", StringComparison.OrdinalIgnoreCase);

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
