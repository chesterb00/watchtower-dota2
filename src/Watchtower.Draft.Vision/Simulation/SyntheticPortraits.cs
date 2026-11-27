namespace Watchtower.Draft.Vision.Simulation;

/// <summary>
/// Made-up "hero portraits" (256×144): a gradient background with coloured shapes and texture. Every
/// fifth hero is a near-twin of the previous one (same picture, one shape moved and recoloured) to test
/// that look-alikes are never confused. Deterministic. For tests and benchmarks (Valve portraits cannot be
/// committed).
/// </summary>
public static class SyntheticPortraits
{
    public static IReadOnlyList<(int Id, BgraImage Icon)> Make(int count = 60, int seed = 5)
    {
        var random = new Random(seed);
        var result = new List<(int, BgraImage)>();
        for (var i = 0; i < count; i++)
        {
            var id = i + 1;
            result.Add(i % 5 == 4 ? (id, Twin(result[^1].Item2, random)) : (id, Portrait(random)));
        }

        return result;
    }

    private static BgraImage Portrait(Random random)
    {
        var image = BgraImage.Filled(256, 144, 0, 0, 0);
        var (c1, c2) = (Colour(random), Colour(random));
        for (var y = 0; y < 144; y++)
        {
            for (var x = 0; x < 256; x++)
            {
                var t = (x + y) / 400.0;
                Set(image, x, y, Mix(c1, c2, t), random.Next(-6, 7));
            }
        }

        for (var s = 0; s < 7; s++)
        {
            Ellipse(image, random.Next(0, 256), random.Next(0, 144), random.Next(15, 70), random.Next(10, 50), Colour(random), random);
        }

        return image;
    }

    private static BgraImage Twin(BgraImage original, Random random)
    {
        var copy = new BgraImage(original.Width, original.Height, (byte[])original.Pixels.Clone());
        Ellipse(copy, random.Next(60, 200), random.Next(30, 110), 40, 30, Colour(random), random);
        return copy;
    }

    private static void Ellipse(BgraImage image, int cx, int cy, int rx, int ry, (int R, int G, int B) colour, Random random)
    {
        for (var y = Math.Max(0, cy - ry); y < Math.Min(144, cy + ry); y++)
        {
            for (var x = Math.Max(0, cx - rx); x < Math.Min(256, cx + rx); x++)
            {
                var dx = (x - cx) / (double)rx;
                var dy = (y - cy) / (double)ry;
                if ((dx * dx) + (dy * dy) <= 1)
                {
                    Set(image, x, y, Mix(colour, (0, 0, 0), ((dx * dx) + (dy * dy)) * 0.5), random.Next(-8, 9));
                }
            }
        }
    }

    private static (int R, int G, int B) Colour(Random random) => (random.Next(20, 236), random.Next(20, 236), random.Next(20, 236));

    private static (int R, int G, int B) Mix((int R, int G, int B) a, (int R, int G, int B) b, double t) =>
        ((int)(a.R + ((b.R - a.R) * t)), (int)(a.G + ((b.G - a.G) * t)), (int)(a.B + ((b.B - a.B) * t)));

    private static void Set(BgraImage image, int x, int y, (int R, int G, int B) c, int noise)
    {
        var p = ((y * image.Width) + x) * 4;
        image.Pixels[p] = (byte)Math.Clamp(c.B + noise, 0, 255);
        image.Pixels[p + 1] = (byte)Math.Clamp(c.G + noise, 0, 255);
        image.Pixels[p + 2] = (byte)Math.Clamp(c.R + noise, 0, 255);
    }
}
