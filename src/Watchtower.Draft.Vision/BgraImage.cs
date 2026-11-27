using System.Numerics;
using Watchtower.Core.Overlay;

namespace Watchtower.Draft.Vision;

/// <summary>A 32-bit image in memory, top-down rows of B, G, R, A bytes with no padding.</summary>
public sealed class BgraImage
{
    public BgraImage(int width, int height, byte[] pixels)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        if (pixels.Length != width * height * 4)
        {
            throw new ArgumentException($"Expected {width * height * 4} bytes, got {pixels.Length}.", nameof(pixels));
        }

        Width = width;
        Height = height;
        Pixels = pixels;
    }

    public int Width { get; }

    public int Height { get; }

    public byte[] Pixels { get; }

    public static BgraImage Filled(int width, int height, byte b, byte g, byte r)
    {
        var pixels = new byte[width * height * 4];
        for (var i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = b;
            pixels[i + 1] = g;
            pixels[i + 2] = r;
            pixels[i + 3] = 255;
        }

        return new BgraImage(width, height, pixels);
    }

    public (byte B, byte G, byte R) PixelAt(int x, int y)
    {
        var i = ((y * Width) + x) * 4;
        return (Pixels[i], Pixels[i + 1], Pixels[i + 2]);
    }

    /// <summary>Copies the part of <paramref name="rect"/> (in this image's coordinates) inside the image, or null if none is.</summary>
    public BgraImage? Crop(PixelRect rect)
    {
        var x0 = Math.Max(0, rect.X);
        var y0 = Math.Max(0, rect.Y);
        var x1 = Math.Min(Width, rect.Right);
        var y1 = Math.Min(Height, rect.Bottom);
        if (x1 <= x0 || y1 <= y0)
        {
            return null;
        }

        var width = x1 - x0;
        var height = y1 - y0;
        var result = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        {
            Buffer.BlockCopy(Pixels, (((y0 + y) * Width) + x0) * 4, result, y * width * 4, width * 4);
        }

        return new BgraImage(width, height, result);
    }

    /// <summary>A resized copy (exact box filter: no shift in either direction).</summary>
    public BgraImage Resize(int width, int height)
    {
        var result = new byte[width * height * 4];
        var columns = Imaging.Resampler.Taps(Width, width);
        var rows = Imaging.Resampler.Taps(Height, height);
        for (var ty = 0; ty < height; ty++)
        {
            var (y0, wy) = rows[ty];
            for (var tx = 0; tx < width; tx++)
            {
                var (x0, wx) = columns[tx];
                float b = 0, g = 0, r = 0;
                for (var j = 0; j < wy.Length; j++)
                {
                    var p = (((y0 + j) * Width) + x0) * 4;
                    for (var i = 0; i < wx.Length; i++, p += 4)
                    {
                        var w = wy[j] * wx[i];
                        b += Pixels[p] * w;
                        g += Pixels[p + 1] * w;
                        r += Pixels[p + 2] * w;
                    }
                }

                var t = ((ty * width) + tx) * 4;
                result[t] = (byte)Math.Clamp(Math.Round(b), 0, 255);
                result[t + 1] = (byte)Math.Clamp(Math.Round(g), 0, 255);
                result[t + 2] = (byte)Math.Clamp(Math.Round(r), 0, 255);
                result[t + 3] = 255;
            }
        }

        return new BgraImage(width, height, result);
    }

    /// <summary>Average brightness 0-255 (Rec. 601 luma), from every <paramref name="step"/>-th pixel.</summary>
    public double MeanLuma(int step = 1)
    {
        long sum = 0;
        long count = 0;
        var stride = Math.Max(1, step) * 4;
        for (var i = 0; i < Pixels.Length; i += stride)
        {
            sum += ((Pixels[i] * 29) + (Pixels[i + 1] * 150) + (Pixels[i + 2] * 77)) >> 8;
            count++;
        }

        return (double)sum / count;
    }

    /// <summary>
    /// 64-bit difference hash (9×8 grayscale, each bit = left brighter than right). Nearly identical
    /// images have hashes a few bits apart; used to skip slots that did not change between scans.
    /// </summary>
    public ulong DifferenceHash()
    {
        Span<double> cells = stackalloc double[9 * 8];
        for (var cy = 0; cy < 8; cy++)
        {
            for (var cx = 0; cx < 9; cx++)
            {
                var xStart = cx * Width / 9;
                var xEnd = Math.Max(xStart + 1, (cx + 1) * Width / 9);
                var yStart = cy * Height / 8;
                var yEnd = Math.Max(yStart + 1, (cy + 1) * Height / 8);
                long sum = 0;
                var count = 0;
                for (var y = yStart; y < yEnd && y < Height; y++)
                {
                    for (var x = xStart; x < xEnd && x < Width; x++)
                    {
                        var i = ((y * Width) + x) * 4;
                        sum += ((Pixels[i] * 29) + (Pixels[i + 1] * 150) + (Pixels[i + 2] * 77)) >> 8;
                        count++;
                    }
                }

                cells[(cy * 9) + cx] = count == 0 ? 0 : (double)sum / count;
            }
        }

        ulong hash = 0;
        var bit = 0;
        for (var cy = 0; cy < 8; cy++)
        {
            for (var cx = 0; cx < 8; cx++)
            {
                if (cells[(cy * 9) + cx] > cells[(cy * 9) + cx + 1])
                {
                    hash |= 1UL << bit;
                }

                bit++;
            }
        }

        return hash;
    }

    public static int HashDistance(ulong a, ulong b) => BitOperations.PopCount(a ^ b);
}
