namespace Watchtower.Draft.Vision.Imaging;

/// <summary>
/// A small image as three float planes: luma, red−green and blue−yellow. Built by area-averaging, so a
/// 256×144 icon and a 124×72 screen slot both become the same small grid and can be compared directly.
/// </summary>
public sealed class ColorPlanes
{
    private ColorPlanes(int width, int height)
    {
        Width = width;
        Height = height;
        L = new float[width * height];
        A = new float[width * height];
        B = new float[width * height];
    }

    public int Width { get; }

    public int Height { get; }

    /// <summary>Luma 0-255.</summary>
    public float[] L { get; }

    /// <summary>Red minus green.</summary>
    public float[] A { get; }

    /// <summary>Blue minus the mean of red and green.</summary>
    public float[] B { get; }

    public static ColorPlanes From(BgraImage image, int width, int height)
    {
        var planes = new ColorPlanes(width, height);
        var pixels = image.Pixels;
        var columns = Resampler.Taps(image.Width, width);
        var rows = Resampler.Taps(image.Height, height);
        for (var ty = 0; ty < height; ty++)
        {
            var (y0, wy) = rows[ty];
            for (var tx = 0; tx < width; tx++)
            {
                var (x0, wx) = columns[tx];
                float r = 0, g = 0, b = 0;
                for (var j = 0; j < wy.Length; j++)
                {
                    var p = (((y0 + j) * image.Width) + x0) * 4;
                    for (var k = 0; k < wx.Length; k++, p += 4)
                    {
                        var w = wy[j] * wx[k];
                        b += pixels[p] * w;
                        g += pixels[p + 1] * w;
                        r += pixels[p + 2] * w;
                    }
                }

                var rf = r;
                var gf = g;
                var bf = b;
                var i = (ty * width) + tx;
                planes.L[i] = (0.299f * rf) + (0.587f * gf) + (0.114f * bf);
                planes.A[i] = rf - gf;
                planes.B[i] = bf - ((rf + gf) / 2);
            }
        }

        return planes;
    }

    /// <summary>
    /// The window of a plane as a zero-mean, unit-length vector (for correlation). Returns its standard
    /// deviation too; a flat window gives all zeros.
    /// </summary>
    public static (float[] Vector, double Std) Normalized(float[] plane, int planeWidth, int x0, int y0, int width, int height)
    {
        var vector = new float[width * height];
        double sum = 0;
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var v = plane[((y0 + y) * planeWidth) + x0 + x];
                vector[(y * width) + x] = v;
                sum += v;
            }
        }

        var mean = sum / vector.Length;
        double squares = 0;
        for (var i = 0; i < vector.Length; i++)
        {
            var d = vector[i] - mean;
            vector[i] = (float)d;
            squares += d * d;
        }

        var norm = Math.Sqrt(squares);
        if (norm < 1e-3)
        {
            Array.Clear(vector);
            return (vector, 0);
        }

        for (var i = 0; i < vector.Length; i++)
        {
            vector[i] = (float)(vector[i] / norm);
        }

        return (vector, norm / Math.Sqrt(vector.Length));
    }

    /// <summary>Mean colourfulness (|A| + |B|) / 2 of a window.</summary>
    public double Chroma(int x0, int y0, int width, int height)
    {
        double sum = 0;
        for (var y = 0; y < height; y++)
        {
            var row = ((y0 + y) * Width) + x0;
            for (var x = 0; x < width; x++)
            {
                sum += (Math.Abs(A[row + x]) + Math.Abs(B[row + x])) / 2;
            }
        }

        return sum / (width * height);
    }
}
