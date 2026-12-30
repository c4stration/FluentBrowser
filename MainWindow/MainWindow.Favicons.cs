using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.Web.WebView2.Core;

using MessagePack;

using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Hashing;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Windows.Storage.Streams;
using FluentBrowser.Shared;

namespace FluentBrowser;

public sealed partial class MainWindow
{
    private readonly Dictionary<string, BitmapImage> _faviconCache =
        new(StringComparer.OrdinalIgnoreCase);
    private const int MaxInMemoryFavicons = 128;
    private const ulong MaxFaviconImageBytes = 1024 * 1024;
    private const int MaxDiskFavicons = 512;
    private const int MaxFaviconHostMappings = 512;
    private const long MaxDiskFaviconBytes = 32L * 1024 * 1024;

    private readonly LinkedList<string> _faviconLru = new();
    private readonly Dictionary<string, LinkedListNode<string>>
        _faviconLruNodes = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _faviconUrisByHost =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly LinkedList<string> _faviconHostLru = new();
    private readonly Dictionary<string, LinkedListNode<string>> _faviconHostNodes =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _faviconIndexLock = new(1, 1);
    private bool _faviconIndexDirty;
    private bool _faviconIndexSaveScheduled;
    private int _faviconIndexGeneration;
    private bool _faviconIndexLoaded;
    private static readonly MessagePackSerializerOptions _faviconIndexOptions =
        MessagePackSerializerOptions.Default;

    public event EventHandler? FaviconCacheChanged;

    private static FontIcon CreateDefaultFavicon()
    {
        return new FontIcon
        {
            Glyph = "\uE774",
            FontSize = 16
        };
    }

    private void UpdateDefaultFavicon(BrowserTab tab, bool visible)
    {
        if (IsInternalPageDisplayed(tab))
            return;

        if (tab.Favicon.Parent is not Grid grid)
            return;

        var defaultIcon = grid.Children
            .OfType<FontIcon>()
            .FirstOrDefault(icon =>
                icon.Glyph is "\uE774" or "\uE8A5");

        if (defaultIcon is null)
        {
            defaultIcon = CreateDefaultFavicon();
            grid.Children.Add(defaultIcon);
        }

        defaultIcon.Glyph = Helpers.IsFileUri(tab.WebView?.Source)
            ? "\uE8A5"
            : "\uE774";

        foreach (var icon in grid.Children.OfType<FontIcon>())
        {
            icon.Visibility = ReferenceEquals(icon, defaultIcon) && visible
                ? Visibility.Visible
                : Visibility.Collapsed;
        }
    }

    private bool TryGetCachedFavicon(
        string faviconUri,
        out BitmapImage? bitmap)
    {
        if (!_faviconCache.TryGetValue(faviconUri, out bitmap))
            return false;

        if (_faviconLruNodes.TryGetValue(faviconUri, out var node))
        {
            _faviconLru.Remove(node);
            _faviconLru.AddFirst(node);
        }

        return true;
    }

    private void CacheFavicon(
        string faviconUri,
        BitmapImage bitmap)
    {
        _faviconCache[faviconUri] = bitmap;

        if (_faviconLruNodes.TryGetValue(faviconUri, out var node))
        {
            _faviconLru.Remove(node);
            _faviconLru.AddFirst(node);
        }
        else
        {
            _faviconLruNodes[faviconUri] =
                _faviconLru.AddFirst(faviconUri);
        }

        while (_faviconCache.Count > MaxInMemoryFavicons)
        {
            var oldest = _faviconLru.Last;

            if (oldest is null)
                break;

            _faviconLru.RemoveLast();
            _faviconLruNodes.Remove(oldest.Value);
            _faviconCache.Remove(oldest.Value);
        }
    }

    private async Task UpdateFaviconAsync(BrowserTab tab)
    {
        try
        {
            if (tab.IsClosed ||
                tab.IsClosePending ||
                IsInternalPageDisplayed(tab))
            {
                return;
            }

            WebView2? webView = tab.WebView;
            if (webView is null)
                return;

            CoreWebView2? core = webView.CoreWebView2;
            if (core is null)
                return;

            if (Helpers.IsFileUri(webView.Source))
            {
                tab.Favicon.Source = null;
                tab.Favicon.Visibility = Visibility.Collapsed;

                UpdateDefaultFavicon(
                    tab,
                    !_loadingWebViews.Contains(webView));

                return;
            }

            string? faviconUri = core.FaviconUri;

            if (string.IsNullOrWhiteSpace(faviconUri))
            {
                tab.Favicon.Source = null;
                tab.Favicon.Visibility = Visibility.Collapsed;

                UpdateDefaultFavicon(
                    tab,
                    !_loadingWebViews.Contains(webView));

                return;
            }

            await RememberFaviconForHostAsync(webView.Source, faviconUri);

            if (TryGetCachedFavicon(faviconUri, out var cached) &&
                cached is not null)
            {
                if (tab.IsClosed ||
                    !ReferenceEquals(tab.WebView, webView) ||
                    IsInternalPageDisplayed(tab))
                {
                    return;
                }

                tab.Favicon.Source = cached;
                UpdateDefaultFavicon(tab, false);

                if (!_loadingWebViews.Contains(webView))
                    tab.Favicon.Visibility = Visibility.Visible;

                return;
            }

            var diskFavicon = await LoadFaviconFromDiskAsync(faviconUri);

            if (tab.IsClosed ||
                !ReferenceEquals(tab.WebView, webView) ||
                IsInternalPageDisplayed(tab))
            {
                return;
            }

            if (diskFavicon is not null)
            {
                CacheFavicon(faviconUri, diskFavicon);
                tab.Favicon.Source = diskFavicon;
                UpdateDefaultFavicon(tab, false);

                if (!_loadingWebViews.Contains(webView))
                    tab.Favicon.Visibility = Visibility.Visible;

                return;
            }

            using var faviconStream = await core.GetFaviconAsync(
                CoreWebView2FaviconImageFormat.Png);

            if (tab.IsClosed ||
                !ReferenceEquals(tab.WebView, webView) ||
                IsInternalPageDisplayed(tab))
            {
                return;
            }

            if (faviconStream is null)
                return;

            if (faviconStream.Size == 0 || faviconStream.Size > MaxFaviconImageBytes)
                return;

            var bitmap = new BitmapImage();
            faviconStream.Seek(0);
            await bitmap.SetSourceAsync(faviconStream);

            if (tab.IsClosed ||
                !ReferenceEquals(tab.WebView, webView) ||
                IsInternalPageDisplayed(tab))
            {
                return;
            }

            CacheFavicon(faviconUri, bitmap);

            faviconStream.Seek(0);
            using (var stream = faviconStream.AsStreamForRead())
                await SaveFaviconToDiskAsync(faviconUri, stream);

            FaviconCacheChanged?.Invoke(this, EventArgs.Empty);

            if (tab.IsClosed ||
                !ReferenceEquals(tab.WebView, webView) ||
                IsInternalPageDisplayed(tab))
            {
                return;
            }

            tab.Favicon.Source = bitmap;
            UpdateDefaultFavicon(tab, false);

            if (!_loadingWebViews.Contains(webView))
                tab.Favicon.Visibility = Visibility.Visible;
        }
        catch
        {
            // "For example, nothing" - Mbappe
        }
    }

    private async Task<BitmapImage?> LoadFaviconFromDiskAsync(
        string faviconUri)
    {
        string path = GetFaviconPath(faviconUri);

        if (!File.Exists(path))
            return null;

        try
        {
            byte[] bytes = await File.ReadAllBytesAsync(path);
            var bitmap = new BitmapImage();

            try
            {
                File.SetLastAccessTimeUtc(path, DateTime.UtcNow);
            }
            catch { }

            using var stream = new MemoryStream(bytes);

            await bitmap.SetSourceAsync(
                stream.AsRandomAccessStream());

            return bitmap;
        }
        catch
        {
            return null;
        }
    }

    private async Task SaveFaviconToDiskAsync(string faviconUri, byte[] bytes)
    {
        using var stream = new MemoryStream(bytes, writable: false);
        await SaveFaviconToDiskAsync(faviconUri, stream);
    }

    private async Task SaveFaviconToDiskAsync(string faviconUri, Stream stream)
    {
        try
        {
            string path = GetFaviconPath(faviconUri);

            using (var file = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None))
                await stream.CopyToAsync(file);

            try
            {
                File.SetLastAccessTimeUtc(path, DateTime.UtcNow);
            }
            catch
            {
            }

            await TrimFaviconDiskCacheAsync();
        }
        catch { }
    }

    private string GetFaviconPath(string faviconUri)
    {
        byte[] hash = XxHash3.Hash(
            Encoding.UTF8.GetBytes(faviconUri));

        return Path.Combine(
            Paths.FaviconCache,
            $"{Convert.ToHexString(hash)}.png");
    }

    public async Task<BitmapImage?> GetCachedPageFaviconAsync(Uri target)
    {
        if (string.IsNullOrEmpty(target.Host))
            return null;

        try
        {
            await EnsureFaviconIndexLoadedAsync();
            string host = GetFaviconHost(target);
            if (!_faviconUrisByHost.TryGetValue(host, out string? faviconUri))
                return null;

            if (TryGetCachedFavicon(faviconUri, out var cached) && cached is not null)
                return cached;

            BitmapImage? bitmap = await LoadFaviconFromDiskAsync(faviconUri);
            if (bitmap is not null)
                CacheFavicon(faviconUri, bitmap);
            return bitmap;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Failed to load cached favicon: {ex}");
            return null;
        }
    }

    private async Task<BitmapImage?> GetFavoriteFavicon32Async(Uri target)
    {
        if (target.Scheme != Uri.UriSchemeHttp &&
            target.Scheme != Uri.UriSchemeHttps)
        {
            return null;
        }

        string faviconUri =
            $"https://www.google.com/s2/favicons?domain={Uri.EscapeDataString(target.IdnHost)}&sz=32";

        if (TryGetCachedFavicon(faviconUri, out var cached) &&
            cached is not null)
        {
            return cached;
        }

        BitmapImage? diskFavicon = await LoadFaviconFromDiskAsync(faviconUri);

        if (diskFavicon is not null)
        {
            CacheFavicon(faviconUri, diskFavicon);
            return diskFavicon;
        }

        try
        {
            using var cancellation = new CancellationTokenSource(
                TimeSpan.FromSeconds(15));

            using var response = await _httpClient.GetAsync(
                faviconUri,
                HttpCompletionOption.ResponseHeadersRead,
                cancellation.Token);

            if (!response.IsSuccessStatusCode ||
                response.Content.Headers.ContentType?.MediaType is not string mediaType ||
                !mediaType.StartsWith("image/", StringComparison.OrdinalIgnoreCase) ||
                response.Content.Headers.ContentLength > 1024 * 1024)
            {
                return null;
            }

            byte[] bytes = await response.Content.ReadAsByteArrayAsync(
                cancellation.Token);

            if (bytes.Length == 0 || bytes.Length > 1024 * 1024)
                return null;

            var bitmap = new BitmapImage();

            using var stream = new MemoryStream(bytes);

            await bitmap.SetSourceAsync(
                stream.AsRandomAccessStream());

            CacheFavicon(faviconUri, bitmap);
            await SaveFaviconToDiskAsync(faviconUri, bytes);

            FaviconCacheChanged?.Invoke(this, EventArgs.Empty);

            return bitmap;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(
                $"Failed to retrieve 32x32 favorite favicon: {ex}");

            return null;
        }
    }

    private async Task<BitmapImage?> GetSuggestionFaviconAsync(Uri target)
    {
        if (target.Scheme != Uri.UriSchemeHttp &&
            target.Scheme != Uri.UriSchemeHttps)
        {
            return null;
        }

        await EnsureFaviconIndexLoadedAsync();

        string host = GetFaviconHost(target);

        if (_faviconUrisByHost.TryGetValue(host, out string? faviconUri))
        {
            TouchFaviconHost(host);

            if (TryGetCachedFavicon(faviconUri, out var cached) &&
                cached is not null)
            {
                return cached;
            }

            BitmapImage? diskFavicon = await LoadFaviconFromDiskAsync(faviconUri);

            if (diskFavicon is not null)
            {
                CacheFavicon(faviconUri, diskFavicon);
                return diskFavicon;
            }

            BitmapImage? favicon = await DownloadFaviconAsync(faviconUri);

            if (favicon is not null)
                return favicon;
        }

        string defaultFaviconUri = new Uri(
            target.GetLeftPart(UriPartial.Authority) + "/favicon.ico")
            .AbsoluteUri;

        BitmapImage? downloadedFavicon = await DownloadFaviconAsync(
            defaultFaviconUri);

        if (downloadedFavicon is not null)
            await RememberFaviconForHostAsync(target, defaultFaviconUri);

        return downloadedFavicon;
    }

    private async Task<BitmapImage?> DownloadFaviconAsync(string faviconUri)
    {
        try
        {
            using var cancellation = new CancellationTokenSource(
                TimeSpan.FromSeconds(5));
            using var request = new HttpRequestMessage(HttpMethod.Get, faviconUri);

            request.Headers.TryAddWithoutValidation(
                "User-Agent",
                "Mozilla/5.0 (Windows NT 10.0; Win64; x64) " +
                "AppleWebKit/537.36 (KHTML, like Gecko) Chrome/154 Safari/537.36");

            using HttpResponseMessage response = await _httpClient.SendAsync(
                request,
                HttpCompletionOption.ResponseHeadersRead,
                cancellation.Token);

            if (!response.IsSuccessStatusCode ||
                response.Content.Headers.ContentLength > 1024 * 1024)
            {
                return null;
            }

            byte[] bytes = await response.Content.ReadAsByteArrayAsync(
                cancellation.Token);

            if (bytes.Length == 0 || bytes.Length > 1024 * 1024)
                return null;

            var bitmap = new BitmapImage();
            using var stream = new MemoryStream(bytes);

            await bitmap.SetSourceAsync(stream.AsRandomAccessStream());

            CacheFavicon(faviconUri, bitmap);
            await SaveFaviconToDiskAsync(faviconUri, bytes);
            FaviconCacheChanged?.Invoke(this, EventArgs.Empty);

            return bitmap;
        }
        catch
        {
            return null;
        }
    }

    private async Task TrimFaviconDiskCacheAsync()
    {
        try
        {
            await EnsureFaviconIndexLoadedAsync();
            var evictedFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var files = new DirectoryInfo(Paths.FaviconCache)
                .EnumerateFiles("*.png")
                .Select(file => new
                {
                    File = file,
                    Size = file.Length,
                    LastAccess = file.LastAccessTimeUtc
                })
                .OrderBy(file => file.LastAccess)
                .ToList();

            long totalBytes = files.Sum(file => file.Size);
            int count = files.Count;

            foreach (var item in files)
            {
                if (count <= MaxDiskFavicons &&
                    totalBytes <= MaxDiskFaviconBytes)
                {
                    break;
                }

                try
                {
                    item.File.Delete();
                    evictedFiles.Add(item.File.Name);
                    totalBytes -= item.Size;
                    count--;
                }
                catch { }
            }

            if (evictedFiles.Count > 0)
            {
                foreach (string host in _faviconUrisByHost
                             .Where(pair => evictedFiles.Contains(
                                 Path.GetFileName(GetFaviconPath(pair.Value))))
                             .Select(pair => pair.Key)
                             .ToList())
                {
                    RemoveFaviconHost(host);
                    _faviconIndexDirty = true;
                }

                if (_faviconIndexDirty)
                    ScheduleFaviconIndexSave();
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(
                $"failed to trim favicon cache {ex}");
        }
    }

    private async Task RememberFaviconForHostAsync(
        Uri? pageUri,
        string faviconUri)
    {
        if (pageUri is null || string.IsNullOrWhiteSpace(pageUri.Host))
            return;

        await EnsureFaviconIndexLoadedAsync();

        string host = GetFaviconHost(pageUri);

        if (_faviconUrisByHost.TryGetValue(host, out string? current) &&
            string.Equals(current, faviconUri, StringComparison.OrdinalIgnoreCase))
        {
            TouchFaviconHost(host);
            return;
        }

        SetFaviconHost(host, faviconUri);
        ScheduleFaviconIndexSave();
    }

    private void SetFaviconHost(string host, string faviconUri)
    {
        _faviconUrisByHost[host] = faviconUri;
        TouchFaviconHost(host);

        while (_faviconUrisByHost.Count > MaxFaviconHostMappings &&
               _faviconHostLru.Last is { } oldest)
        {
            RemoveFaviconHost(oldest.Value);
        }
    }

    private void TouchFaviconHost(string host)
    {
        if (_faviconHostNodes.TryGetValue(host, out var node))
        {
            _faviconHostLru.Remove(node);
            _faviconHostLru.AddFirst(node);
        }
        else
        {
            _faviconHostNodes[host] = _faviconHostLru.AddFirst(host);
        }
    }

    private void RemoveFaviconHost(string host)
    {
        _faviconUrisByHost.Remove(host);
        if (_faviconHostNodes.Remove(host, out var node))
            _faviconHostLru.Remove(node);
    }

    private async Task EnsureFaviconIndexLoadedAsync()
    {
        if (_faviconIndexLoaded)
            return;

        await _faviconIndexLock.WaitAsync();

        try
        {
            if (_faviconIndexLoaded)
                return;

            int generation = _faviconIndexGeneration;
            bool rewrite = false;
            string path = GetFaviconIndexPath();
            string legacyPath = GetLegacyFaviconIndexPath();

            if (File.Exists(path))
            {
                var entries = MessagePackSerializer.Deserialize<Dictionary<string, string>>(
                    await File.ReadAllBytesAsync(path),
                    _faviconIndexOptions);

                if (generation != _faviconIndexGeneration)
                    return;

                if (entries is not null)
                {
                    rewrite = entries.Count > MaxFaviconHostMappings;
                    foreach ((string host, string faviconUri) in entries)
                    {
                        if (!string.IsNullOrWhiteSpace(host) && !string.IsNullOrWhiteSpace(faviconUri))
                            SetFaviconHost(host, faviconUri);
                    }
                }

                if (File.Exists(legacyPath))
                    File.Delete(legacyPath);
            }
            else if (File.Exists(legacyPath))
            {
                string json = await File.ReadAllTextAsync(legacyPath);
                var entries = JsonSerializer.Deserialize<Dictionary<string, string>>(json);

                if (generation != _faviconIndexGeneration)
                    return;

                if (entries is not null)
                {
                    foreach ((string host, string faviconUri) in entries)
                    {
                        if (!string.IsNullOrWhiteSpace(host) && !string.IsNullOrWhiteSpace(faviconUri))
                            SetFaviconHost(host, faviconUri);
                    }

                    await WriteFaviconIndexAsync(path, generation);
                    if (generation == _faviconIndexGeneration && File.Exists(legacyPath))
                        File.Delete(legacyPath);
                }
            }

            if (rewrite)
                await WriteFaviconIndexAsync(path, generation);

            _faviconIndexLoaded = true;
        }
        catch
        {
            _faviconIndexLoaded = true;
        }
        finally
        {
            _faviconIndexLock.Release();
        }
    }

    private void ScheduleFaviconIndexSave()
    {
        _faviconIndexDirty = true;
        if (_faviconIndexSaveScheduled)
            return;

        _faviconIndexSaveScheduled = true;
        _ = SaveFaviconIndexSoonAsync();
    }

    private async Task SaveFaviconIndexSoonAsync()
    {
        try
        {
            while (_faviconIndexDirty)
            {
                await Task.Delay(TimeSpan.FromSeconds(1));
                await _faviconIndexLock.WaitAsync();
                try
                {
                    if (!_faviconIndexDirty)
                        continue;

                    _faviconIndexDirty = false;
                    await WriteFaviconIndexAsync(GetFaviconIndexPath(), _faviconIndexGeneration);
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"Failed to save favicon index: {ex}");
                }
                finally
                {
                    _faviconIndexLock.Release();
                }
            }
        }
        finally
        {
            _faviconIndexSaveScheduled = false;
        }
    }

    private async Task WriteFaviconIndexAsync(string path, int generation)
    {
        // Persist oldest first so loading reconstructs the same recency order.
        var ordered = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string host in _faviconHostLru.Reverse())
            ordered[host] = _faviconUrisByHost[host];

        byte[] data = MessagePackSerializer.Serialize(ordered, _faviconIndexOptions);
        string temporaryPath = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllBytesAsync(temporaryPath, data);
            if (generation == _faviconIndexGeneration)
                File.Move(temporaryPath, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporaryPath))
                File.Delete(temporaryPath);
        }
    }

    private string GetFaviconIndexPath() =>
        Path.Combine(Paths.FaviconCache, "hosts.msgpack");

    private string GetLegacyFaviconIndexPath() =>
        Path.Combine(Paths.FaviconCache, "hosts.json");

    private static string GetFaviconHost(Uri uri) =>
        uri.Host.StartsWith("www.", StringComparison.OrdinalIgnoreCase)
            ? uri.Host[4..]
            : uri.Host;

    public void ClearFaviconCache()
    {
        _faviconCache.Clear();
        _faviconLru.Clear();
        _faviconLruNodes.Clear();
        _faviconUrisByHost.Clear();
        _faviconHostLru.Clear();
        _faviconHostNodes.Clear();
        _faviconIndexDirty = false;
        ++_faviconIndexGeneration;
        _faviconIndexLoaded = true;

        try
        {
            if (Directory.Exists(Paths.FaviconCache))
            {
                foreach (string file in Directory.EnumerateFiles(
                    Paths.FaviconCache,
                    "*"))
                {
                    try
                    {
                        File.Delete(file);
                    }
                    catch { }
                }
            }
        }
        catch
        {
            // Nothing Ever Happens
        }

        FaviconCacheChanged?.Invoke(this, EventArgs.Empty);
    }
}
