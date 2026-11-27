using Watchtower.Draft.Vision.Imaging;

namespace Watchtower.Draft.Vision.Matching;

/// <summary>Thresholds of the matcher. To be tuned on real draft screenshots (see tools/Watchtower.Tools.PortraitBench).</summary>
public sealed record MatcherOptions
{
    /// <summary>Working grid every slot and icon is reduced to (16:9).</summary>
    public int WorkWidth { get; init; } = 64;

    public int WorkHeight { get; init; } = 36;

    /// <summary>Search range in working pixels each way (±3 ≈ ±6 screen px at 4K, ±3 at 1080p).</summary>
    public int Search { get; init; } = 3;

    public int CoarseWidth { get; init; } = 16;

    public int CoarseHeight { get; init; } = 9;

    /// <summary>Heroes kept after the cheap coarse comparison.</summary>
    public int Shortlist { get; init; } = 12;

    /// <summary>A slot this flat (luma standard deviation, 0-255) is empty.</summary>
    public double EmptyMaxContrast { get; init; } = 8;

    /// <summary>Score needed to accept a hero (correlation, −1..1).</summary>
    public double AcceptScore { get; init; } = 0.82;

    /// <summary>How far ahead of the second-best hero the best must be.</summary>
    public double AcceptMargin { get; init; } = 0.05;

    /// <summary>Score above which a dim or washed-out match is reported as hovered rather than unknown.</summary>
    public double HoverMinScore { get; init; } = 0.6;

    /// <summary>Contrast of the slot relative to the icon: below this it looks dimmed (hovered, not picked).</summary>
    public double MinContrastRatio { get; init; } = 0.7;

    public double MaxContrastRatio { get; init; } = 1.6;

    /// <summary>Colourfulness relative to the icon: below this it looks greyed out (hovered).</summary>
    public double MinChromaRatio { get; init; } = 0.6;

    /// <summary>Weight of luma in the score; the rest is split between the two colour channels.</summary>
    public double LumaWeight { get; init; } = 0.6;
}

public enum SlotVerdict
{
    /// <summary>Nothing there (flat).</summary>
    Empty,

    /// <summary>Something, but no hero is recognised with confidence.</summary>
    Unknown,

    /// <summary>Looks like a hero, but dimmed or greyed out: a hover or preview, not a pick.</summary>
    Hovered,

    /// <summary>A confident, full-colour match.</summary>
    Match,
}

/// <summary>What one slot image looks like. Offsets are in working pixels, 0 = centred.</summary>
public sealed record MatchResult(
    SlotVerdict Verdict,
    int? HeroId,
    double Score,
    double Margin,
    int OffsetX,
    int OffsetY,
    double Contrast,
    double ContrastRatio,
    double ChromaRatio,
    int? RunnerUpId,
    double RunnerUpScore)
{
    public static MatchResult Empty(double contrast) => new(SlotVerdict.Empty, null, 0, 0, 0, 0, contrast, 0, 0, null, 0);
}

/// <summary>
/// Recognises hero portraits by normalised cross-correlation against the hero icons (from Valve's CDN,
/// downloaded with the meta data):
/// <list type="number">
///   <item>Reduce the slot to 64×36 luma / colour planes; a flat slot is empty.</item>
///   <item>Compare a 16×9 version with every hero and keep the best 12.</item>
///   <item>For those, correlate the 58×30 core over ±3 px, on luma and both colour channels.</item>
///   <item>Accept only a clear winner (score ≥ 0.82, 0.05 ahead) whose contrast and colour match the icon;
///   a good but dim or grey match is a hover.</item>
/// </list>
/// Correlation ignores overall brightness, which is why contrast and colour are checked separately.
/// Thread-safe for concurrent <see cref="Match"/> calls (it holds no per-call state).
/// </summary>
public sealed class PortraitMatcher
{
    private readonly Template[] _templates;
    private readonly int _coreWidth;
    private readonly int _coreHeight;

    private PortraitMatcher(Template[] templates, MatcherOptions options)
    {
        _templates = templates;
        Options = options;
        _coreWidth = options.WorkWidth - (2 * options.Search);
        _coreHeight = options.WorkHeight - (2 * options.Search);
    }

    public MatcherOptions Options { get; }

    public int TemplateCount => _templates.Length;

    public IEnumerable<int> HeroIds => _templates.Select(t => t.HeroId);

    public static PortraitMatcher FromIcons(IEnumerable<(int HeroId, BgraImage Icon)> icons, MatcherOptions? options = null)
    {
        options ??= new MatcherOptions();
        var templates = icons.Select(i => Template.From(i.HeroId, i.Icon, options)).ToArray();
        return new PortraitMatcher(templates, options);
    }

    /// <summary>Loads every <c>&lt;short name&gt;.png</c> in <paramref name="iconDirectory"/> for the given heroes; skips unreadable files.</summary>
    public static PortraitMatcher FromIconDirectory(string iconDirectory, IEnumerable<(int HeroId, string ShortName)> heroes, MatcherOptions? options = null)
    {
        var icons = new List<(int, BgraImage)>();
        foreach (var (id, shortName) in heroes)
        {
            var path = Path.Combine(iconDirectory, shortName + ".png");
            try
            {
                if (File.Exists(path))
                {
                    icons.Add((id, PngCodec.Decode(path)));
                }
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException or EndOfStreamException)
            {
                // A damaged portrait only means that hero cannot be recognised.
            }
        }

        return FromIcons(icons, options);
    }

    public MatchResult Match(BgraImage slot)
    {
        var o = Options;
        var planes = ColorPlanes.From(slot, o.WorkWidth, o.WorkHeight);
        var (_, centreStd) = ColorPlanes.Normalized(planes.L, o.WorkWidth, o.Search, o.Search, _coreWidth, _coreHeight);
        if (centreStd < o.EmptyMaxContrast || _templates.Length == 0)
        {
            return MatchResult.Empty(centreStd);
        }

        // 1. Coarse shortlist.
        var coarse = ColorPlanes.From(slot, o.CoarseWidth, o.CoarseHeight);
        var (coarseVector, _) = ColorPlanes.Normalized(coarse.L, o.CoarseWidth, 0, 0, o.CoarseWidth, o.CoarseHeight);
        var shortlist = _templates
            .Select((t, i) => (Index: i, Score: Dot(coarseVector, t.CoarseL)))
            .OrderByDescending(x => x.Score)
            .Take(Math.Min(o.Shortlist, _templates.Length))
            .Select(x => x.Index)
            .ToArray();

        // 2. Slot windows (one per offset), normalised once and shared by all candidates.
        var span = (2 * o.Search) + 1;
        var windowsL = new float[span * span][];
        var windowStd = new double[span * span];
        for (var dy = 0; dy < span; dy++)
        {
            for (var dx = 0; dx < span; dx++)
            {
                (windowsL[(dy * span) + dx], windowStd[(dy * span) + dx]) = ColorPlanes.Normalized(planes.L, o.WorkWidth, dx, dy, _coreWidth, _coreHeight);
            }
        }

        // 3. Fine correlation of each candidate over all offsets, then colour at its best offset.
        var scored = new List<(int Index, double Score, int Offset)>(shortlist.Length);
        foreach (var index in shortlist)
        {
            var template = _templates[index];
            var bestOffset = 0;
            var bestLuma = double.MinValue;
            for (var w = 0; w < windowsL.Length; w++)
            {
                var luma = Dot(windowsL[w], template.CoreL);
                if (luma > bestLuma)
                {
                    bestLuma = luma;
                    bestOffset = w;
                }
            }

            var score = bestLuma;
            if (template.HasColor)
            {
                var (ox, oy) = (bestOffset % span, bestOffset / span);
                var (windowA, stdA) = ColorPlanes.Normalized(planes.A, o.WorkWidth, ox, oy, _coreWidth, _coreHeight);
                var (windowB, stdB) = ColorPlanes.Normalized(planes.B, o.WorkWidth, ox, oy, _coreWidth, _coreHeight);
                var colour = ((stdA > 1 ? Dot(windowA, template.CoreA) : 0) + (stdB > 1 ? Dot(windowB, template.CoreB) : 0)) / 2;
                score = (o.LumaWeight * bestLuma) + ((1 - o.LumaWeight) * colour);
            }

            scored.Add((index, score, bestOffset));
        }

        scored.Sort((a, b) => b.Score.CompareTo(a.Score));
        var best = scored[0];
        var runnerUp = scored.Count > 1 ? scored[1] : (Index: -1, Score: -1.0, Offset: 0);
        var winner = _templates[best.Index];
        var (bx, by) = (best.Offset % span, best.Offset / span);
        var contrastRatio = windowStd[best.Offset] / Math.Max(1e-3, winner.StdL);
        var chromaRatio = winner.Chroma < 4 ? 1 : planes.Chroma(bx, by, _coreWidth, _coreHeight) / winner.Chroma;
        var margin = best.Score - runnerUp.Score;

        var looksLikePick = contrastRatio >= o.MinContrastRatio && contrastRatio <= o.MaxContrastRatio && chromaRatio >= o.MinChromaRatio;
        var verdict = best.Score >= o.AcceptScore && margin >= o.AcceptMargin && looksLikePick ? SlotVerdict.Match
            : best.Score >= o.HoverMinScore && !looksLikePick && contrastRatio < o.MaxContrastRatio ? SlotVerdict.Hovered
            : SlotVerdict.Unknown;

        return new MatchResult(
            verdict,
            verdict is SlotVerdict.Match or SlotVerdict.Hovered ? winner.HeroId : null,
            best.Score,
            margin,
            bx - o.Search,
            by - o.Search,
            centreStd,
            contrastRatio,
            chromaRatio,
            runnerUp.Index >= 0 ? _templates[runnerUp.Index].HeroId : null,
            runnerUp.Score);
    }

    private static double Dot(float[] a, float[] b)
    {
        var length = Math.Min(a.Length, b.Length);
        var width = System.Numerics.Vector<float>.Count;
        var sum = System.Numerics.Vector<float>.Zero;
        var i = 0;
        for (; i <= length - width; i += width)
        {
            sum += new System.Numerics.Vector<float>(a, i) * new System.Numerics.Vector<float>(b, i);
        }

        double total = System.Numerics.Vector.Sum(sum);
        for (; i < length; i++)
        {
            total += a[i] * b[i];
        }

        return total;
    }

    private sealed class Template
    {
        public required int HeroId { get; init; }

        public required float[] CoarseL { get; init; }

        public required float[] CoreL { get; init; }

        public required float[] CoreA { get; init; }

        public required float[] CoreB { get; init; }

        public required double StdL { get; init; }

        public required double Chroma { get; init; }

        public required bool HasColor { get; init; }

        public static Template From(int heroId, BgraImage icon, MatcherOptions o)
        {
            var planes = ColorPlanes.From(icon, o.WorkWidth, o.WorkHeight);
            var coreWidth = o.WorkWidth - (2 * o.Search);
            var coreHeight = o.WorkHeight - (2 * o.Search);
            var (coreL, stdL) = ColorPlanes.Normalized(planes.L, o.WorkWidth, o.Search, o.Search, coreWidth, coreHeight);
            var (coreA, stdA) = ColorPlanes.Normalized(planes.A, o.WorkWidth, o.Search, o.Search, coreWidth, coreHeight);
            var (coreB, stdB) = ColorPlanes.Normalized(planes.B, o.WorkWidth, o.Search, o.Search, coreWidth, coreHeight);
            var coarse = ColorPlanes.From(icon, o.CoarseWidth, o.CoarseHeight);
            return new Template
            {
                HeroId = heroId,
                CoarseL = ColorPlanes.Normalized(coarse.L, o.CoarseWidth, 0, 0, o.CoarseWidth, o.CoarseHeight).Vector,
                CoreL = coreL,
                CoreA = coreA,
                CoreB = coreB,
                StdL = stdL,
                Chroma = planes.Chroma(o.Search, o.Search, coreWidth, coreHeight),
                HasColor = stdA > 1 && stdB > 1,
            };
        }
    }
}
