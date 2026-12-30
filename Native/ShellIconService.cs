using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using NothingExplorer.Core.Cache;
using NothingExplorer.Core.Interfaces;
using Vanara.PInvoke;

namespace NothingExplorer.Native;

/// <summary>
/// Extracts crisp native Windows icons and thumbnails using IShellItemImageFactory
/// inside isolated STA workers, backed by an in-memory LRU cache.
/// </summary>
public sealed class ShellIconService : IIconService, IDisposable
{
    private static readonly HashSet<string> PerFileIconExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".lnk", ".ico", ".cur", ".ani", ".url", ".appref-ms",
        ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".webp", ".tif", ".tiff", ".svg",
        ".mp4", ".mkv", ".mov", ".avi", ".wmv", ".webm", ".pdf"
    };

    private readonly StaWorkerExecutor _staExecutor;
    private readonly LruCache<string, BitmapSource> _cache;

    public ShellIconService()
    {
        _staExecutor = new StaWorkerExecutor(workerCount: 2, threadPrefix: "NothingIconSTA");
        _cache = new LruCache<string, BitmapSource>(capacity: 1500, comparer: StringComparer.OrdinalIgnoreCase);
    }

    public async Task<BitmapSource?> GetThumbnailOrIconAsync(
        string fullPath,
        bool isDirectory,
        int pixelSize,
        bool preferThumbnail,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(fullPath) || cancellationToken.IsCancellationRequested)
        {
            return null;
        }

        var cacheKey = BuildCacheKey(fullPath, isDirectory, pixelSize, preferThumbnail);
        if (_cache.TryGet(cacheKey, out var cached))
        {
            return cached;
        }

        var bitmap = await _staExecutor.RunAsync(
            () => ExtractBitmapOnSta(fullPath, pixelSize, preferThumbnail),
            timeout: TimeSpan.FromMilliseconds(1500),
            cancellationToken: cancellationToken).ConfigureAwait(false);

        if (bitmap is not null)
        {
            _cache.Set(cacheKey, bitmap);
        }

        return bitmap;
    }

    public void ClearCache() => _cache.Clear();

    private static string BuildCacheKey(string fullPath, bool isDirectory, int pixelSize, bool preferThumbnail)
    {
        if (isDirectory)
        {
            // Drive roots and special folders can have custom icons; ordinary directories share by path only when thumbnailing.
            if (preferThumbnail || fullPath.Length <= 3)
            {
                return $"DIR|{pixelSize}|{preferThumbnail}|{fullPath}";
            }

            return $"DIR_STD|{pixelSize}";
        }

        var ext = Path.GetExtension(fullPath);
        if (preferThumbnail || string.IsNullOrEmpty(ext) || PerFileIconExtensions.Contains(ext))
        {
            return $"FILE|{pixelSize}|{preferThumbnail}|{fullPath}";
        }

        return $"EXT|{pixelSize}|{ext}";
    }

    private static BitmapSource? ExtractBitmapOnSta(string fullPath, int pixelSize, bool preferThumbnail)
    {
        Shell32.IShellItemImageFactory? factory = null;
        try
        {
            var hr = Shell32.SHCreateItemFromParsingName(
                fullPath,
                null,
                typeof(Shell32.IShellItemImageFactory).GUID,
                out var obj);

            if (hr.Failed || obj is not Shell32.IShellItemImageFactory imageFactory)
            {
                return null;
            }

            factory = imageFactory;

            var flags = preferThumbnail
                ? Shell32.SIIGBF.SIIGBF_RESIZETOFIT | Shell32.SIIGBF.SIIGBF_BIGGERSIZEOK
                : Shell32.SIIGBF.SIIGBF_ICONONLY | Shell32.SIIGBF.SIIGBF_RESIZETOFIT;

            var size = new SIZE(pixelSize, pixelSize);
            var hResult = factory.GetImage(size, flags, out var hBitmap);

            if (hResult.Failed && preferThumbnail)
            {
                // Fallback to icon-only if thumbnail extraction is unsupported for this file type.
                hResult = factory.GetImage(
                    size,
                    Shell32.SIIGBF.SIIGBF_ICONONLY | Shell32.SIIGBF.SIIGBF_RESIZETOFIT,
                    out hBitmap);
            }

            if (hResult.Failed || hBitmap.IsNull)
            {
                return null;
            }

            try
            {
                var source = Imaging.CreateBitmapSourceFromHBitmap(
                    hBitmap.DangerousGetHandle(),
                    IntPtr.Zero,
                    Int32Rect.Empty,
                    BitmapSizeOptions.FromEmptyOptions());

                source.Freeze();
                return source;
            }
            finally
            {
                hBitmap.Dispose();
            }
        }
        catch
        {
            return null;
        }
        finally
        {
            if (factory is not null)
            {
                Marshal.ReleaseComObject(factory);
            }
        }
    }

    public void Dispose()
    {
        _staExecutor.Dispose();
    }
}
