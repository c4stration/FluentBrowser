using Microsoft.UI.Xaml.Media.Imaging;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using Windows.Storage;

namespace FluentBrowser.Pages;

// Used on the UI thread, where WinUI image sources are created and consumed.
internal static class StartPageImageCache
{
    private const int MaximumEntries = 64;

    private readonly record struct ImageKey(
        string Path,
        int DecodeWidth,
        long Length,
        long LastWriteTicks);

    private static readonly Dictionary<ImageKey, WeakReference<BitmapImage>> Images = new();
    private sealed class ImageLoad
    {
        public CancellationTokenSource Cancellation { get; } = new();
        public Task<BitmapImage> Task { get; }
        public int Waiters { get; set; }

        public ImageLoad(string path, int decodeWidth)
        {
            Task = DecodeAsync(path, decodeWidth, Cancellation.Token);
        }
    }

    private static readonly Dictionary<ImageKey, ImageLoad> Loading = new();

    public static BitmapImage? GetThumbnail(string path, int decodeWidth)
    {
        try
        {
            ImageKey key = GetKey(path, decodeWidth);
            if (TryGetImage(key, out BitmapImage? image))
                return image;

            image = new BitmapImage
            {
                DecodePixelWidth = decodeWidth,
                UriSource = new Uri(path, UriKind.Absolute)
            };
            Remember(key, image);
            return image;
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    public static async Task<BitmapImage> LoadAsync(
        string path,
        int decodeWidth,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ImageKey key = GetKey(path, decodeWidth);

        if (TryGetImage(key, out BitmapImage? image))
            return image!;

        if (!Loading.TryGetValue(key, out ImageLoad? loading))
        {
            loading = new ImageLoad(path, decodeWidth);
            Loading[key] = loading;
            _ = FinishLoadingAsync(key, loading);
        }

        loading.Waiters++;
        try
        {
            return await loading.Task.WaitAsync(cancellationToken);
        }
        finally
        {
            loading.Waiters--;
            if (loading.Waiters == 0 && !loading.Task.IsCompleted &&
                Loading.TryGetValue(key, out ImageLoad? current) &&
                ReferenceEquals(current, loading))
            {
                Loading.Remove(key);
                loading.Cancellation.Cancel();
            }
        }
    }

    private static async Task<BitmapImage> DecodeAsync(
        string path,
        int decodeWidth,
        CancellationToken cancellationToken)
    {
        StorageFile file = await StorageFile.GetFileFromPathAsync(path).AsTask(cancellationToken);
        using var stream = await file.OpenAsync(FileAccessMode.Read).AsTask(cancellationToken);
        var image = new BitmapImage { DecodePixelWidth = decodeWidth };
        await image.SetSourceAsync(stream).AsTask(cancellationToken);
        return image;
    }

    private static async Task FinishLoadingAsync(ImageKey key, ImageLoad loading)
    {
        try
        {
            BitmapImage image = await loading.Task;
            if (Loading.TryGetValue(key, out ImageLoad? current) && ReferenceEquals(current, loading))
                Remember(key, image);
        }
        catch
        {
            // The caller observes the decode failure.
        }
        finally
        {
            if (Loading.TryGetValue(key, out ImageLoad? current) && ReferenceEquals(current, loading))
                Loading.Remove(key);

            loading.Cancellation.Dispose();
        }
    }

    private static ImageKey GetKey(string path, int decodeWidth)
    {
        var file = new FileInfo(path);
        return new ImageKey(
            file.FullName.ToUpperInvariant(),
            decodeWidth,
            file.Length,
            file.LastWriteTimeUtc.Ticks);
    }

    private static bool TryGetImage(ImageKey key, out BitmapImage? image)
    {
        image = null;
        return Images.TryGetValue(key, out WeakReference<BitmapImage>? reference) &&
               reference.TryGetTarget(out image);
    }

    private static void Remember(ImageKey key, BitmapImage image)
    {
        foreach (ImageKey stale in Images
                     .Where(pair => !pair.Value.TryGetTarget(out _))
                     .Select(pair => pair.Key)
                     .ToList())
        {
            Images.Remove(stale);
        }

        if (Images.Count >= MaximumEntries && !Images.ContainsKey(key))
            Images.Remove(Images.Keys.First());

        // Pages own the sources they display; the cache must not keep them alive.
        Images[key] = new WeakReference<BitmapImage>(image);
    }
}
