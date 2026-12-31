using FluentBrowser.Shared;

using MessagePack;

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Markup;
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

using Windows.ApplicationModel.DataTransfer;

using WinUI3Localizer;

namespace FluentBrowser;

public sealed partial class MainWindow
{
    private const string FavoritesSettingKey = "Favorites";
    private string FavoritesFile =>
        Paths.DataFile("Favorites.msgpack");

    public bool AreFavoritesEnabled { get; set; } = true;

    public ObservableCollection<FavoriteWebsite> Favorites { get; } = [];

    private const string FavoriteDragFormat = "FluentBrowser/Favorite";

    private FavoriteWebsite? _draggedFavorite;
    private FavoriteWebsite? _dropTargetFolder;
    private bool _draggedFavoriteFromListView;
    private bool _favoritesWereReorderedDuringDrag;

    private enum FavoriteDropPosition
    {
        None,
        Before,
        After,
        Into
    }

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
            if (favorite is not null && NormalizeFavorite(favorite))
                Favorites.Add(favorite);
        }
    }

    private static bool NormalizeFavorite(FavoriteWebsite favorite)
    {
        if (string.IsNullOrWhiteSpace(favorite.Name))
            return false;

        favorite.ContainedFavorites ??= [];

        if (favorite.IsFolder)
        {
            for (int index = favorite.ContainedFavorites.Count - 1; index >= 0; index--)
            {
                FavoriteWebsite? child = favorite.ContainedFavorites[index];

                if (child is null || !child.IsWebsite || !NormalizeFavorite(child))
                    favorite.ContainedFavorites.RemoveAt(index);
            }

            return true;
        }

        if (!TryCreateAddressUri(favorite.Url, out Uri? uri) || uri is null)
            return false;

        favorite.Url = uri.AbsoluteUri;
        return true;
    }

    private async void CreateFavoriteFolder_Click(
        object sender,
        RoutedEventArgs e)
    {
        var nameTextBox = new TextBox
        {
            Header = LocalizerExtensions.GetLocalizedString("Name"),
            MinWidth = 312
        };

        var colorPicker = new Controls.ColorPickerButton
        {
            ColorPickerStyle = (Style)Application.Current.Resources["FixedColorPickerStyle"],
            HorizontalAlignment = HorizontalAlignment.Right,
            IsEnabled = false
        };
        colorPicker.Loaded += (_, _) =>
        {
            if (colorPicker.ColorPicker is { } picker)
                ColorPickerLocalization.Enable(picker);
        };

        var customColor = new CheckBox
        {
            Content = LocalizerExtensions.GetLocalizedString("CustomColor"),
            Margin = new Thickness(0, 0, 12, 0)
        };
        customColor.Checked += (_, _) =>
        {
            colorPicker.IsEnabled = true;
            if (Application.Current.Resources["TextFillColorPrimaryBrush"] is SolidColorBrush brush)
                colorPicker.SelectedColor = brush.Color;
        };
        customColor.Unchecked += (_, _) => colorPicker.IsEnabled = false;

        var content = new CommunityToolkit.WinUI.Controls.WrapPanel
        {
            Orientation = Orientation.Vertical,
            HorizontalSpacing = 24,
            VerticalSpacing = 10,
            Children =
            {
                nameTextBox,
                new Grid { Children = { customColor, colorPicker } }
            }
        };

        var dialog = new ContentDialog
        {
            Title = LocalizerExtensions.GetLocalizedString("CreateFavoriteFolder"),
            Content = content,
            PrimaryButtonText = LocalizerExtensions.GetLocalizedString("Add"),
            CloseButtonText = LocalizerExtensions.GetLocalizedString("Cancel"),
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = FavoritesListView.XamlRoot,
            RequestedTheme = RootGrid.RequestedTheme,
            Style = (Style)Application.Current.Resources["FixedContentDialogStyle"]
        };

        if (await dialog.ShowAsync() != ContentDialogResult.Primary ||
            string.IsNullOrWhiteSpace(nameTextBox.Text))
        {
            return;
        }

        Favorites.Add(new FavoriteWebsite
        {
            Name = nameTextBox.Text.Trim(),
            IsFolder = true,
            DefaultColors = customColor.IsChecked != true,
            FolderColor = customColor.IsChecked == true
                ? new RGBColor(colorPicker.SelectedColor.R, colorPicker.SelectedColor.G, colorPicker.SelectedColor.B)
                : RGBColor.Default
        });
        SaveFavorites();
    }

    private void SaveFavorites()
    {
        InvalidateFavoriteSuggestionCache();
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
        if (sender is not FrameworkElement
            {
                DataContext: FavoriteWebsite favorite
            } ||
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

    private void FavoriteFolderFlyout_Opening(object sender, object e)
    {
        if (sender is not MenuFlyout flyout ||
            flyout.Target is not FrameworkElement
            {
                DataContext: FavoriteWebsite folder
            })
        {
            return;
        }

        flyout.Items.Clear();

        foreach (FavoriteWebsite favorite in folder.ContainedFavorites)
        {
            IconElement icon = favorite.IsFolder
                ? CreateFavoriteFolderIcon(favorite)
                : favorite.Favicon is not null
                ? new ImageIcon
                {
                    Source = favorite.Favicon,
                    Width = 12,
                    Height = 12
                }
                : new FontIcon
                {
                    Glyph = "\uE774",
                    FontSize = 12
                };

            var item = new MenuFlyoutItem
            {
                Text = favorite.Name,
                Icon = icon,
                MinWidth = 180,
                DataContext = favorite,
                CanDrag = true,
                AllowDrop = true,
                ContextFlyout = CreateFavoriteContextFlyout(favorite, flyout)
            };

            PropertyChangedEventHandler faviconChanged = (_, args) =>
            {
                if (args.PropertyName == nameof(FavoriteWebsite.Favicon))
                {
                    item.Icon = favorite.Favicon is not null
                        ? new ImageIcon
                        {
                            Source = favorite.Favicon,
                            Width = 12,
                            Height = 12
                        }
                        : new FontIcon
                        {
                            Glyph = "\uE774",
                            FontSize = 12
                        };
                }
            };

            favorite.PropertyChanged += faviconChanged;

            item.Unloaded += (_, _) =>
                favorite.PropertyChanged -= faviconChanged;

            ToolTipService.SetToolTip(item, favorite.Url);

            item.Click += FavoritedWebsite_Click;

            item.DragStarting += FavoriteMenuFlyoutItem_DragStarting;
            item.DropCompleted += FavoriteMenuFlyoutItem_DropCompleted;

            item.DragEnter += FavoriteItem_DragEnter;
            item.DragLeave += FavoriteItem_DragLeave;
            item.DragOver += FavoriteItem_DragOver;
            item.Drop += FavoriteItem_Drop;

            flyout.Items.Add(item);
        }
    }

    private static FontIcon CreateFavoriteFolderIcon(FavoriteWebsite folder)
    {
        var icon = new FontIcon { Glyph = "\uE8B7", FontSize = 12 };
        FolderIconColors.Apply(icon, folder);
        return icon;
    }

    private MenuFlyout CreateFavoriteContextFlyout(
        FavoriteWebsite favorite,
        MenuFlyout parentFlyout)
    {
        var flyout = new MenuFlyout();

        var editItem = new MenuFlyoutItem
        {
            Text = LocalizerExtensions.GetLocalizedString("Edit"),
            DataContext = favorite,
            Icon = new FontIcon { Glyph = "\uE70F" }
        };

        editItem.Click += (sender, e) =>
        {
            parentFlyout.Hide();
            EditFavorite_Click(sender, e);
        };

        var removeItem = new MenuFlyoutItem
        {
            Text = LocalizerExtensions.GetLocalizedString("RemoveFavorite"),
            DataContext = favorite,
            Icon = new FontIcon { Glyph = "\uE74D" }
        };

        removeItem.Click += (sender, e) =>
        {
            parentFlyout.Hide();
            RemoveFavorite_Click(sender, e);
        };

        var moveOutItem = new MenuFlyoutItem
        {
            Text = LocalizerExtensions.GetLocalizedString("MoveOutFolder"),
            DataContext = favorite,
            Icon = new FontIcon { Glyph = "\uE8A7" }
        };

        moveOutItem.Click += (sender, e) =>
        {
            parentFlyout.Hide();
            MoveFavoriteOutOfFolder_Click(sender, e);
        };

        flyout.Items.Add(editItem);
        flyout.Items.Add(removeItem);
        flyout.Items.Add(new MenuFlyoutSeparator());
        flyout.Items.Add(moveOutItem);


        return flyout;
    }

    private void FavoriteMenuFlyoutItem_DragStarting(
        UIElement sender,
        DragStartingEventArgs args)
    {
        if (!_isCustomizingToolbar ||
            sender is not FrameworkElement
            {
                DataContext: FavoriteWebsite favorite
            })
        {
            args.Cancel = true;
            return;
        }

        _draggedFavorite = favorite;
        _draggedFavoriteFromListView = false;
        args.Data.RequestedOperation = DataPackageOperation.Move;
        args.Data.SetData(FavoriteDragFormat, favorite.Name);
    }

    private void FavoriteMenuFlyoutItem_DropCompleted(
        UIElement sender,
        DropCompletedEventArgs args)
    {
        CompleteFavoriteDrag();
    }

    private void FavoritesListView_DragItemsStarting(
        object sender,
        DragItemsStartingEventArgs args)
    {
        if (!_isCustomizingToolbar ||
            args.Items.Count != 1 ||
            args.Items[0] is not FavoriteWebsite favorite)
        {
            args.Cancel = true;
            return;
        }

        _draggedFavorite = favorite;
        _draggedFavoriteFromListView = true;
        args.Data.RequestedOperation = DataPackageOperation.Move;
        args.Data.SetData(FavoriteDragFormat, favorite.Name);
    }

    private void FavoritesListView_DragItemsCompleted(
        ListViewBase sender,
        DragItemsCompletedEventArgs args)
    {
        CompleteFavoriteDrag();
    }

    private void CompleteFavoriteDrag()
    {
        ClearFavoriteDropTarget();

        if (_favoritesWereReorderedDuringDrag)
            SaveFavorites();

        _favoritesWereReorderedDuringDrag = false;
        _draggedFavorite = null;
        _draggedFavoriteFromListView = false;
    }

    private void FavoriteItem_DragEnter(object sender, DragEventArgs e) =>
        UpdateFavoriteDrop(sender, e);

    private void FavoriteItem_DragOver(object sender, DragEventArgs e) =>
        UpdateFavoriteDrop(sender, e);

    private void FavoriteItem_DragLeave(object sender, DragEventArgs e)
    {
        if (!e.DataView.Contains(FavoriteDragFormat))
            return;

        ClearFavoriteDropTarget();
    }

    private void UpdateFavoriteDrop(object sender, DragEventArgs e)
    {
        if (!e.DataView.Contains(FavoriteDragFormat))
            return;

        if (sender is not FrameworkElement { DataContext: FavoriteWebsite target } element)
        {
            return;
        }

        FavoriteDropPosition position =
            GetFavoriteDropPosition(element, target, e);

        if (position == FavoriteDropPosition.None)
        {
            ClearFavoriteDropTarget();
            return;
        }

        if (position == FavoriteDropPosition.Into)
        {
            e.Handled = true;
            e.AcceptedOperation = DataPackageOperation.Move;
            e.DragUIOverride.IsCaptionVisible = false;
            SetFavoriteDropTarget(target);
        }
        else
        {
            ClearFavoriteDropTarget();

            bool targetIsOnBar =
                ReferenceEquals(FindContainingCollection(Favorites, target), Favorites);

            if (_draggedFavoriteFromListView && targetIsOnBar)
                return;

            if (_draggedFavorite is { } dragged &&
                MoveFavorite(dragged, target, position))
            {
                _favoritesWereReorderedDuringDrag = true;
            }

            e.Handled = true;
            e.AcceptedOperation = DataPackageOperation.Move;
            e.DragUIOverride.IsCaptionVisible = false;
        }
    }

    private void FavoriteItem_Drop(object sender, DragEventArgs e)
    {
        if (!e.DataView.Contains(FavoriteDragFormat))
            return;

        FavoriteWebsite? dragged = _draggedFavorite;
        FavoriteDropPosition position = FavoriteDropPosition.None;
        FavoriteWebsite? target = null;

        if (sender is FrameworkElement { DataContext: FavoriteWebsite item } element)
        {
            target = item;
            position = GetFavoriteDropPosition(element, item, e);
        }

        if (dragged is null || target is null || position == FavoriteDropPosition.None)
            return;

        if (position is FavoriteDropPosition.Before or FavoriteDropPosition.After)
            return;

        e.Handled = true;
        ClearFavoriteDropTarget();

        e.AcceptedOperation = DataPackageOperation.Move;

        DispatcherQueue.TryEnqueue(() =>
        {
            if (MoveFavorite(dragged, target, position))
                SaveFavorites();

            if (ReferenceEquals(_draggedFavorite, dragged))
                _draggedFavorite = null;
        });
    }

    private FavoriteDropPosition GetFavoriteDropPosition(
        FrameworkElement element,
        FavoriteWebsite target,
        DragEventArgs e)
    {
        if (_draggedFavorite is not { } dragged ||
            ReferenceEquals(dragged, target) ||
            FindContainingCollection(Favorites, target) is not { } targetCollection)
        {
            return FavoriteDropPosition.None;
        }

        bool targetIsOnBar = ReferenceEquals(targetCollection, Favorites);

        if (dragged.IsFolder && !targetIsOnBar)
            return FavoriteDropPosition.None;

        Windows.Foundation.Point point = e.GetPosition(element);
        double ratio = targetIsOnBar
            ? (element.ActualWidth > 0 ? point.X / element.ActualWidth : 0.5)
            : (element.ActualHeight > 0 ? point.Y / element.ActualHeight : 0.5);

        if (target.IsFolder && dragged.IsWebsite && ratio is >= 0.25 and <= 0.75)
        {
            return target.ContainedFavorites.Contains(dragged)
                ? FavoriteDropPosition.None
                : FavoriteDropPosition.Into;
        }

        return ratio < 0.5
            ? FavoriteDropPosition.Before
            : FavoriteDropPosition.After;
    }

    private bool MoveFavorite(
        FavoriteWebsite dragged,
        FavoriteWebsite target,
        FavoriteDropPosition position)
    {
        if (ReferenceEquals(dragged, target) ||
            FindContainingCollection(Favorites, dragged) is not { } source)
        {
            return false;
        }

        if (position == FavoriteDropPosition.Into)
        {
            if (!target.IsFolder ||
                !dragged.IsWebsite ||
                target.ContainedFavorites.Contains(dragged))
            {
                return false;
            }

            source.Remove(dragged);
            target.ContainedFavorites.Add(dragged);
            return true;
        }

        if (FindContainingCollection(Favorites, target) is not { } destination ||
            (dragged.IsFolder && !ReferenceEquals(destination, Favorites)))
        {
            return false;
        }

        int sourceIndex = source.IndexOf(dragged);
        int targetIndex = destination.IndexOf(target);

        if (sourceIndex < 0 || targetIndex < 0)
            return false;

        if (ReferenceEquals(source, destination))
        {
            int insertIndex = position == FavoriteDropPosition.After
                ? targetIndex + 1
                : targetIndex;

            if (sourceIndex < insertIndex)
                insertIndex--;

            if (insertIndex == sourceIndex)
                return false;

            source.Move(sourceIndex, insertIndex);
            return true;
        }

        source.RemoveAt(sourceIndex);

        targetIndex = destination.IndexOf(target);
        destination.Insert(
            position == FavoriteDropPosition.After ? targetIndex + 1 : targetIndex,
            dragged);

        return true;
    }

    private void SetFavoriteDropTarget(FavoriteWebsite folder)
    {
        if (ReferenceEquals(_dropTargetFolder, folder))
            return;

        ClearFavoriteDropTarget();
        _dropTargetFolder = folder;
        folder.DropTargetVisibility = Visibility.Visible;
    }

    private void ClearFavoriteDropTarget()
    {
        if (_dropTargetFolder is null)
            return;

        _dropTargetFolder.DropTargetVisibility = Visibility.Collapsed;
        _dropTargetFolder = null;
    }

    private static ObservableCollection<FavoriteWebsite>? FindContainingCollection(
        ObservableCollection<FavoriteWebsite> collection,
        FavoriteWebsite favorite)
    {
        if (collection.Contains(favorite))
            return collection;

        foreach (FavoriteWebsite folder in collection)
        {
            if (!folder.IsFolder)
                continue;

            if (FindContainingCollection(folder.ContainedFavorites, favorite) is { } found)
                return found;
        }

        return null;
    }

    private void MoveFavoriteOutOfFolder_Click(
        object sender,
        RoutedEventArgs e)
    {
        if (sender is not MenuFlyoutItem { DataContext: FavoriteWebsite favorite } ||
            FindParentFolder(Favorites, favorite) is not FavoriteWebsite folder ||
            !folder.ContainedFavorites.Remove(favorite))
        {
            return;
        }

        int folderIndex = Favorites.IndexOf(folder);

        if (folderIndex < 0)
            return;

        Favorites.Insert(folderIndex + 1, favorite);
        SaveFavorites();
    }

    private static FavoriteWebsite? FindParentFolder(
        IEnumerable<FavoriteWebsite> favorites,
        FavoriteWebsite child)
    {
        foreach (FavoriteWebsite favorite in favorites)
        {
            if (!favorite.IsFolder)
                continue;

            if (favorite.ContainedFavorites.Contains(child))
                return favorite;

            if (FindParentFolder(favorite.ContainedFavorites, child) is { } parent)
                return parent;
        }

        return null;
    }

    private void RemoveFavorite_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuFlyoutItem { DataContext: FavoriteWebsite favorite } &&
            RemoveFavorite(Favorites, favorite))
        {
            SaveFavorites();
        }
    }

    private static bool RemoveFavorite(
        ICollection<FavoriteWebsite> favorites,
        FavoriteWebsite favorite)
    {
        if (favorites.Remove(favorite))
            return true;

        foreach (FavoriteWebsite folder in favorites.Where(item => item.IsFolder))
        {
            if (RemoveFavorite(folder.ContainedFavorites, favorite))
                return true;
        }

        return false;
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

        TextBox nameTextBox = new()
        {
            Header = LocalizerExtensions.GetLocalizedString("Name"),
            Text = favorite.Name,
            MinWidth = 312,
            PlaceholderText = favorite.Name
        };

        TextBox? urlTextBox = null;

        var content = new CommunityToolkit.WinUI.Controls.WrapPanel
        {
            Orientation = Orientation.Vertical,
            HorizontalSpacing = 24,
            VerticalSpacing = 10,
            Children = { nameTextBox }
        };

        Controls.ColorPickerButton? folderColorPicker = null;
        CheckBox? checkBox = null;

        if (favorite.IsWebsite)
        {
            urlTextBox = new()
            {
                Header = "URL",
                Text = favorite.Url,
                TextWrapping = TextWrapping.Wrap,
                AcceptsReturn = true,
                PlaceholderText = favorite.Url
            };

            content.Children.Add(urlTextBox);
        }
        else
        {
            var colorPickerButton = new Controls.ColorPickerButton
            {
                SelectedColor = Windows.UI.Color.FromArgb(
                    255,
                    favorite.FolderColor.R,
                    favorite.FolderColor.G,
                    favorite.FolderColor.B),
                ColorPickerStyle = (Style)Application.Current.Resources["FixedColorPickerStyle"],
                HorizontalAlignment = HorizontalAlignment.Right
            };

            folderColorPicker = colorPickerButton;

            colorPickerButton.Loaded += (_, _) =>
            {
                if (colorPickerButton.ColorPicker is { } picker)
                    ColorPickerLocalization.Enable(picker);
            };

            colorPickerButton.IsEnabled = !favorite.DefaultColors;

            checkBox = new CheckBox
            {
                Content = LocalizerExtensions.GetLocalizedString("CustomColor"),
                Margin = new Thickness(0, 0, 12, 0),
                IsChecked = !favorite.DefaultColors
            };

            checkBox.Checked += (_, _) =>
            {
                colorPickerButton.IsEnabled = true;

                if (Application.Current.Resources["TextFillColorPrimaryBrush"] is SolidColorBrush brush)
                    colorPickerButton.SelectedColor = brush.Color;
            };

            checkBox.Unchecked += (_, _) => colorPickerButton.IsEnabled = false;

            content.Children.Add(new Grid
            {
                Children =
                {
                    checkBox,
                    colorPickerButton
                },
            });
        }

        var dialog = new ContentDialog
        {
            Title = favorite.IsWebsite
                ? LocalizerExtensions.GetLocalizedString("EditFavoriteTitle")
                : LocalizerExtensions.GetLocalizedString("EditFolderTitle"),
            Content = content,
            PrimaryButtonText = LocalizerExtensions.GetLocalizedString("SaveButton"),
            CloseButtonText = LocalizerExtensions.GetLocalizedString("Cancel"),
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = MainTabView.XamlRoot,
            RequestedTheme = RootGrid.RequestedTheme,
            Style = (Style)Application.Current.Resources["FixedContentDialogStyle"]
        };

        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
            return;

        string name = string.IsNullOrWhiteSpace(nameTextBox.Text)
            ? favorite.Name
            : nameTextBox.Text.Trim();

        if (urlTextBox is not null)
        {
            string url = urlTextBox.Text.Trim();

            if (!TryCreateAddressUri(url, out Uri? uri) || uri is null)
                return;

            bool urlChanged = !string.Equals(
                favorite.Url,
                uri.AbsoluteUri,
                StringComparison.Ordinal);

            if (urlChanged)
            {
                favorite.Url = uri.AbsoluteUri;
                favorite.Favicon = null;
                favorite.Favicon32 = null;

                _ = LoadFavoriteFaviconAsync(favorite);
            }
        }

        favorite.Name = name;

        if (favorite.IsFolder && folderColorPicker is not null)
        {
            favorite.DefaultColors = checkBox?.IsChecked == false;
            if (!favorite.DefaultColors)
            {
                var color = folderColorPicker.SelectedColor;
                favorite.FolderColor = new RGBColor(color.R, color.G, color.B);
            }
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
            if (item is FavoriteWebsite favorite)
                LoadFavoriteFavicons(favorite);
        }
    }

    private void LoadFavoriteFavicons(FavoriteWebsite favorite)
    {
        if (favorite.IsFolder)
        {
            foreach (FavoriteWebsite child in favorite.ContainedFavorites)
                LoadFavoriteFavicons(child);

            return;
        }

        if (favorite.Favicon is null || favorite.Favicon32 is null)
            _ = LoadFavoriteFaviconAsync(favorite);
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

            if (!ContainsFavorite(Favorites, favorite) ||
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

    private static bool ContainsFavorite(
        IEnumerable<FavoriteWebsite> favorites,
        FavoriteWebsite favorite) =>
        favorites.Any(item =>
            ReferenceEquals(item, favorite) ||
            (item.IsFolder && ContainsFavorite(item.ContainedFavorites, favorite)));
}
