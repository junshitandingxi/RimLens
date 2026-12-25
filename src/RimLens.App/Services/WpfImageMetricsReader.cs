using System.Collections.Concurrent;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using RimLens.Core.Models;

namespace RimLens.App.Services;

public sealed class WpfImageMetricsReader : IImageMetricsReader
{
    private readonly ConcurrentDictionary<string, (DateTime LastWriteUtc, TextureMetrics? Metrics)> _metricsCache =
        new(StringComparer.OrdinalIgnoreCase);

    private readonly ConcurrentDictionary<string, (DateTime LastWriteUtc, BitmapSource? Bitmap)> _bitmapCache =
        new(StringComparer.OrdinalIgnoreCase);

    public TextureMetrics? ReadMetrics(string pngFilePath)
    {
        if (string.IsNullOrWhiteSpace(pngFilePath) || !File.Exists(pngFilePath))
            return null;

        DateTime mtime;
        try { mtime = File.GetLastWriteTimeUtc(pngFilePath); }
        catch { return null; }

        if (_metricsCache.TryGetValue(pngFilePath, out var cached) && cached.LastWriteUtc == mtime)
            return cached.Metrics;

        TextureMetrics? computed = null;
        try
        {
            using var fs = new FileStream(pngFilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var decoder = BitmapDecoder.Create(fs, BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad);
            var frame = decoder.Frames[0];
            var bgra = new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);

            int width = bgra.PixelWidth;
            int height = bgra.PixelHeight;
            int stride = width * 4;
            var pixels = new byte[stride * height];
            bgra.CopyPixels(pixels, stride, 0);

            int minX = width, minY = height, maxX = -1, maxY = -1;
            for (int y = 0; y < height; y++)
            {
                int rowStart = y * stride;
                for (int x = 0; x < width; x++)
                {
                    byte alpha = pixels[rowStart + x * 4 + 3];
                    if (alpha > 10)
                    {
                        if (x < minX) minX = x;
                        if (x > maxX) maxX = x;
                        if (y < minY) minY = y;
                        if (y > maxY) maxY = y;
                    }
                }
            }

            computed = new TextureMetrics
            {
                PixelWidth = width,
                PixelHeight = height,
                HasVisiblePixels = maxX >= minX && maxY >= minY,
                ContentMinX = maxX >= minX ? minX : 0,
                ContentMaxX = maxX >= minX ? maxX : 0,
                ContentMinY = maxY >= minY ? minY : 0,
                ContentMaxY = maxY >= minY ? maxY : 0
            };
        }
        catch
        {
            computed = null;
        }

        _metricsCache[pngFilePath] = (mtime, computed);
        return computed;
    }

    public BitmapSource? LoadBitmap(string? pngFilePath)
    {
        if (string.IsNullOrWhiteSpace(pngFilePath) || !File.Exists(pngFilePath))
            return null;

        DateTime mtime;
        try { mtime = File.GetLastWriteTimeUtc(pngFilePath); }
        catch { return null; }

        if (_bitmapCache.TryGetValue(pngFilePath, out var cached) && cached.LastWriteUtc == mtime)
            return cached.Bitmap;

        BitmapSource? bmp = null;
        try
        {
            var bi = new BitmapImage();
            bi.BeginInit();
            bi.CacheOption = BitmapCacheOption.OnLoad;
            bi.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
            bi.UriSource = new Uri(pngFilePath, UriKind.Absolute);
            bi.EndInit();
            bi.Freeze();
            bmp = bi;
        }
        catch
        {
            bmp = null;
        }

        if (_bitmapCache.Count > 400)
            _bitmapCache.Clear();

        _bitmapCache[pngFilePath] = (mtime, bmp);
        return bmp;
    }

    public void ClearCaches()
    {
        _metricsCache.Clear();
        _bitmapCache.Clear();
    }
}
