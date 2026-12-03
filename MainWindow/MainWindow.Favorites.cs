using MessagePack;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using WinUI3Localizer;

namespace FluentBrowser;

[MessagePackObject]
public sealed class FavoriteWebsite : INotifyPropertyChanged
{
    private string _name = string.Empty;
    private string _url = string.Empty;
    private ImageSource? _favicon;
    private ImageSource? _favicon32;
    private bool _isFolder;

    [Key(0)]
    public string Name
    {
        get => _name;
        set
        {
            if (_name == value)
                return;

            _name = value;
            PropertyChanged?.Invoke(
                this,
                new PropertyChangedEventArgs(nameof(Name)));
        }
    }

    [Key(1)]
    public string Url
    {
        get => _url;
        set
        {
            if (_url == value)
                return;

            _url = value;
            PropertyChanged?.Invoke(
                this,
                new PropertyChangedEventArgs(nameof(Url)));
        }
    }

    [Key(2)]
    public bool IsFolder
    {
        get => _isFolder;
        set
        {
            if (_isFolder == value)
                return;

            _isFolder = value;
            PropertyChanged?.Invoke(
                this,
                new PropertyChangedEventArgs(nameof(IsFolder)));

            PropertyChanged?.Invoke(
                this,
                new PropertyChangedEventArgs(nameof(IsWebsite)));
        }
    }

    // i hate winui
    [IgnoreMember]
    [JsonIgnore]
    public bool IsWebsite => !IsFolder;

    [JsonIgnore]
    [IgnoreMember]
    public ImageSource? Favicon
    {
        get => _favicon;
        set
        {
            if (ReferenceEquals(_favicon, value))
                return;

            _favicon = value;
            PropertyChanged?.Invoke(
                this,
                new PropertyChangedEventArgs(nameof(Favicon)));
        }
    }

    [JsonIgnore]
    [IgnoreMember]
    public ImageSource? Favicon32
    {
        get => _favicon32;
        set
        {
            if (ReferenceEquals(_favicon32, value))
                return;

            _favicon32 = value;
            PropertyChanged?.Invoke(
                this,
                new PropertyChangedEventArgs(nameof(Favicon32)));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}

public sealed partial class MainWindow
{
    private const string FavoritesSettingKey = "Favorites";
    private string FavoritesFile =>
        AppDataPaths.DataFile("Favorites.msgpack");

    public bool AreFavoritesEnabled { get; set; } = true;

    public ObservableCollection<FavoriteWebsite> Favorites { get; } = [];

    private void LoadFavorites()
    {
        string path = FavoritesFile;

        if (File.Exists(path))
        {
            try
            {
                List<FavoriteWebsite>? favorites =
                    MessagePackSerializer.Deserialize<List<FavoriteWebsite>>(
                        File.ReadAllBytes(path),
                        MessagePackData.Options);

                if (favorites is not null)
                {
                    AddLoadedFavorites(favorites);
                    _settings.Values.Remove(FavoritesSettingKey);
                    return;
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine(
                    $"Failed to load favorites: {ex}");
            }
        }

        if (_settings.Values[FavoritesSettingKey] is not string json ||
            string.IsNullOrWhiteSpace(json))
        {
            return;
        }

        try
        {
            List<FavoriteWebsite>? favorites =
                JsonSerializer.Deserialize<List<FavoriteWebsite>>(json);

            if (favorites is null)
                return;

            AddLoadedFavorites(favorites);
            SaveFavorites();
        }
        catch (JsonException ex)
        {
            System.Diagnostics.Debug.WriteLine(
                $"failed to migrate favorites: {ex}");
        }
    }

    private void AddLoadedFavorites(
        IEnumerable<FavoriteWebsite> favorites)
    {
        foreach (FavoriteWebsite? favorite in favorites)
        {
            if (favorite is not null &&
                !string.IsNullOrWhiteSpace(favorite.Name) &&
                TryCreateAddressUri(favorite.Url, out Uri? uri) &&
                uri is not null)
            {
                favorite.Url = uri.AbsoluteUri;
                Favorites.Add(favorite);
            }
        }
    }

    private void SaveFavorites()
    {
        string path = FavoritesFile;
        string temporaryPath = path + ".tmp";

        try
        {
            byte[] data = MessagePackSerializer.Serialize(
                Favorites.ToList(),
                MessagePackData.Options);

            File.WriteAllBytes(temporaryPath, data);
            File.Move(temporaryPath, path, overwrite: true);

            _settings.Values.Remove(FavoritesSettingKey);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(
                $"failed to save favorites: {ex}");
        }
    }

    private void FavoritedWebsite_Click(
        object sender,
        RoutedEventArgs e)
    {
        if (sender is not Button button ||
            button.DataContext is not FavoriteWebsite favorite ||
            SelectedTab is not BrowserTab tab ||
            !Uri.TryCreate(
                favorite.Url,
                UriKind.Absolute,
                out Uri? uri))
        {
            return;
        }

        Navigate(tab, uri);
    }

    private void FavoritesListView_DragItemsStarting(
        ListViewBase sender,
        DragItemsStartingEventArgs args)
    {
        if (!_isCustomizingToolbar)
            args.Cancel = true;
    }

    private void RemoveFavorite_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuFlyoutItem { DataContext: FavoriteWebsite favorite })
        {
            Favorites.Remove(favorite);
            SaveFavorites();
        }
    }

    private async void EditFavorite_Click(
        object sender,
        RoutedEventArgs e)
    {
        if (sender is not MenuFlyoutItem
            {
                DataContext: FavoriteWebsite favorite
            })
        {
            return;
        }

        var nameTextBox = new TextBox
        {
            Header = LocalizerExtensions.GetLocalizedString("Name"),
            Text = favorite.Name,
            PlaceholderText = favorite.Name
        };

        var urlTextBox = new TextBox
        {
            Header = "URL",
            Text = favorite.Url,
            TextWrapping = TextWrapping.Wrap,
            AcceptsReturn = true,
            PlaceholderText = favorite.Url
        };

        var content = new StackPanel
        {
            Spacing = 12,
            Children =
        {
            nameTextBox,
            urlTextBox
        }
        };

        var dialog = new ContentDialog
        {
            Title = LocalizerExtensions.GetLocalizedString("EditFavoriteTitle"),
            Content = content,
            PrimaryButtonText = LocalizerExtensions.GetLocalizedString("SaveButton"),
            CloseButtonText = LocalizerExtensions.GetLocalizedString("Cancel"),
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = MainTabView.XamlRoot,
            Style = (Style)Application.Current.Resources[
                "FixedContentDialogStyle"]
        };

        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
            return;

        string name = string.IsNullOrWhiteSpace(nameTextBox.Text)
            ? favorite.Name
            : nameTextBox.Text.Trim();

        string url = urlTextBox.Text.Trim();

        if (!TryCreateAddressUri(url, out Uri? uri) || uri is null)
            return;

        bool urlChanged = !string.Equals(
            favorite.Url,
            uri.AbsoluteUri,
            StringComparison.Ordinal);

        favorite.Name = name;

        if (urlChanged)
        {
            favorite.Url = uri.AbsoluteUri;
            favorite.Favicon = null;
            favorite.Favicon32 = null;

            _ = LoadFavoriteFaviconAsync(favorite);
        }

        SaveFavorites();
    }

    private void Favorites_CollectionChanged(
        object? sender,
        System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
    {
        if (e.NewItems is null)
            return;

        foreach (var item in e.NewItems)
        {
            if (item is FavoriteWebsite favorite &&
                (favorite.Favicon is null || favorite.Favicon32 is null))
            {
                _ = LoadFavoriteFaviconAsync(favorite);
            }
        }
    }

    private async Task LoadFavoriteFaviconAsync(FavoriteWebsite favorite)
    {
        string favoriteUrl = favorite.Url;

        if (!Uri.TryCreate(
                favoriteUrl,
                UriKind.Absolute,
                out Uri? uri))
        {
            return;
        }

        try
        {
            Task<BitmapImage?> favicon16Task = GetSuggestionFaviconAsync(uri);
            Task<BitmapImage?> favicon32Task = GetFavoriteFavicon32Async(uri);

            await Task.WhenAll(favicon16Task, favicon32Task);

            if (!Favorites.Contains(favorite) ||
                !string.Equals(
                    favorite.Url,
                    favoriteUrl,
                    StringComparison.Ordinal))
            {
                return;
            }

            BitmapImage? favicon16 = await favicon16Task;
            BitmapImage? favicon32 = await favicon32Task;

            if (favicon16 is not null)
                favorite.Favicon = favicon16;

            favorite.Favicon32 = favicon32 ?? favicon16;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(
                $"Failed to load favorite favicons: {ex}");
        }
    }
}
