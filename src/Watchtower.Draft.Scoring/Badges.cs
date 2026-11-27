using System.Globalization;

namespace Watchtower.Draft.Scoring;

/// <summary>The short reason next to each suggestion, e.g. "+3.4% vs Axe, Huskar" or "Safe blind pick · 53.2% WR".</summary>
public static class Badges
{
    private const string Minus = "−";

    /// <param name="isBlind">No enemy hero is revealed yet.</param>
    /// <param name="isSafe">The hero is among the least counterable for its position.</param>
    public static string For(
        Func<int, string> name,
        IReadOnlyList<HeroEffect> versus,
        IReadOnlyList<HeroEffect> with,
        double positionWinRate,
        bool isBlind,
        bool isSafe,
        double threshold)
    {
        if (isBlind)
        {
            var label = isSafe ? "Safe blind pick" : "Meta pick";
            var best = with.Count > 0 ? with[0] : default;
            return best.Points >= threshold
                ? $"{label} · {Percent(positionWinRate)} WR · {Signed(best.Points)} with {name(best.HeroId)}"
                : $"{label} · {Percent(positionWinRate)} WR";
        }

        var good = versus.Where(v => v.Points >= threshold).ToList();
        if (good.Count > 0)
        {
            var named = good.Take(2).ToList();
            var more = good.Count > 2 ? $" +{good.Count - 2}" : string.Empty;
            return $"{Signed(named.Sum(v => v.Points))} vs {string.Join(", ", named.Select(v => name(v.HeroId)))}{more}";
        }

        if (with.Count > 0 && with[0].Points >= threshold)
        {
            return $"{Signed(with[0].Points)} with {name(with[0].HeroId)}";
        }

        var worst = versus.Count > 0 ? versus[^1] : default;
        return worst.Points <= -threshold
            ? $"{Percent(positionWinRate)} WR · {Signed(worst.Points)} vs {name(worst.HeroId)}"
            : $"Even matchups · {Percent(positionWinRate)} WR";
    }

    /// <summary>"+3.4%" / "−1.2%" with one decimal, independent of the Windows number format.</summary>
    public static string Signed(double points)
    {
        var rounded = Math.Round(points, 1, MidpointRounding.AwayFromZero);
        var text = Math.Abs(rounded).ToString("0.0", CultureInfo.InvariantCulture) + "%";
        return rounded < 0 ? Minus + text : "+" + text;
    }

    public static string Percent(double rate) =>
        (Math.Round(rate * 100, 1, MidpointRounding.AwayFromZero)).ToString("0.0", CultureInfo.InvariantCulture) + "%";
}
