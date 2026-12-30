using FluentBrowser.Shared;
using MessagePack;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Windows.Storage;
using Windows.Storage.Pickers;
using WinRT.Interop;
using WinUI3Localizer;
using Path = System.IO.Path;

namespace FluentBrowser;

public sealed partial class MainWindow
{
    private const int MaximumDownloadHistory = 128;
    public ObservableCollection<DownloadItem> Downloads { get; } = [];

    private readonly Dictionary<Image, DownloadItem> _downloadIconRows = new();
    private bool _downloadsFlyoutOpen;

    private readonly string _downloadHistoryFile = Path.Combine(
        ApplicationData.Current.LocalFolder.Path,
        "DownloadHistory.msgpack");

    private readonly SemaphoreSlim _downloadHistoryLock = new(1, 1);

    private static readonly MessagePackSerializerOptions _downloadHistoryOptions =
        new(MessagePackFormatterFactory.Default.WithContractless());
    private bool _downloadIconActivated;

    private void ConfigureDownloadHandlers(
        CoreWebView2 core,
        WebView2 webView)
    {
        core.SaveFileSecurityCheckStarting += async (_, args) =>
        {
            var deferral = args.GetDeferral();

            try
            {
                string fileName = Path.GetFileName(args.FilePath);

                DownloadItem? item = Downloads.FirstOrDefault(d =>
                    string.Equals(
                        d.FileName,
                        fileName,
                        StringComparison.OrdinalIgnoreCase));

                string sizeText = item is { TotalBytesToReceive: > 0 }
                    ? $"{Helpers.FormatFileSize(item.TotalBytesToReceive)}"
                    : string.Empty;

                var dialog = new ContentDialog
                {
                    Title = LocalizerExtensions.GetLocalizedString("RiskyDownloadTitle"),

                    Content = new TextBlock
                    {
                        Text = string.Format(
                            LocalizerExtensions.GetLocalizedString("RiskyDownloadDescription"),
                            fileName,
                            sizeText),
                        TextWrapping = TextWrapping.Wrap
                    },

                    PrimaryButtonText = LocalizerExtensions.GetLocalizedString("Keep"),
                    CloseButtonText = LocalizerExtensions.GetLocalizedString("DiscardDownload"),

                    DefaultButton = ContentDialogButton.Primary,

                    XamlRoot = webView.XamlRoot,

                    RequestedTheme = RootGrid.RequestedTheme,
                    Style = (Style)Application.Current.Resources["FixedContentDialogStyle"],
                };

                ContentDialogResult result = await dialog.ShowAsync();

                if (result == ContentDialogResult.Primary)
                {
                    args.SuppressDefaultPolicy = true;
                    args.CancelSave = false;
                }
                else
                {
                    args.CancelSave = true;

                    if (item is not null)
                    {
                        RemoveDownload(item);
                        UpdateDownloadIconVisibility();
                        await SaveDownloadHistoryAsync();
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine(
                    $"Save-file security decision failed: {ex}");
                args.CancelSave = true;
            }
            finally
            {
                deferral.Complete();
            }
        };

        core.DownloadStarting += async (_, args) =>
        {
            var deferral = args.GetDeferral();
            DownloadItem? item = null;

            try
            {
                if (_downloadNavigations.TryGetValue(
                        webView,
                        out DownloadNavigation? navigation))
                {
                    navigation.DownloadStarted = true;
                }

                args.Handled = true;

                var download = args.DownloadOperation;

                string fileName =
                    Path.GetFileName(args.ResultFilePath);

                item = new DownloadItem(
                    download,
                    fileName,
                    args.ResultFilePath,
                    download.State,
                    download.BytesReceived,
                    download.TotalBytesToReceive);

                _downloadIconActivated = true;

                AttachDownloadHandlers(item, download);

                Downloads.Insert(0, item);
                TrimDownloadHistory();
                UpdateDownloadIconVisibility();

                bool askEveryDownload =
                    ApplicationData.Current.LocalSettings
                        .Values["AskEveryDownload"] as bool?
                    ?? false;

                if (askEveryDownload)
                {
                    string suggestedFileName =
                        Path.GetFileName(args.ResultFilePath);

                    string extension =
                        Path.GetExtension(suggestedFileName);

                    if (string.IsNullOrWhiteSpace(extension))
                        extension = ".download";

                    var picker = new FileSavePicker();

                    picker.FileTypeChoices.Add(
                        extension.ToUpperInvariant(),
                        new List<string> { extension });

                    picker.SuggestedFileName =
                        suggestedFileName;

                    InitializeWithWindow.Initialize(
                        picker,
                        GetWindowHandle());

                    StorageFile? file =
                        await picker.PickSaveFileAsync();

                    if (file is null)
                    {
                        args.Cancel = true;

                        RemoveDownload(item);
                        item = null;

                        UpdateDownloadIconVisibility();
                    }
                    else
                    {
                        File.Delete(file.Path);

                        args.ResultFilePath = file.Path;
                        args.Handled = true;

                        item.FileName = file.Name;
                        item.FilePath = file.Path;
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine(
                    $"Download start failed: {ex}");

                args.Cancel = true;

                if (item is not null)
                {
                    RemoveDownload(item);
                    item = null;
                }

                UpdateDownloadIconVisibility();
            }
            finally
            {
                deferral.Complete();
            }

            await SaveDownloadHistoryAsync();

        };
    }

    private void AttachDownloadHandlers(
        DownloadItem item,
        CoreWebView2DownloadOperation download)
    {
        DispatcherQueueTimer timer = DispatcherQueue.CreateTimer();
        timer.Interval = TimeSpan.FromSeconds(1);
        timer.IsRepeating = true;

        bool detached = false;

        Windows.Foundation.TypedEventHandler<
            DispatcherQueueTimer, object>? onTick = null;

        Windows.Foundation.TypedEventHandler<
            CoreWebView2DownloadOperation, object>?
            onBytesReceivedChanged = null;

        Windows.Foundation.TypedEventHandler<
            CoreWebView2DownloadOperation, object>?
            onStateChanged = null;

        void OnTick(DispatcherQueueTimer sender, object args)
        {
            if (detached ||
                item.State != CoreWebView2DownloadState.InProgress)
            {
                return;
            }

            item.UpdateProgress();
        }

        void OnBytesReceivedChanged(
            CoreWebView2DownloadOperation sender,
            object? args)
        {
            DispatcherQueue.TryEnqueue(async () =>
            {
                if (detached)
                    return;

                item.UpdateProgress();
                UpdateTaskbarDownloadProgress();
                UpdateDownloadProgressRing();

                if (download.TotalBytesToReceive > 0 &&
                    download.BytesReceived >=
                        download.TotalBytesToReceive &&
                    item.State ==
                        CoreWebView2DownloadState.InProgress)
                {
                    item.MarkCompleted();

                    item.RefreshIcon();
                    TrimDownloadHistory();

                    UpdateDownloadIconVisibility();
                    await SaveDownloadHistoryAsync();
                }
            });
        }

        void OnStateChanged(
            CoreWebView2DownloadOperation sender,
            object? args)
        {
            DispatcherQueue.TryEnqueue(async () =>
            {
                if (detached)
                    return;

                item.UpdateState();
                UpdateTaskbarDownloadProgress();
                UpdateDownloadProgressRing();

                CoreWebView2DownloadState state = download.State;

                switch (state)
                {
                    case CoreWebView2DownloadState.Completed:
                        item.RefreshIcon();

                        UpdateDownloadIconVisibility();
                        break;

                    case CoreWebView2DownloadState.Interrupted:
                        UpdateDownloadIconVisibility();
                        break;
                }

                if (state != CoreWebView2DownloadState.InProgress)
                    TrimDownloadHistory();

                await SaveDownloadHistoryAsync();

                if (state != CoreWebView2DownloadState.InProgress)
                    Detach();
            });
        }

        void Detach()
        {
            if (detached)
                return;

            detached = true;

            timer.Stop();
            timer.Tick -= onTick;
            download.BytesReceivedChanged -= onBytesReceivedChanged;
            download.StateChanged -= onStateChanged;
        }

        onTick = OnTick;
        onBytesReceivedChanged = OnBytesReceivedChanged;
        onStateChanged = OnStateChanged;

        timer.Tick += onTick;
        download.BytesReceivedChanged += onBytesReceivedChanged;
        download.StateChanged += onStateChanged;

        item.RegisterCleanup(Detach);

        if (download.State == CoreWebView2DownloadState.InProgress)
        {
            timer.Start();
        }
        else
        {
            OnStateChanged(download, null);
        }
    }

    private void RemoveDownload(DownloadItem item)
    {
        item.Cleanup();
        item.RemoveIcon();
        Downloads.Remove(item);
    }

    private void TrimDownloadHistory()
    {
        int historicalCount = 0;
        foreach (DownloadItem item in Downloads.ToArray())
        {
            if (item.State == CoreWebView2DownloadState.InProgress)
                continue;

            if (++historicalCount > MaximumDownloadHistory)
                RemoveDownload(item);
        }
    }

    private void DownloadsFlyout_Opened(object sender, object e)
    {
        if (_downloadsFlyoutOpen)
            return;

        _downloadsFlyoutOpen = true;
        foreach (DownloadItem item in _downloadIconRows.Values)
            item.AcquireIcon();
    }

    private void DownloadsFlyout_Closed(object sender, object e)
    {
        if (!_downloadsFlyoutOpen)
            return;

        _downloadsFlyoutOpen = false;
        foreach (DownloadItem item in _downloadIconRows.Values)
            item.ReleaseIcon();
    }

    private void DownloadIcon_Loaded(object sender, RoutedEventArgs e)
    {
        if (sender is Image image)
            UpdateDownloadIconRow(image);
    }

    private void DownloadIcon_Unloaded(object sender, RoutedEventArgs e)
    {
        if (sender is Image image && _downloadIconRows.Remove(image, out DownloadItem? item) &&
            _downloadsFlyoutOpen)
        {
            item.ReleaseIcon();
        }
    }

    private void DownloadIcon_DataContextChanged(FrameworkElement sender, DataContextChangedEventArgs e)
    {
        if (sender is Image image && (image.IsLoaded || _downloadIconRows.ContainsKey(image)))
            UpdateDownloadIconRow(image);
    }

    private void UpdateDownloadIconRow(Image image)
    {
        if (_downloadIconRows.TryGetValue(image, out DownloadItem? previous) &&
            ReferenceEquals(previous, image.DataContext))
        {
            return;
        }

        if (_downloadIconRows.Remove(image, out previous) && _downloadsFlyoutOpen)
            previous.ReleaseIcon();

        if (image.DataContext is DownloadItem item)
        {
            _downloadIconRows[image] = item;
            if (_downloadsFlyoutOpen)
                item.AcquireIcon();
        }
    }

    private void ApplyDownloadSettings(
        CoreWebView2Profile profile)
    {
        var settings =
            ApplicationData.Current.LocalSettings;

        string? path =
            settings.Values["DownloadFolder"] as string;

        if (!string.IsNullOrWhiteSpace(path))
        {
            profile.DefaultDownloadFolderPath = path;
        }
        else
        {
            settings.Values["DownloadFolder"] =
                profile.DefaultDownloadFolderPath;
        }
    }

    private async Task LoadDownloadHistoryAsync()
    {
        if (!File.Exists(_downloadHistoryFile))
            return;

        try
        {
            byte[] data =
                await File.ReadAllBytesAsync(_downloadHistoryFile);

            List<DownloadHistoryEntry>? entries;
            bool changed = false;

            try
            {
                entries =
                    MessagePackSerializer.Deserialize<
                        List<DownloadHistoryEntry>>(
                            data,
                            _downloadHistoryOptions);
            }
            catch (MessagePackSerializationException)
            {
                List<LegacyDownloadHistoryEntry>? legacyEntries =
                    MessagePackSerializer.Deserialize<
                        List<LegacyDownloadHistoryEntry>>(
                            data,
                            _downloadHistoryOptions);

                entries = legacyEntries?
                    .Select(entry => new DownloadHistoryEntry
                    {
                        FilePath = entry.FilePath,
                        State = entry.State,
                        BytesReceived = entry.BytesReceived,
                        TotalBytesToReceive =
                            entry.TotalBytesToReceive,
                        StatusKey = entry.StatusKey
                    })
                    .ToList();

                changed = true;
            }

            if (entries is null)
                return;

            if (entries.Count > MaximumDownloadHistory)
                changed = true;

            foreach (DownloadHistoryEntry entry in entries
                         .Where(entry => !string.IsNullOrWhiteSpace(entry.FilePath))
                         .Take(MaximumDownloadHistory))
            {
                if (string.IsNullOrWhiteSpace(entry.FilePath))
                    continue;

                CoreWebView2DownloadState state = entry.State;

                if (state ==
                    CoreWebView2DownloadState.InProgress)
                {
                    state =
                        CoreWebView2DownloadState.Interrupted;

                    if (entry.StatusKey is
                        DownloadItem.DownloadingStatusKey or
                        "DownloadStatusDownloading")
                    {
                        entry.StatusKey =
                            "DownloadStatusInterrupted";
                    }

                    changed = true;
                }

                var item = new DownloadItem(
                    null,
                    Path.GetFileName(entry.FilePath),
                    entry.FilePath,
                    state,
                    entry.BytesReceived,
                    entry.TotalBytesToReceive,
                    entry.StatusKey);

                Downloads.Add(item);
            }

            int countBeforeTrim = Downloads.Count;
            TrimDownloadHistory();
            changed |= Downloads.Count != countBeforeTrim;

            DownloadsButton.Visibility = Visibility.Visible;

            DownloadIcon.Visibility = Visibility.Visible;
            DownloadingIcon.Visibility = Visibility.Collapsed;
            DownloadComplete.Visibility = Visibility.Collapsed;

            UpdateDownloadIconVisibility();

            if (changed)
                await SaveDownloadHistoryAsync();
        }
        catch (Exception ex)
        {
            Debug.WriteLine(
                $"Failed to load download history: {ex}");
        }
    }

    private async Task SaveDownloadHistoryAsync()
    {
        await _downloadHistoryLock.WaitAsync();

        try
        {
            if (Downloads.Count == 0)
            {
                if (File.Exists(_downloadHistoryFile))
                    File.Delete(_downloadHistoryFile);

                return;
            }

            DownloadHistoryEntry[] entries =
                Downloads.Take(MaximumDownloadHistory).Select(item => new DownloadHistoryEntry
                {
                    FilePath = item.FilePath,
                    State = item.State,
                    BytesReceived = item.BytesReceived,
                    TotalBytesToReceive = item.TotalBytesToReceive,
                    StatusKey = item.StatusKey
                }).ToArray();

            byte[] data =
                MessagePackSerializer.Serialize(
                    entries,
                    _downloadHistoryOptions);

            string temporaryFile =
                _downloadHistoryFile + ".tmp";

            await File.WriteAllBytesAsync(
                temporaryFile,
                data);

            File.Move(
                temporaryFile,
                _downloadHistoryFile,
                true);
        }
        catch (Exception ex)
        {
            Debug.WriteLine(
                $"Failed to save download history: {ex}");
        }
        finally
        {
            _downloadHistoryLock.Release();
        }
    }

    private async void MainButton_Click(
        object sender,
        RoutedEventArgs e)
    {
        if (sender is not Button button ||
            button.DataContext is not DownloadItem item)
        {
            return;
        }

        if (item.State == CoreWebView2DownloadState.InProgress &&
            item.Operation is not null)
        {
            item.Operation.Cancel();
            item.MarkCanceled();
        }
        else
        {
            RemoveDownload(item);

            UpdateDownloadIconVisibility();

            await SaveDownloadHistoryAsync();

            if (item.State ==
                CoreWebView2DownloadState.Completed)
            {
                string filePath = item.FilePath;

                _ = Task.Run(() =>
                {
                    try
                    {
                        File.Delete(filePath);
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine(
                            $"Failed to delete downloaded file: {ex}");
                    }
                });
            }

            return;
        }

        UpdateDownloadIconVisibility();

        await SaveDownloadHistoryAsync();
    }

    private void UpdateDownloadIconVisibility()
    {
        UpdateTaskbarDownloadProgress();
        UpdateDownloadProgressRing();

        DownloadsButton.Visibility = Visibility.Visible;

        ClearCompletedButton.IsEnabled =
            Downloads.Any(item =>
                item.State != CoreWebView2DownloadState.InProgress);

        if (!_downloadIconActivated)
        {
            DownloadIcon.Visibility = Visibility.Visible;
            DownloadingIcon.Visibility = Visibility.Collapsed;
            DownloadComplete.Visibility = Visibility.Collapsed;
            return;
        }

        bool hasDownloads = Downloads.Count > 0;

        DownloadIcon.Visibility =
            hasDownloads
                ? Visibility.Collapsed
                : Visibility.Visible;

        NoDownloadsText.Visibility =
            hasDownloads
                ? Visibility.Collapsed
                : Visibility.Visible;

        if (!hasDownloads)
        {
            DownloadingIcon.Visibility = Visibility.Collapsed;
            DownloadComplete.Visibility = Visibility.Collapsed;
            return;
        }

        bool anyInProgress = Downloads.Any(d =>
            d.State == CoreWebView2DownloadState.InProgress);

        bool anyCompleted = Downloads.Any(d =>
            d.State == CoreWebView2DownloadState.Completed);

        if (anyInProgress)
        {
            DownloadingIcon.Visibility = Visibility.Visible;
            DownloadComplete.Visibility = Visibility.Collapsed;
        }
        else if (anyCompleted)
        {
            DownloadingIcon.Visibility = Visibility.Collapsed;
            DownloadComplete.Visibility = Visibility.Visible;
        }
        else
        {
            DownloadIcon.Visibility = Visibility.Visible;
            DownloadingIcon.Visibility = Visibility.Collapsed;
            DownloadComplete.Visibility = Visibility.Collapsed;
        }
    }

    private void UpdateDownloadProgressRing()
    {
        DownloadItem[] activeDownloads = Downloads
            .Where(item => item.State == CoreWebView2DownloadState.InProgress)
            .ToArray();

        if (activeDownloads.Length == 0)
        {
            DownloadProgress.IsIndeterminate = false;
            DownloadProgress.Value = 0;
            return;
        }

        if (activeDownloads.Any(item => item.TotalBytesToReceive <= 0))
        {
            DownloadProgress.IsIndeterminate = true;
            return;
        }

        ulong bytesReceived = 0;
        ulong totalBytes = 0;

        foreach (DownloadItem item in activeDownloads)
        {
            ulong total = (ulong)item.TotalBytesToReceive;
            ulong received = (ulong)Math.Clamp(
                item.BytesReceived,
                0,
                item.TotalBytesToReceive);

            bytesReceived += received;
            totalBytes += total;
        }

        DownloadProgress.IsIndeterminate = totalBytes == 0;

        if (totalBytes > 0)
        {
            DownloadProgress.Value = Math.Clamp(
                (double)bytesReceived / totalBytes * 100,
                0,
                100);
        }
    }

    private async void RemoveFromList_Click(
        object sender,
        RoutedEventArgs e)
    {
        if (sender is MenuFlyoutItem menuItem &&
            menuItem.DataContext is DownloadItem item)
        {
            RemoveDownload(item);
            UpdateDownloadIconVisibility();

            await SaveDownloadHistoryAsync();
        }
    }

    private async void ClearCompletedButton_Click(
        object sender,
        RoutedEventArgs e)
    {
        List<DownloadItem> downloadsToClear =
            Downloads
                .Where(item =>
                    item.State !=
                    CoreWebView2DownloadState.InProgress)
                .ToList();

        foreach (DownloadItem item in downloadsToClear)
            RemoveDownload(item);

        UpdateDownloadIconVisibility();

        await SaveDownloadHistoryAsync();
    }
}
