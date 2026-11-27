using System.IO;
using System.Diagnostics;
using System.Globalization;
using Watchtower.Core.Configuration;
using Watchtower.Core.Overlay;
using Watchtower.Draft.Data;
using Watchtower.Draft.Data.Storage;
using Watchtower.Draft.Vision;
using Watchtower.Draft.Vision.Imaging;
using Watchtower.Draft.Vision.Matching;
using Watchtower.Draft.Vision.Simulation;

// PortraitBench: how well the portrait matcher works.
//
//   PortraitBench synthetic [--meta <meta folder>] [--trials 3] [--seed 1]
//       Renders every downloaded hero portrait as top-bar slots at 1080p / 1440p / 4K sizes (offsets,
//       noise, blur, brightness), plus dimmed "hovered" and empty slots, and scores the matcher.
//   PortraitBench extract --screenshot <file> [--out <folder>] [--config <folder>]
//       Cuts the ten slots out of a draft screenshot with the saved calibration, as PNGs to label.
//   PortraitBench eval --corpus <folder> [--meta <meta folder>]
//       Scores a labelled corpus: <folder>/<hero short name>/*.png, <folder>/_empty/*.png, <folder>/_hovered/*.png.

if (args.Length == 0 || args[0] is "-h" or "--help" or "/?")
{
    Usage();
    return 0;
}

var options = Options(args.Skip(1).ToList());
var metaDir = options.GetValueOrDefault("meta") ?? Path.Combine(AppPaths.Resolve().CacheDirectory, "meta");
switch (args[0])
{
    case "synthetic":
        return Synthetic();
    case "extract":
        return Extract();
    case "eval":
        return Evaluate();
    default:
        Usage();
        return 2;
}

int Synthetic()
{
    var (heroes, matcher, icons) = Load();
    if (matcher is null)
    {
        return 2;
    }

    var trials = int.Parse(options.GetValueOrDefault("trials") ?? "3", CultureInfo.InvariantCulture);
    var maxOffset = int.Parse(options.GetValueOrDefault("offset") ?? "2", CultureInfo.InvariantCulture);
    var random = new Random(int.Parse(options.GetValueOrDefault("seed") ?? "1", CultureInfo.InvariantCulture));
    (string Name, int W, int H)[] sizes = [("1080p", 62, 36), ("1440p", 83, 48), ("4K", 124, 72)];
    var confusions = new Dictionary<(int, int), int>();
    var correctScores = new List<double>();
    var wrongScores = new List<double>();
    var hoverScores = new List<double>();
    var times = new List<double>();
    var offsets = new List<(int X, int Y)>();
    Console.WriteLine($"{icons.Count} portraits, {trials} trial(s) per size, offsets up to ±{maxOffset} px, noise, blur, brightness and gamma changes\n");
    Console.WriteLine("size    picks  locked in 2 scans  wrong single-scan matches  wrong locks  hovered accepted  empty accepted");
    foreach (var (name, w, h) in sizes)
    {
        int picks = 0, locked = 0, wrongMatches = 0, wrongLocks = 0, hovers = 0, hoverAccepted = 0, empties = 0, emptyAccepted = 0;
        foreach (var (id, icon) in icons)
        {
            for (var t = 0; t < trials; t++)
            {
                picks++;
                var first = Time(() => matcher.Match(SyntheticSlots.Portrait(icon, SyntheticSlots.Vary(w, h, random, maxOffset), random.Next())));
                var second = Time(() => matcher.Match(SyntheticSlots.Portrait(icon, SyntheticSlots.Vary(w, h, random, maxOffset), random.Next())));
                foreach (var r in new[] { first, second })
                {
                    if (r.Verdict == SlotVerdict.Match && r.HeroId != id)
                    {
                        wrongMatches++;
                        confusions[(id, r.HeroId!.Value)] = confusions.GetValueOrDefault((id, r.HeroId!.Value)) + 1;
                        wrongScores.Add(r.Score);
                    }

                    if (r.HeroId == id)
                    {
                        correctScores.Add(r.Score);
                        offsets.Add((r.OffsetX, r.OffsetY));
                    }
                }

                if (first.Verdict == SlotVerdict.Match && second.Verdict == SlotVerdict.Match && first.HeroId == second.HeroId)
                {
                    if (first.HeroId == id)
                    {
                        locked++;
                    }
                    else
                    {
                        wrongLocks++;
                    }
                }

                hovers++;
                var hover = matcher.Match(SyntheticSlots.Portrait(icon, SyntheticSlots.Vary(w, h, random, maxOffset) with { Dim = 0.55 }, random.Next()));
                hoverScores.Add(hover.Score);
                if (hover.Verdict == SlotVerdict.Match)
                {
                    hoverAccepted++;
                }
            }
        }

        for (var e = 0; e < 300; e++)
        {
            empties++;
            if (matcher.Match(SyntheticSlots.Empty(w, h, random.Next(), 1 + (random.NextDouble() * 4))).Verdict == SlotVerdict.Match)
            {
                emptyAccepted++;
            }
        }

        Console.WriteLine($"{name,-6} {picks,6}  {locked,6} ({100.0 * locked / picks,5:0.0} %)  {wrongMatches,12}  {wrongLocks,18}  {hoverAccepted,8} / {hovers,-5}  {emptyAccepted,6} / {empties}");
    }

    correctScores.Sort();
    times.Sort();
    Console.WriteLine($"\nCorrect-hero scores: 1st percentile {Percentile(correctScores, 0.01):0.000}, 5th {Percentile(correctScores, 0.05):0.000}, median {Percentile(correctScores, 0.5):0.000}");
    Console.WriteLine($"Wrong-hero accepted scores: {(wrongScores.Count == 0 ? "none" : $"max {wrongScores.Max():0.000}")}; hovered scores: median {Percentile(hoverScores.Order().ToList(), 0.5):0.000}");
    Console.WriteLine($"Mean reported offset of correct matches: x {offsets.Average(o => o.X):+0.00;-0.00}, y {offsets.Average(o => o.Y):+0.00;-0.00} working px (unbiased ≈ 0 for symmetric random offsets)");
    Console.WriteLine($"Match time per slot: median {Percentile(times, 0.5):0.00} ms, 99th percentile {Percentile(times, 0.99):0.00} ms");
    foreach (var ((truth, guess), count) in confusions.OrderByDescending(c => c.Value).Take(8))
    {
        Console.WriteLine($"  confused {Name(truth)} as {Name(guess)} ×{count}");
    }

    return 0;

    MatchResult Time(Func<MatchResult> match)
    {
        var watch = Stopwatch.StartNew();
        var result = match();
        times.Add(watch.Elapsed.TotalMilliseconds);
        return result;
    }

    string Name(int id) => heroes!.Find(id)?.DisplayName ?? id.ToString(CultureInfo.InvariantCulture);
}

int Extract()
{
    if (options.GetValueOrDefault("screenshot") is not { } file)
    {
        Console.Error.WriteLine("Pass --screenshot <file>.");
        return 2;
    }

    var image = LoadAnyImage(file);
    var config = options.GetValueOrDefault("config") ?? AppPaths.Resolve().ConfigDirectory;
    var (layout, source) = new SlotLayoutStore(config).For(image.Width, image.Height);
    var outDir = options.GetValueOrDefault("out") ?? Path.Combine(Environment.CurrentDirectory, "slots-" + Path.GetFileNameWithoutExtension(file));
    Directory.CreateDirectory(outDir);
    var client = new PixelRect(0, 0, image.Width, image.Height);
    foreach (var slot in DraftSlot.All)
    {
        var crop = image.Crop(layout.SlotRect(client, slot))!;
        var name = $"{Path.GetFileNameWithoutExtension(file)}_{(slot.Side == DraftSide.Radiant ? "R" : "D")}{slot.Index + 1}.png";
        File.WriteAllBytes(Path.Combine(outDir, name), PngCodec.Encode(crop));
    }

    Console.WriteLine($"Wrote 10 slots ({image.Width}x{image.Height}, layout {source}) to {outDir}.");
    Console.WriteLine("Sort them into folders named by hero short name (e.g. antimage), _empty or _hovered, then run eval.");
    return 0;
}

int Evaluate()
{
    if (options.GetValueOrDefault("corpus") is not { } corpus || !Directory.Exists(corpus))
    {
        Console.Error.WriteLine("Pass --corpus <folder>.");
        return 2;
    }

    var (heroes, matcher, _) = Load();
    if (matcher is null || heroes is null)
    {
        return 2;
    }

    int picks = 0, recognised = 0, wrong = 0, hovered = 0, hoveredAccepted = 0, empty = 0, emptyAccepted = 0;
    foreach (var folder in Directory.EnumerateDirectories(corpus))
    {
        var label = Path.GetFileName(folder);
        var hero = label.StartsWith('_') ? null : heroes.Resolve(label);
        if (!label.StartsWith('_') && hero is null)
        {
            Console.WriteLine($"  skipping {label}: not a hero name");
            continue;
        }

        foreach (var file in Directory.EnumerateFiles(folder, "*.png"))
        {
            var result = matcher.Match(PngCodec.Decode(file));
            var line = $"{label}/{Path.GetFileName(file)}: {result.Verdict} {(result.HeroId is { } id ? heroes.Find(id)?.ShortName : "-")} score {result.Score:0.000} margin {result.Margin:0.000} contrast×{result.ContrastRatio:0.00} colour×{result.ChromaRatio:0.00} offset {result.OffsetX},{result.OffsetY}";
            switch (label)
            {
                case "_empty":
                    empty++;
                    emptyAccepted += result.Verdict == SlotVerdict.Match ? 1 : 0;
                    break;
                case "_hovered":
                    hovered++;
                    hoveredAccepted += result.Verdict == SlotVerdict.Match ? 1 : 0;
                    break;
                default:
                    picks++;
                    recognised += result.Verdict == SlotVerdict.Match && result.HeroId == hero!.Id ? 1 : 0;
                    wrong += result.Verdict == SlotVerdict.Match && result.HeroId != hero!.Id ? 1 : 0;
                    break;
            }

            if (options.ContainsKey("verbose") || (result.Verdict == SlotVerdict.Match) != (hero is not null) || (hero is not null && result.HeroId != hero.Id))
            {
                Console.WriteLine("  " + line);
            }
        }
    }

    Console.WriteLine($"\nPicks: {recognised}/{picks} recognised in one scan, {wrong} wrong. Hovered accepted: {hoveredAccepted}/{hovered}. Empty accepted: {emptyAccepted}/{empty}.");
    return wrong == 0 && hoveredAccepted == 0 && emptyAccepted == 0 ? 0 : 1;
}

(HeroCatalog? Heroes, PortraitMatcher? Matcher, List<(int Id, BgraImage Icon)> Icons) Load()
{
    var heroes = new MetaStore(metaDir).LoadHeroes();
    var iconDir = Path.Combine(metaDir, "icons");
    if (heroes is null || !Directory.Exists(iconDir))
    {
        Console.Error.WriteLine($"No hero list or portraits in {metaDir}. Run an update first (tray > Update patch & meta data, or MetaSync update --dir).");
        return (null, null, []);
    }

    var icons = heroes.Heroes
        .Where(h => File.Exists(Path.Combine(iconDir, h.ShortName + ".png")))
        .Select(h => (h.Id, PngCodec.Decode(Path.Combine(iconDir, h.ShortName + ".png"))))
        .ToList();
    var watch = Stopwatch.StartNew();
    var matcher = PortraitMatcher.FromIcons(icons);
    Console.WriteLine($"Prepared {matcher.TemplateCount} templates in {watch.ElapsedMilliseconds} ms.");
    return (heroes, matcher, icons);
}

static BgraImage LoadAnyImage(string file)
{
    if (file.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
    {
        return PngCodec.Decode(file);
    }

    // JPG/BMP (Steam saves JPG by default): decode with the Windows imaging codecs.
    var decoder = System.Windows.Media.Imaging.BitmapDecoder.Create(
        new Uri(Path.GetFullPath(file)),
        System.Windows.Media.Imaging.BitmapCreateOptions.IgnoreColorProfile,
        System.Windows.Media.Imaging.BitmapCacheOption.OnLoad);
    var converted = new System.Windows.Media.Imaging.FormatConvertedBitmap(decoder.Frames[0], System.Windows.Media.PixelFormats.Bgra32, null, 0);
    var pixels = new byte[converted.PixelWidth * converted.PixelHeight * 4];
    converted.CopyPixels(pixels, converted.PixelWidth * 4, 0);
    return new BgraImage(converted.PixelWidth, converted.PixelHeight, pixels);
}

static double Percentile(List<double> sorted, double q) => sorted.Count == 0 ? double.NaN : sorted[(int)Math.Clamp(Math.Round(q * (sorted.Count - 1)), 0, sorted.Count - 1)];

static Dictionary<string, string> Options(List<string> rest)
{
    var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    for (var i = 0; i < rest.Count; i++)
    {
        if (rest[i].StartsWith("--", StringComparison.Ordinal))
        {
            result[rest[i][2..]] = i + 1 < rest.Count && !rest[i + 1].StartsWith("--", StringComparison.Ordinal) ? rest[++i] : "true";
        }
    }

    return result;
}

static void Usage() => Console.WriteLine("""
    PortraitBench: measure the draft portrait matcher.

      PortraitBench synthetic [--meta <meta folder>] [--trials 3] [--seed 1] [--offset 2]
      PortraitBench extract --screenshot <file.jpg|png> [--out <folder>] [--config <settings folder>]
      PortraitBench eval --corpus <folder> [--meta <meta folder>] [--verbose]

    The meta folder (hero list + portraits) defaults to Watchtower's cache\meta.
    """);
