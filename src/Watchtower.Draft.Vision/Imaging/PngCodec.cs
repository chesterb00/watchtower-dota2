using System.Buffers.Binary;
using System.IO.Compression;

namespace Watchtower.Draft.Vision.Imaging;

/// <summary>
/// Minimal PNG reader/writer for hero portraits and slot crops: 8-bit greyscale, RGB, palette, grey+alpha
/// and RGBA, non-interlaced (what Valve's CDN serves). Managed code only, so the vision library needs no
/// imaging package. Transparent pixels are composited over black.
/// </summary>
public static class PngCodec
{
    private static readonly byte[] Signature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    public static BgraImage Decode(string path) => Decode(File.ReadAllBytes(path));

    public static BgraImage Decode(ReadOnlySpan<byte> png)
    {
        if (png.Length < Signature.Length + 12 || !png[..8].SequenceEqual(Signature))
        {
            throw new InvalidDataException("Not a PNG file.");
        }

        int width = 0, height = 0, colorType = -1;
        byte[]? palette = null;
        byte[]? paletteAlpha = null;
        using var compressed = new MemoryStream();
        var offset = 8;
        while (offset + 12 <= png.Length)
        {
            var length = BinaryPrimitives.ReadInt32BigEndian(png[offset..]);
            if (length < 0 || offset + 12 + length > png.Length)
            {
                throw new InvalidDataException("Truncated PNG chunk.");
            }

            var type = System.Text.Encoding.ASCII.GetString(png.Slice(offset + 4, 4));
            var data = png.Slice(offset + 8, length);
            switch (type)
            {
                case "IHDR":
                    width = BinaryPrimitives.ReadInt32BigEndian(data);
                    height = BinaryPrimitives.ReadInt32BigEndian(data[4..]);
                    var bitDepth = data[8];
                    colorType = data[9];
                    var interlace = data[12];
                    if (bitDepth != 8 || interlace != 0 || colorType is not (0 or 2 or 3 or 4 or 6))
                    {
                        throw new InvalidDataException($"Unsupported PNG (bit depth {bitDepth}, colour type {colorType}, interlace {interlace}).");
                    }

                    if (width <= 0 || height <= 0 || (long)width * height > 50_000_000)
                    {
                        throw new InvalidDataException("Unsupported PNG size.");
                    }

                    break;
                case "PLTE":
                    palette = data.ToArray();
                    break;
                case "tRNS":
                    paletteAlpha = data.ToArray();
                    break;
                case "IDAT":
                    compressed.Write(data);
                    break;
                case "IEND":
                    offset = png.Length;
                    continue;
            }

            offset += 12 + length;
        }

        if (width == 0 || colorType < 0)
        {
            throw new InvalidDataException("PNG without a header.");
        }

        var channels = colorType switch { 0 => 1, 2 => 3, 3 => 1, 4 => 2, _ => 4 };
        var stride = width * channels;
        var raw = new byte[(stride + 1) * height];
        compressed.Position = 0;
        using (var inflater = new ZLibStream(compressed, CompressionMode.Decompress))
        {
            inflater.ReadExactly(raw);
        }

        Unfilter(raw, stride, height, channels);

        var pixels = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        {
            var row = (y * (stride + 1)) + 1;
            for (var x = 0; x < width; x++)
            {
                byte r, g, b, a;
                var s = row + (x * channels);
                switch (colorType)
                {
                    case 0:
                        r = g = b = raw[s];
                        a = 255;
                        break;
                    case 2:
                        (r, g, b, a) = (raw[s], raw[s + 1], raw[s + 2], (byte)255);
                        break;
                    case 3:
                        var index = raw[s];
                        if (palette is null || (index * 3) + 2 >= palette.Length)
                        {
                            throw new InvalidDataException("PNG palette index out of range.");
                        }

                        (r, g, b) = (palette[index * 3], palette[(index * 3) + 1], palette[(index * 3) + 2]);
                        a = paletteAlpha is not null && index < paletteAlpha.Length ? paletteAlpha[index] : (byte)255;
                        break;
                    case 4:
                        r = g = b = raw[s];
                        a = raw[s + 1];
                        break;
                    default:
                        (r, g, b, a) = (raw[s], raw[s + 1], raw[s + 2], raw[s + 3]);
                        break;
                }

                var p = ((y * width) + x) * 4;
                pixels[p] = (byte)(b * a / 255);
                pixels[p + 1] = (byte)(g * a / 255);
                pixels[p + 2] = (byte)(r * a / 255);
                pixels[p + 3] = 255;
            }
        }

        return new BgraImage(width, height, pixels);
    }

    /// <summary>Writes an RGB PNG (no filtering): for slot crops used as a test corpus.</summary>
    public static byte[] Encode(BgraImage image)
    {
        var stride = image.Width * 3;
        var raw = new byte[(stride + 1) * image.Height];
        for (var y = 0; y < image.Height; y++)
        {
            var row = y * (stride + 1);
            for (var x = 0; x < image.Width; x++)
            {
                var p = ((y * image.Width) + x) * 4;
                raw[row + 1 + (x * 3)] = image.Pixels[p + 2];
                raw[row + 2 + (x * 3)] = image.Pixels[p + 1];
                raw[row + 3 + (x * 3)] = image.Pixels[p];
            }
        }

        using var output = new MemoryStream();
        output.Write(Signature);
        Span<byte> header = stackalloc byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header, image.Width);
        BinaryPrimitives.WriteInt32BigEndian(header[4..], image.Height);
        header[8] = 8;
        header[9] = 2;
        WriteChunk(output, "IHDR", header);
        using (var deflated = new MemoryStream())
        {
            using (var zlib = new ZLibStream(deflated, CompressionLevel.Optimal, leaveOpen: true))
            {
                zlib.Write(raw);
            }

            WriteChunk(output, "IDAT", deflated.ToArray());
        }

        WriteChunk(output, "IEND", []);
        return output.ToArray();
    }

    private static void Unfilter(byte[] raw, int stride, int height, int bpp)
    {
        for (var y = 0; y < height; y++)
        {
            var row = y * (stride + 1);
            var filter = raw[row];
            var previous = row - (stride + 1);
            for (var i = 1; i <= stride; i++)
            {
                int left = i > bpp ? raw[row + i - bpp] : 0;
                int up = y > 0 ? raw[previous + i] : 0;
                int upLeft = y > 0 && i > bpp ? raw[previous + i - bpp] : 0;
                raw[row + i] = (byte)(raw[row + i] + filter switch
                {
                    0 => 0,
                    1 => left,
                    2 => up,
                    3 => (left + up) >> 1,
                    4 => Paeth(left, up, upLeft),
                    _ => throw new InvalidDataException($"Unknown PNG filter {filter}."),
                });
            }
        }
    }

    private static int Paeth(int a, int b, int c)
    {
        var p = a + b - c;
        var pa = Math.Abs(p - a);
        var pb = Math.Abs(p - b);
        var pc = Math.Abs(p - c);
        return pa <= pb && pa <= pc ? a : pb <= pc ? b : c;
    }

    private static void WriteChunk(Stream output, string type, ReadOnlySpan<byte> data)
    {
        Span<byte> word = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(word, data.Length);
        output.Write(word);
        var typeBytes = System.Text.Encoding.ASCII.GetBytes(type);
        output.Write(typeBytes);
        output.Write(data);
        var crc = Crc32(typeBytes, data);
        BinaryPrimitives.WriteUInt32BigEndian(word, crc);
        output.Write(word);
    }

    private static uint Crc32(ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var b in type)
        {
            crc = Step(crc, b);
        }

        foreach (var b in data)
        {
            crc = Step(crc, b);
        }

        return crc ^ 0xFFFFFFFFu;

        static uint Step(uint crc, byte b)
        {
            crc ^= b;
            for (var k = 0; k < 8; k++)
            {
                crc = (crc & 1) != 0 ? 0xEDB88320u ^ (crc >> 1) : crc >> 1;
            }

            return crc;
        }
    }
}
