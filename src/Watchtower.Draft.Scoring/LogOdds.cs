namespace Watchtower.Draft.Scoring;

/// <summary>Win rates in log-odds ("logit") space, where independent effects add up.</summary>
public static class LogOdds
{
    /// <summary>ln(p / (1 - p)), with p kept inside (0, 1).</summary>
    public static double Logit(double p)
    {
        var q = Math.Clamp(p, 1e-6, 1 - 1e-6);
        return Math.Log(q / (1 - q));
    }

    public static double Sigmoid(double x) => 1 / (1 + Math.Exp(-x));

    /// <summary>Win rate with one virtual win and one virtual loss, so 0 or n out of n stays finite.</summary>
    public static double SmoothedRate(long wins, long matches) => (wins + 1.0) / (matches + 2.0);

    /// <summary>How much a sample of <paramref name="matches"/> is trusted: n / (n + k).</summary>
    public static double Shrink(long matches, double k) => matches <= 0 ? 0 : matches / (matches + k);

    /// <summary>A log-odds effect as percentage points around a 50 % baseline (e.g. 0.137 → +3.4).</summary>
    public static double PercentagePoints(double logit) => (Sigmoid(logit) - 0.5) * 100;
}
