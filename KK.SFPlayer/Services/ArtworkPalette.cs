using System;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace KK.SFPlayer.Services
{
    internal static class ArtworkPalette
    {
        public static Color GetAccent(Bitmap? artwork)
        {
            var fallback = Color.FromRgb(139, 92, 246);
            if (artwork is null)
            {
                return fallback;
            }
            try
            {
                using var pixels = new WriteableBitmap(artwork.PixelSize, new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Unpremul);
                using var frame = pixels.Lock();
                artwork.CopyPixels(frame);
                var bytes = new byte[frame.RowBytes * frame.Size.Height];
                Marshal.Copy(frame.Address, bytes, 0, bytes.Length);
                return AnalyzePixels(bytes, frame.Size, frame.RowBytes);
            }
            catch (Exception exception) when (exception is InvalidOperationException or NotSupportedException or ArgumentException)
            {
                return fallback;
            }
        }

        internal static Color AnalyzePixels(ReadOnlySpan<byte> bytes, PixelSize size, int rowBytes)
        {
            var counts = new int[4096];
            var red = new int[4096];
            var green = new int[4096];
            var blue = new int[4096];
            var step = Math.Max(1, Math.Max(size.Width, size.Height) / 32);
            var best = -1;
            var bestWeight = 0d;
            for (var y = 0; y < size.Height; y += step)
            {
                for (var x = 0; x < size.Width; x += step)
                {
                    var offset = y * rowBytes + x * 4;
                    var b = bytes[offset];
                    var g = bytes[offset + 1];
                    var r = bytes[offset + 2];
                    var high = Math.Max(r, Math.Max(g, b));
                    var low = Math.Min(r, Math.Min(g, b));
                    if (bytes[offset + 3] < 128 || high < 24 || low > 232)
                    {
                        continue;
                    }
                    var bucket = ((r >> 4) << 8) | ((g >> 4) << 4) | (b >> 4);
                    counts[bucket]++;
                    red[bucket] += r;
                    green[bucket] += g;
                    blue[bucket] += b;
                    var weight = counts[bucket] * (1 + (double)(high - low) / high);
                    if (weight > bestWeight)
                    {
                        bestWeight = weight;
                        best = bucket;
                    }
                }
            }
            return best < 0 ? Color.FromRgb(95, 98, 110) : Color.FromRgb(
                (byte)(red[best] / counts[best]),
                (byte)(green[best] / counts[best]),
                (byte)(blue[best] / counts[best]));
        }
    }
}
