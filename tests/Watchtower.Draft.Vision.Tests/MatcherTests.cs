using System.Buffers.Binary;
using System.IO.Compression;
using Watchtower.Draft.Data.Storage;
using Watchtower.Draft.Vision.Imaging;
using Watchtower.Draft.Vision.Matching;
using Watchtower.Draft.Vision.Simulation;

namespace Watchtower.Draft.Vision.Tests;

public sealed class PortraitMatcherTests
{
    private static readonly IReadOnlyList<(int Id, BgraImage Icon)> Portraits = SyntheticPortraits.Make();
    private static readonly PortraitMatcher Matcher = PortraitMatcher.FromIcons(Portraits);

    public static TheoryData<int, int> SlotSizes => new() { { 62, 36 }, { 83, 48 }, { 124, 72 } };

    [Theory]
    [MemberData(nameof(SlotSizes))]
    public void The_corpus_has_zero_false_picks_and_at_least_95_percent_locked_within_two_scans(int width, int height)
    {
        var random = new Random(width);
        int picks = 0, lockedInTwo = 0, wrong = 0;
        foreach (var (id, icon) in Portraits)
        {
            for (var trial = 0; trial < 3; trial++)
            {
                picks++;
                var first = Matcher.Match(SyntheticSlots.Portrait(icon, SyntheticSlots.Vary(width, height, random), random.Next()));
                var second = Matcher.Match(SyntheticSlots.Portrait(icon, SyntheticSlots.Vary(width, height, random), random.Next()));
                wrong += new[] { first, second }.Count(r => r.Verdict == SlotVerdict.Match && r.HeroId != id);
                if (first.Verdict == SlotVerdict.Match && second.Verdict == SlotVerdict.Match && first.HeroId == id && second.HeroId == id)
                {
                    lockedInTwo++;
                }
            }
        }

        Assert.Equal(0, wrong);
        Assert.True(lockedInTwo >= picks * 0.95, $"{lockedInTwo} of {picks} locked within two scans");
    }

    [Theory]
    [MemberData(nameof(SlotSizes))]
    public void Hovered_and_empty_slots_are_never_accepted(int width, int height)
    {
        var random = new Random(width + 1);
        foreach (var (id, icon) in Portraits)
        {
            var hover = Matcher.Match(SyntheticSlots.Portrait(icon, SyntheticSlots.Vary(width, height, random) with { Dim = 0.55 }, random.Next()));
            Assert.NotEqual(SlotVerdict.Match, hover.Verdict);
        }

        for (var i = 0; i < 100; i++)
        {
            var empty = Matcher.Match(SyntheticSlots.Empty(width, height, random.Next(), 1 + (random.NextDouble() * 4)));
            Assert.Equal(SlotVerdict.Empty, empty.Verdict);
            Assert.Null(empty.HeroId);
        }
    }

    [Fact]
    public void A_dimmed_portrait_is_reported_as_hovered_with_its_hero()
    {
        var (id, icon) = Portraits[7];

        var result = Matcher.Match(SyntheticSlots.Portrait(icon, new SlotRender { Width = 124, Height = 72, Dim = 0.55, Noise = 1 }, 3));

        Assert.Equal(SlotVerdict.Hovered, result.Verdict);
        Assert.Equal(id, result.HeroId);
    }

    [Fact]
    public void Random_noise_is_not_a_hero()
    {
        var random = new Random(9);
        for (var i = 0; i < 50; i++)
        {
            var noise = BgraImage.Filled(83, 48, 0, 0, 0);
            random.NextBytes(noise.Pixels);
            Assert.NotEqual(SlotVerdict.Match, Matcher.Match(noise).Verdict);
        }
    }

    [Fact]
    public void Offsets_are_reported_so_misalignment_can_be_detected()
    {
        var (_, icon) = Portraits[3];

        var right = Matcher.Match(SyntheticSlots.Portrait(icon, new SlotRender { Width = 62, Height = 36, OffsetX = 2, Noise = 1 }, 1));
        var up = Matcher.Match(SyntheticSlots.Portrait(icon, new SlotRender { Width = 62, Height = 36, OffsetY = -2, Noise = 1 }, 1));

        Assert.InRange(right.OffsetX, 1, 3);
        Assert.InRange(up.OffsetY, -3, -1);
    }

    [Fact]
    public void Without_portraits_everything_is_empty_or_unknown()
    {
        var matcher = PortraitMatcher.FromIcons([]);

        var result = matcher.Match(SyntheticSlots.Portrait(Portraits[0].Icon, new SlotRender(), 1));

        Assert.NotEqual(SlotVerdict.Match, result.Verdict);
        Assert.Equal(0, matcher.TemplateCount);
    }

    [Fact]
    public void Real_portraits_have_zero_false_picks_when_a_meta_folder_is_given()
    {
        // Optional: WATCHTOWER_META_DIR = a meta folder with heroes.json and icons\ (Valve portraits are not in the repo).
        var dir = Environment.GetEnvironmentVariable("WATCHTOWER_META_DIR");
        Assert.SkipWhen(string.IsNullOrEmpty(dir) || !Directory.Exists(Path.Combine(dir, "icons")), "WATCHTOWER_META_DIR not set");
        var heroes = new MetaStore(dir!).LoadHeroes()!;
        var icons = heroes.Heroes.Where(h => File.Exists(Path.Combine(dir!, "icons", h.ShortName + ".png")))
            .Select(h => (h.Id, PngCodec.Decode(Path.Combine(dir!, "icons", h.ShortName + ".png")))).ToList();
        var matcher = PortraitMatcher.FromIcons(icons);
        var random = new Random(1);
        int picks = 0, locked = 0, wrong = 0;
        foreach (var (id, icon) in icons)
        {
            foreach (var (w, h) in new[] { (62, 36), (83, 48), (124, 72) })
            {
                picks++;
                var a = matcher.Match(SyntheticSlots.Portrait(icon, SyntheticSlots.Vary(w, h, random), random.Next()));
                var b = matcher.Match(SyntheticSlots.Portrait(icon, SyntheticSlots.Vary(w, h, random), random.Next()));
                wrong += new[] { a, b }.Count(r => r.Verdict == SlotVerdict.Match && r.HeroId != id);
                locked += a.Verdict == SlotVerdict.Match && b.Verdict == SlotVerdict.Match && a.HeroId == id && b.HeroId == id ? 1 : 0;
            }
        }

        Assert.Equal(0, wrong);
        Assert.True(locked >= picks * 0.95, $"{locked} of {picks}");
    }
}

public sealed class PngCodecTests
{
    [Fact]
    public void Encoded_images_decode_unchanged()
    {
        var image = BgraImageTests.Gradient(37, 21);

        var decoded = PngCodec.Decode(PngCodec.Encode(image));

        Assert.Equal(image.Pixels, decoded.Pixels);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void Every_row_filter_is_decoded(byte filter)
    {
        var image = BgraImageTests.Gradient(19, 7);

        var decoded = PngCodec.Decode(EncodeRgba(image, filter));

        Assert.Equal(image.Pixels, decoded.Pixels);
    }

    [Fact]
    public void Transparent_pixels_are_composited_over_black()
    {
        var image = BgraImage.Filled(2, 1, 200, 100, 50);
        var png = EncodeRgba(image, 0, alpha: 0);

        var decoded = PngCodec.Decode(png);

        Assert.Equal((0, 0, 0), ((int)decoded.Pixels[0], (int)decoded.Pixels[1], (int)decoded.Pixels[2]));
    }

    [Fact]
    public void Garbage_is_refused()
    {
        Assert.Throws<InvalidDataException>(() => PngCodec.Decode([1, 2, 3]));
        Assert.Throws<InvalidDataException>(() => PngCodec.Decode(new byte[64]));
    }

    /// <summary>An RGBA PNG with one filter type on every row (the reference encoding PNG allows).</summary>
    private static byte[] EncodeRgba(BgraImage image, byte filter, byte alpha = 255)
    {
        var stride = image.Width * 4;
        var rows = new byte[image.Height][];
        for (var y = 0; y < image.Height; y++)
        {
            rows[y] = new byte[stride];
            for (var x = 0; x < image.Width; x++)
            {
                var p = ((y * image.Width) + x) * 4;
                rows[y][x * 4] = image.Pixels[p + 2];
                rows[y][(x * 4) + 1] = image.Pixels[p + 1];
                rows[y][(x * 4) + 2] = image.Pixels[p];
                rows[y][(x * 4) + 3] = alpha;
            }
        }

        var raw = new List<byte>();
        for (var y = 0; y < image.Height; y++)
        {
            raw.Add(filter);
            for (var i = 0; i < stride; i++)
            {
                int left = i >= 4 ? rows[y][i - 4] : 0;
                int up = y > 0 ? rows[y - 1][i] : 0;
                int upLeft = y > 0 && i >= 4 ? rows[y - 1][i - 4] : 0;
                var predictor = filter switch
                {
                    1 => left,
                    2 => up,
                    3 => (left + up) >> 1,
                    4 => Paeth(left, up, upLeft),
                    _ => 0,
                };
                raw.Add((byte)(rows[y][i] - predictor));
            }
        }

        using var output = new MemoryStream();
        output.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        var header = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header, image.Width);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), image.Height);
        header[8] = 8;
        header[9] = 6;
        Chunk(output, "IHDR", header);
        using (var deflated = new MemoryStream())
        {
            using (var zlib = new ZLibStream(deflated, CompressionLevel.Fastest, leaveOpen: true))
            {
                zlib.Write(raw.ToArray());
            }

            Chunk(output, "IDAT", deflated.ToArray());
        }

        Chunk(output, "IEND", []);
        return output.ToArray();

        static int Paeth(int a, int b, int c)
        {
            var p = a + b - c;
            var (pa, pb, pc) = (Math.Abs(p - a), Math.Abs(p - b), Math.Abs(p - c));
            return pa <= pb && pa <= pc ? a : pb <= pc ? b : c;
        }

        static void Chunk(Stream s, string type, byte[] data)
        {
            var length = new byte[4];
            BinaryPrimitives.WriteInt32BigEndian(length, data.Length);
            s.Write(length);
            s.Write(System.Text.Encoding.ASCII.GetBytes(type));
            s.Write(data);
            s.Write(new byte[4]); // CRC is not checked by the decoder
        }
    }
}
