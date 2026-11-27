namespace Watchtower.Draft.Vision.Simulation;

/// <summary>How a synthetic slot is rendered.</summary>
public sealed record SlotRender
{
    /// <summary>Slot size in screen pixels (62×36 at 1080p, 83×48 at 1440p, 124×72 at 4K).</summary>
    public int Width { get; init; } = 62;

    public int Height { get; init; } = 36;

    /// <summary>Where the portrait sits inside the box (screen pixels; calibration error).</summary>
    public int OffsetX { get; init; }

    public int OffsetY { get; init; }

    /// <summary>Brightness gain and gamma (game rendering, HDR, monitor settings).</summary>
    public double Gain { get; init; } = 1;

    public double Gamma { get; init; } = 1;

    /// <summary>Pixel noise standard deviation (compression, scaling).</summary>
    public double Noise { get; init; } = 3;

    /// <summary>Soften with a 3×3 box blur (JPEG screenshots, scaling).</summary>
    public bool Blur { get; init; }

    /// <summary>
    /// Mimic a hover / preview: the portrait greyed and darkened toward the background by this much (0-1).
    /// A real Dota hover may look different; real screenshots decide (see PortraitBench).
    /// </summary>
    public double Dim { get; init; }
}

/// <summary>
/// Synthetic top-bar slots made from hero icons, for tests and benchmarks of the portrait matcher where
/// no real draft screenshots are available. Deterministic for a given seed.
/// </summary>
public static class SyntheticSlots
{
    private const byte BackgroundB = 30;
    private const byte BackgroundG = 24;
    private const byte BackgroundR = 20;

    public static BgraImage Portrait(BgraImage icon, SlotRender render, int seed)
    {
        var random = new Random(seed);
        var slot = Background(render.Width, render.Height, random, render.Noise);
        var portrait = icon.Resize(render.Width, render.Height);
        for (var y = 0; y < render.Height; y++)
        {
            var sy = y - render.OffsetY;
            if (sy < 0 || sy >= render.Height)
            {
                continue;
            }

            for (var x = 0; x < render.Width; x++)
            {
                var sx = x - render.OffsetX;
                if (sx < 0 || sx >= render.Width)
                {
                    continue;
                }

                var s = ((sy * render.Width) + sx) * 4;
                var t = ((y * render.Width) + x) * 4;
                double b = portrait.Pixels[s], g = portrait.Pixels[s + 1], r = portrait.Pixels[s + 2];
                if (render.Dim > 0)
                {
                    var grey = (0.299 * r) + (0.587 * g) + (0.114 * b);
                    (r, g, b) = (Lerp(r, grey, render.Dim), Lerp(g, grey, render.Dim), Lerp(b, grey, render.Dim));
                    (r, g, b) = (Lerp(r, BackgroundR, render.Dim * 0.6), Lerp(g, BackgroundG, render.Dim * 0.6), Lerp(b, BackgroundB, render.Dim * 0.6));
                }

                slot.Pixels[t] = Tone(b, render, random);
                slot.Pixels[t + 1] = Tone(g, render, random);
                slot.Pixels[t + 2] = Tone(r, render, random);
            }
        }

        return render.Blur ? BoxBlur(slot) : slot;
    }

    /// <summary>An empty slot: dark UI background with a faint gradient and noise.</summary>
    public static BgraImage Empty(int width, int height, int seed, double noise = 3) =>
        Background(width, height, new Random(seed), noise);

    /// <summary>A random but realistic set of rendering conditions.</summary>
    public static SlotRender Vary(int width, int height, Random random, int maxOffset = 2) => new()
    {
        Width = width,
        Height = height,
        OffsetX = random.Next(-maxOffset, maxOffset + 1),
        OffsetY = random.Next(-maxOffset, maxOffset + 1),
        Gain = 0.85 + (random.NextDouble() * 0.3),
        Gamma = 0.85 + (random.NextDouble() * 0.3),
        Noise = 1 + (random.NextDouble() * 4),
        Blur = random.Next(2) == 0,
    };

    private static BgraImage Background(int width, int height, Random random, double noise)
    {
        var image = BgraImage.Filled(width, height, BackgroundB, BackgroundG, BackgroundR);
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var p = ((y * width) + x) * 4;
                var shade = (y * 10.0 / height) + (Gaussian(random) * noise);
                image.Pixels[p] = Clamp(BackgroundB + shade);
                image.Pixels[p + 1] = Clamp(BackgroundG + shade);
                image.Pixels[p + 2] = Clamp(BackgroundR + shade);
            }
        }

        return image;
    }

    private static byte Tone(double value, SlotRender render, Random random) =>
        Clamp((255 * Math.Pow(Math.Clamp(value / 255, 0, 1), render.Gamma) * render.Gain) + (Gaussian(random) * render.Noise));

    private static BgraImage BoxBlur(BgraImage image)
    {
        var result = new byte[image.Pixels.Length];
        for (var y = 0; y < image.Height; y++)
        {
            for (var x = 0; x < image.Width; x++)
            {
                for (var c = 0; c < 3; c++)
                {
                    int sum = 0, count = 0;
                    for (var dy = -1; dy <= 1; dy++)
                    {
                        for (var dx = -1; dx <= 1; dx++)
                        {
                            var yy = y + dy;
                            var xx = x + dx;
                            if (yy >= 0 && yy < image.Height && xx >= 0 && xx < image.Width)
                            {
                                sum += image.Pixels[(((yy * image.Width) + xx) * 4) + c];
                                count++;
                            }
                        }
                    }

                    var own = image.Pixels[(((y * image.Width) + x) * 4) + c];
                    result[(((y * image.Width) + x) * 4) + c] = (byte)((own + (sum / count)) / 2);
                }

                result[(((y * image.Width) + x) * 4) + 3] = 255;
            }
        }

        return new BgraImage(image.Width, image.Height, result);
    }

    private static double Lerp(double from, double to, double amount) => from + ((to - from) * amount);

    private static byte Clamp(double value) => (byte)Math.Clamp(Math.Round(value), 0, 255);

    private static double Gaussian(Random random)
    {
        var u1 = 1 - random.NextDouble();
        var u2 = random.NextDouble();
        return Math.Sqrt(-2 * Math.Log(u1)) * Math.Cos(2 * Math.PI * u2);
    }
}
