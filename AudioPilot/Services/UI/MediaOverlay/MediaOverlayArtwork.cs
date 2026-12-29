using System.Buffers;
using System.IO;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Windows.Storage.Streams;

namespace AudioPilot.Services.UI.MediaOverlay;

internal static class MediaOverlayArtwork
{
    private const int MaxBytes = 4 * 1024 * 1024;
    private const int MaxSourceDimension = 4096;
    private const int DecodeDimension = 192;
    private const int MaxCachedEntries = 6;
    private const long CacheEntryTtlMs = 180_000;
    private static readonly SemaphoreSlim ReaderSlots = new(2);
    private static readonly Lock CacheSync = new();
    private static int _cacheGeneration;
    private static readonly LinkedList<CacheEntry> CacheLru = [];
    private static readonly Dictionary<ArtworkCacheKey, LinkedListNode<CacheEntry>> CacheIndex = [];

    internal readonly record struct ArtworkCacheKey(string Source, string Title, string Artist, string Album)
    {
        public bool Equals(ArtworkCacheKey other) =>
            StringComparer.OrdinalIgnoreCase.Equals(Source, other.Source) &&
            StringComparer.OrdinalIgnoreCase.Equals(Title, other.Title) &&
            StringComparer.OrdinalIgnoreCase.Equals(Artist, other.Artist) &&
            StringComparer.OrdinalIgnoreCase.Equals(Album, other.Album);

        public override int GetHashCode()
        {
            HashCode hash = new();
            hash.Add(Source, StringComparer.OrdinalIgnoreCase);
            hash.Add(Title, StringComparer.OrdinalIgnoreCase);
            hash.Add(Artist, StringComparer.OrdinalIgnoreCase);
            hash.Add(Album, StringComparer.OrdinalIgnoreCase);
            return hash.ToHashCode();
        }
    }
    private sealed record CacheEntry(ArtworkCacheKey Key, BitmapSource Image, long ExpiresTick64);

    internal static bool TryGetCached(string? title, string? artist, out BitmapSource? image, string? sourceAppUserModelId = null, string? albumTitle = null)
    {
        image = null;
        if (!TryBuildCacheKey(title, artist, sourceAppUserModelId, albumTitle, out ArtworkCacheKey key)) return false;
        long now = Environment.TickCount64;
        lock (CacheSync)
        {
            if (!CacheIndex.TryGetValue(key, out LinkedListNode<CacheEntry>? node)) return false;
            if (node.Value.ExpiresTick64 <= now)
            {
                CacheIndex.Remove(key);
                CacheLru.Remove(node);
                return false;
            }

            if (node != CacheLru.First)
            {
                CacheLru.Remove(node);
                CacheLru.AddFirst(node);
            }

            image = node.Value.Image;
            return true;
        }
    }

    internal static void ClearCache()
    {
        lock (CacheSync)
        {
            _cacheGeneration++;
            CacheIndex.Clear();
            CacheLru.Clear();
        }
    }

    internal static Task<BitmapSource?> LoadAsync(IRandomAccessStreamReference thumbnail, CancellationToken token) =>
        LoadAsync(thumbnail, cacheTitle: null, cacheArtist: null, token);

    internal static Task<BitmapSource?> LoadAsync(
        IRandomAccessStreamReference thumbnail,
        string? cacheTitle,
        string? cacheArtist,
        CancellationToken token,
        string? cacheSourceAppUserModelId = null,
        string? cacheAlbumTitle = null)
    {
        int generation = Volatile.Read(ref _cacheGeneration);
        if (TryGetCached(cacheTitle, cacheArtist, out BitmapSource? cached, cacheSourceAppUserModelId, cacheAlbumTitle))
        {
            return Task.FromResult(cached);
        }

        return Task.Run(async () =>
        {
            await ReaderSlots.WaitAsync(token).ConfigureAwait(false);
            try
            {
                BitmapSource? decoded = await ReadThumbnailAsync(thumbnail, token).ConfigureAwait(false);
                if (decoded != null && !token.IsCancellationRequested &&
                    TryBuildCacheKey(cacheTitle, cacheArtist, cacheSourceAppUserModelId, cacheAlbumTitle, out ArtworkCacheKey key, allowDiscovery: true))
                {
                    StoreCached(key, decoded, generation, token);
                }
                return decoded;
            }
            finally { ReaderSlots.Release(); }
        }, token);
    }

    internal static bool TryBuildCacheKey(string? title, string? artist, string? sourceAppUserModelId, string? albumTitle, out ArtworkCacheKey key, bool allowDiscovery = false)
    {
        if (string.IsNullOrWhiteSpace(title) || !BrowserMediaSourceResolver.Installed.CanReuseArtwork(sourceAppUserModelId, allowDiscovery))
        {
            key = default;
            return false;
        }

        key = new ArtworkCacheKey(
            sourceAppUserModelId?.Trim() ?? string.Empty, title.Trim(),
            artist?.Trim() ?? string.Empty, albumTitle?.Trim() ?? string.Empty);
        return true;
    }

    private static void StoreCached(ArtworkCacheKey key, BitmapSource image, int generation, CancellationToken token)
    {
        long now = Environment.TickCount64;
        long expires = now + CacheEntryTtlMs;
        lock (CacheSync)
        {
            if (generation != _cacheGeneration || token.IsCancellationRequested) return;
            if (CacheIndex.TryGetValue(key, out LinkedListNode<CacheEntry>? existing))
            {
                existing.Value = new CacheEntry(key, image, expires);
                if (existing != CacheLru.First)
                {
                    CacheLru.Remove(existing);
                    CacheLru.AddFirst(existing);
                }
                return;
            }

            LinkedListNode<CacheEntry> node = CacheLru.AddFirst(new CacheEntry(key, image, expires));
            CacheIndex[key] = node;
            while (CacheLru.Count > MaxCachedEntries && CacheLru.Last is { } oldest)
            {
                CacheIndex.Remove(oldest.Value.Key);
                CacheLru.RemoveLast();
            }
        }
    }

    private static async Task<BitmapSource?> ReadThumbnailAsync(IRandomAccessStreamReference thumbnail, CancellationToken token)
    {
        using var providerCancellation = new CancellationTokenSource();
        Task providerCallbacks = Task.CompletedTask;
        // WinRT's AsTask calls the provider synchronously on cancellation. The UI token
        // only schedules that work so the overlay can stop waiting independently.
        var registration = token.UnsafeRegister(_ => providerCallbacks = providerCancellation.CancelAsync(), null);
        CancellationToken providerToken = providerCancellation.Token;
        IRandomAccessStreamWithContentType? stream = null;
        IInputStream? input = null;
        DataReader? reader = null;
        try
        {
            token.ThrowIfCancellationRequested();
            stream = await thumbnail.OpenReadAsync().AsTask(providerToken).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            ulong size = stream.Size;
            if (size is 0 or > MaxBytes) return null;
            uint length = (uint)size;
            input = stream.GetInputStreamAt(0);
            reader = new DataReader(input);
            if (await reader.LoadAsync(length).AsTask(providerToken).ConfigureAwait(false) != length) return null;
            token.ThrowIfCancellationRequested();
            byte[] bytes = ArrayPool<byte>.Shared.Rent((int)length);
            try
            {
                reader.ReadBuffer(length).CopyTo(bytes.AsSpan(0, (int)length));
                token.ThrowIfCancellationRequested();
                return Decode(bytes, (int)length);
            }
            finally { ArrayPool<byte>.Shared.Return(bytes, clearArray: true); }
        }
        finally
        {
            using (stream)
            using (input)
            using (reader)
            {
                // Settle the forwarder first so it cannot race publishing the callback task.
                // Keep the streams, token, and reader slot until any provider callbacks return.
                await registration.DisposeAsync().ConfigureAwait(false);
                await providerCallbacks.ConfigureAwait(false);
            }
        }
    }

    internal static BitmapSource? Decode(byte[] bytes, int length)
    {
        if (length is <= 0 or > MaxBytes) return null;

        using var stream = new MemoryStream(bytes, 0, length, writable: false);
        var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.OnDemand);
        if (decoder.Frames.Count == 0) return null;
        BitmapFrame frame = decoder.Frames[0];
        int width = frame.PixelWidth, height = frame.PixelHeight;
        if (width is <= 0 or > MaxSourceDimension || height is <= 0 or > MaxSourceDimension) return null;

        stream.Position = 0;
        var bitmap = new BitmapImage();
        bitmap.BeginInit();
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        if (width >= height) bitmap.DecodePixelWidth = Math.Min(width, DecodeDimension);
        else bitmap.DecodePixelHeight = Math.Min(height, DecodeDimension);
        bitmap.StreamSource = stream;
        bitmap.EndInit();
        if (bitmap.PixelWidth is <= 0 or > DecodeDimension || bitmap.PixelHeight is <= 0 or > DecodeDimension) return null;

        // Keep only the displayed pixels alive. BitmapImage retains its input stream.
        var converted = new FormatConvertedBitmap(bitmap, PixelFormats.Pbgra32, null, 0);
        int stride = converted.PixelWidth * 4;
        byte[] pixels = ArrayPool<byte>.Shared.Rent(stride * converted.PixelHeight);
        try
        {
            converted.CopyPixels(pixels, stride, 0);
            var image = BitmapSource.Create(converted.PixelWidth, converted.PixelHeight, 96, 96,
                PixelFormats.Pbgra32, null, pixels, stride);
            image.Freeze();
            return image;
        }
        finally { ArrayPool<byte>.Shared.Return(pixels, clearArray: true); }
    }
}
