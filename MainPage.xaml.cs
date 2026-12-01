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
            List<GameEntry> savedGames = await GameLibraryStore.LoadAsync();

            foreach (GameEntry game in savedGames)
            {
                Games.Add(game);
            }

            UpdateLibraryDisplay();
        }
        catch (Exception exception)
        {
            await ShowMessageAsync("Library could not be loaded", exception.Message);
        }
    }

    private async void AddGameButton_Click(object sender, RoutedEventArgs e)
    {
        GameEntry? game = await ShowGameDialogAsync();

        if (game is null)
        {
            return;
        }

        if (Games.Any(existing => IsDuplicate(existing, game)))
        {
            await ShowMessageAsync("Game already in your library", "That game or executable is already in Crossroads.");
            return;
        }

        Games.Add(game);
        UpdateLibraryDisplay();
        await SaveLibraryAsync();
    }

    private async void ScanButton_Click(object sender, RoutedEventArgs e)
    {
        ScanButton.IsEnabled = false;
        AddGameButton.IsEnabled = false;
        ScanProgress.IsActive = true;
        StatusText.Text = "Scanning installed games…";

        try
        {
            List<GameEntry> discoveredGames = await Task.Run(GameDiscovery.DiscoverInstalledGames);
            int addedCount = 0;

            foreach (GameEntry discovered in discoveredGames)
            {
                if (Games.Any(existing => IsDuplicate(existing, discovered)))
                {
                    continue;
                }

                Games.Add(discovered);
                addedCount++;
            }

            if (addedCount > 0)
            {
                await SaveLibraryAsync();
            }

            UpdateLibraryDisplay();
            StatusText.Text = $"Added {addedCount} of {discoveredGames.Count} discovered games.";
            await ShowMessageAsync(
                "Scan complete",
                $"Discovered {discoveredGames.Count} installed games. Added {addedCount} to your library.");
        }
        catch (Exception exception)
        {
            StatusText.Text = "Scan could not be completed.";
            await ShowMessageAsync("Game scan failed", exception.Message);
        }
        finally
        {
            ScanButton.IsEnabled = true;
            AddGameButton.IsEnabled = true;
            ScanProgress.IsActive = false;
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
            await ShowMessageAsync($"Couldn't launch {game.Title}", exception.Message);
        }
    }

    private void GameTile_RightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        if (sender is not FrameworkElement element || element.DataContext is not GameEntry game)
        {
            return;
        }

        MenuFlyout flyout = new();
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

        editItem.Click += EditGameMenuItem_Click;
        removeItem.Click += RemoveGameMenuItem_Click;
        flyout.Items.Add(editItem);
        flyout.Items.Add(removeItem);
        flyout.ShowAt(element, e.GetPosition(element));
        e.Handled = true;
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
            await ShowMessageAsync("Game already in your library", "That game or executable belongs to another entry in Crossroads.");
            return;
        }

        int index = Games.IndexOf(existing);

        if (index >= 0)
        {
            Games[index] = edited;
            UpdateLibraryDisplay();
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
            Title = $"Remove {game.Title}?",
            Content = "This only removes the entry from Crossroads. The installed game will not be changed.",
            PrimaryButtonText = "Remove",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = XamlRoot
        };

        ContentDialogResult result = await dialog.ShowAsync();

        if (result == ContentDialogResult.Primary)
        {
            Games.Remove(game);
            UpdateLibraryDisplay();
            await SaveLibraryAsync();
        }
    }

    private async Task<GameEntry?> ShowGameDialogAsync(GameEntry? existing = null)
    {
        TextBox titleBox = new()
        {
            Header = "Game title",
            PlaceholderText = "Enter a game title",
            Text = existing?.Title ?? ""
        };

        TextBox executableBox = new()
        {
            Header = "Executable",
            PlaceholderText = "Select the game's .exe file",
            Text = existing?.ExecutablePath ?? "",
            IsReadOnly = true
        };

        TextBlock errorText = new()
        {
            Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["ErrorBrush"],
            TextWrapping = TextWrapping.Wrap
        };

        Button browseButton = new()
        {
            Content = "Browse",
            Padding = new Thickness(15, 8, 15, 8),
            VerticalAlignment = VerticalAlignment.Bottom
        };

        Grid executableRow = new()
        {
            ColumnSpacing = 10
        };
        executableRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        executableRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        executableRow.Children.Add(executableBox);
        Grid.SetColumn(browseButton, 1);
        executableRow.Children.Add(browseButton);

        StackPanel content = new()
        {
            Spacing = 14,
            Width = 410
        };
        content.Children.Add(titleBox);
        content.Children.Add(executableRow);
        content.Children.Add(errorText);

        ContentDialog dialog = new()
        {
            Title = existing is null ? "Add Game" : "Edit Game",
            Content = content,
            PrimaryButtonText = "Save",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = XamlRoot
        };

        browseButton.Click += async (_, _) =>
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
                    executableBox.Text = file.Path;
                    errorText.Text = "";
                }
            }
            catch (Exception exception)
            {
                errorText.Text = $"The file picker could not be opened. {exception.Message}";
            }
        };

        dialog.PrimaryButtonClick += (_, args) =>
        {
            string title = titleBox.Text.Trim();
            string executablePath = executableBox.Text.Trim();
            bool executableRequired = existing is null || existing.Platform == "Manual";

            if (string.IsNullOrWhiteSpace(title))
            {
                errorText.Text = "Enter a title for this game.";
                args.Cancel = true;
                return;
            }

            if (string.IsNullOrWhiteSpace(executablePath))
            {
                if (executableRequired)
                {
                    errorText.Text = "Select the game's executable file.";
                    args.Cancel = true;
                    return;
                }
            }
            else if (!string.Equals(Path.GetExtension(executablePath), ".exe", StringComparison.OrdinalIgnoreCase)
                     || !File.Exists(executablePath))
            {
                errorText.Text = "That executable could not be found. Select an existing .exe file.";
                args.Cancel = true;
                return;
            }
        };

        ContentDialogResult result = await dialog.ShowAsync();

        if (result != ContentDialogResult.Primary)
        {
            return null;
        }

        string executablePath = executableBox.Text.Trim();
        string? installLocation = existing is not null && existing.Platform != "Manual"
            ? existing.InstallLocation
            : Path.GetDirectoryName(executablePath);

        return new GameEntry
        {
            Id = existing?.Id ?? Guid.NewGuid().ToString("N"),
            Title = titleBox.Text.Trim(),
            ExecutablePath = executablePath,
            Platform = existing?.Platform ?? "Manual",
            AppId = existing?.AppId,
            LaunchNamespace = existing?.LaunchNamespace,
            CatalogItemId = existing?.CatalogItemId,
            InstallLocation = installLocation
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

    private void UpdateLibraryDisplay()
    {
        LibraryCountText.Text = Games.Count == 1 ? "1 game" : $"{Games.Count} games";
        bool hasGames = Games.Count > 0;
        GamesGrid.Visibility = hasGames ? Visibility.Visible : Visibility.Collapsed;
        EmptyState.Visibility = hasGames ? Visibility.Collapsed : Visibility.Visible;
    }

    private static bool IsDuplicate(GameEntry existing, GameEntry candidate)
    {
        if (!string.IsNullOrWhiteSpace(candidate.AppId)
            && string.Equals(existing.Platform, candidate.Platform, StringComparison.OrdinalIgnoreCase)
            && string.Equals(existing.AppId, candidate.AppId, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (SameExecutable(existing.ExecutablePath, candidate.ExecutablePath)
            || SameExecutable(existing.InstallLocation ?? "", candidate.InstallLocation ?? ""))
        {
            return true;
        }

        return IsFileInside(existing.ExecutablePath, candidate.InstallLocation)
               || IsFileInside(candidate.ExecutablePath, existing.InstallLocation);
    }

    private static bool SameExecutable(string first, string second)
    {
        if (string.IsNullOrWhiteSpace(first) || string.IsNullOrWhiteSpace(second))
        {
            return false;
        }

        try
        {
            string firstPath = Path.GetFullPath(first).TrimEnd(Path.DirectorySeparatorChar);
            string secondPath = Path.GetFullPath(second).TrimEnd(Path.DirectorySeparatorChar);
            return string.Equals(firstPath, secondPath, StringComparison.OrdinalIgnoreCase);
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
        if (image.Parent is Grid grid)
        {
            foreach (UIElement child in grid.Children)
            {
                if (child is FontIcon fallback)
                {
                    fallback.Visibility = Visibility.Visible;
                }
            }
        }

        image.Source = null;

        if (image.DataContext is not GameEntry game || string.IsNullOrWhiteSpace(game.ExecutablePath))
        {
            return;
        }

        try
        {
            StorageFile file = await StorageFile.GetFileFromPathAsync(game.ExecutablePath);
            StorageItemThumbnail? thumbnail = await file.GetThumbnailAsync(ThumbnailMode.SingleItem, 256);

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

                if (image.Parent is Grid parentGrid)
                {
                    foreach (UIElement child in parentGrid.Children)
                    {
                        if (child is FontIcon fallback)
                        {
                            fallback.Visibility = Visibility.Collapsed;
                        }
                    }
                }
            }
        }
        catch
        {
            // A missing or unsupported executable icon is represented by the built-in fallback.
        }
    }
}
