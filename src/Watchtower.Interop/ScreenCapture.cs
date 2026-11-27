using System.Runtime.InteropServices;
using Watchtower.Core.Overlay;

namespace Watchtower.Interop;

/// <summary>
/// Copies a rectangle of the composed desktop into memory, like a screenshot tool (GDI BitBlt from the
/// screen DC). It never touches the Dota process or its window: the source is always the desktop, so what
/// is read is exactly what the user sees. Watchtower's overlays are excluded from capture
/// (WDA_EXCLUDEFROMCAPTURE), so they never appear in the copy.
/// </summary>
public static class ScreenCapture
{
    /// <summary>Largest region accepted: the top-bar strip at 8K is far below this.</summary>
    public const int MaxPixels = 16_000_000;

    /// <summary>
    /// Copies <paramref name="region"/> (physical screen pixels) as top-down BGRA rows. Returns null when
    /// the region is empty or too large or the copy fails (e.g. the desktop is locked).
    /// </summary>
    public static unsafe byte[]? CaptureBgra(PixelRect region)
    {
        if (region.IsEmpty || (long)region.Width * region.Height > MaxPixels)
        {
            return null;
        }

        var screen = NativeMethods.GetDC(0); // the screen, never a window
        if (screen == 0)
        {
            return null;
        }

        var memory = (nint)0;
        var bitmap = (nint)0;
        var previous = (nint)0;
        try
        {
            memory = NativeMethods.CreateCompatibleDC(screen);
            if (memory == 0)
            {
                return null;
            }

            var header = new NativeMethods.BitmapInfoHeader
            {
                Size = (uint)sizeof(NativeMethods.BitmapInfoHeader),
                Width = region.Width,
                Height = -region.Height, // negative: top-down rows
                Planes = 1,
                BitCount = 32,
            };
            bitmap = NativeMethods.CreateDIBSection(screen, in header, NativeMethods.DibRgbColors, out var bits, 0, 0);
            if (bitmap == 0 || bits == 0)
            {
                return null;
            }

            previous = NativeMethods.SelectObject(memory, bitmap);
            if (!NativeMethods.BitBlt(memory, 0, 0, region.Width, region.Height, screen, region.X, region.Y, NativeMethods.SrcCopy))
            {
                return null;
            }

            var length = region.Width * region.Height * 4;
            var pixels = GC.AllocateUninitializedArray<byte>(length);
            Marshal.Copy(bits, pixels, 0, length);
            return pixels;
        }
        finally
        {
            if (memory != 0)
            {
                if (previous != 0)
                {
                    NativeMethods.SelectObject(memory, previous);
                }

                NativeMethods.DeleteDC(memory);
            }

            if (bitmap != 0)
            {
                NativeMethods.DeleteObject(bitmap);
            }

            NativeMethods.ReleaseDC(0, screen);
        }
    }
}
