namespace Watchtower.Draft.Data.Sources;

/// <summary>
/// Estimates how often a hero plays each position (1-5) when the source only knows lanes (OpenDota).
/// Mid is position 2. The safe lane holds positions 1 and 5 and the off lane positions 3 and 4, so those
/// lanes are split by how "support-like" the hero is: from its median gold per minute when known (supports
/// farm far less: Lion ~320, Elder Titan ~380, Anti-Mage ~610), else from its role tags.
/// OpenDota's lane samples are small (100-200 games per hero), so lane shares are blended with a prior
/// from the hero's roles, and lane win-rate differences are shrunk before they shift position win rates.
/// </summary>
internal static class PositionEstimator
{
    /// <summary>Pseudo-games of the role-based lane prior blended into the lane shares.</summary>
    public const double LanePriorGames = 40;

    /// <summary>A lane's win-rate difference counts half at this many games.</summary>
    public const double LaneShrinkGames = 400;

    /// <summary>Median GPM at which a hero is as likely a support as a core.</summary>
    public const double SupportGpmMidpoint = 420;

    /// <summary>0 = plays as a core, 1 = plays as a support.</summary>
    public static double SupportAffinity(HeroDefinition hero, double? medianGpm = null)
    {
        var fromRoles = (hero.IsSupport, hero.IsCarry) switch
        {
            (true, false) => 0.85,
            (true, true) => 0.45,
            (false, true) => 0.1,
            _ => 0.4,
        };
        if (medianGpm is not { } gpm || gpm <= 0)
        {
            return fromRoles;
        }

        var fromGpm = 1 / (1 + Math.Exp(-(SupportGpmMidpoint - gpm) / 35));
        return (0.8 * fromGpm) + (0.2 * fromRoles);
    }

    /// <summary>Share of games per position (index 0 = position 1); sums to 1.</summary>
    public static double[] Shares(HeroDefinition hero, LaneTotals lanes, double? medianGpm = null)
    {
        var s = SupportAffinity(hero, medianGpm);
        var prior = LanePrior(s);
        double total = lanes.Total;
        double Lane(int role) => (lanes.Games[role] + (LanePriorGames * prior[role])) / (total + LanePriorGames);

        var shares = new double[MetaDataset.PositionCount];
        shares[0] = (Lane(1) * (1 - s)) + (Lane(4) * (1 - s));
        shares[1] = Lane(2);
        shares[2] = Lane(3) * (1 - s);
        shares[3] = (Lane(3) * s) + (Lane(4) * s);
        shares[4] = Lane(1) * s;
        return Normalize(shares);
    }

    /// <summary>Win rate per position: the hero's bracket win rate, shifted by how its lane does relative to its average lane (shrunk).</summary>
    public static double[] WinRates(double bracketWinRate, LaneTotals lanes)
    {
        var rates = Enumerable.Repeat(bracketWinRate, MetaDataset.PositionCount).ToArray();
        var totalGames = lanes.Total;
        if (totalGames <= 0)
        {
            return rates;
        }

        var average = (double)lanes.Wins.Sum() / totalGames;
        double Shift(int role)
        {
            var games = lanes.Games[role];
            return games == 0 ? 0 : (((double)lanes.Wins[role] / games) - average) * (games / (games + LaneShrinkGames));
        }

        rates[0] = bracketWinRate + Weighted(Shift(1), lanes.Games[1], Shift(4), lanes.Games[4]);
        rates[1] = bracketWinRate + Shift(2);
        rates[2] = bracketWinRate + Weighted(Shift(3), lanes.Games[3], Shift(4), lanes.Games[4]);
        rates[3] = bracketWinRate + Weighted(Shift(3), lanes.Games[3], Shift(4), lanes.Games[4]);
        rates[4] = bracketWinRate + Shift(1);
        return rates.Select(r => Math.Clamp(r, 0, 1)).ToArray();
    }

    /// <summary>Where a hero of this support affinity usually lanes (index 1 safe, 2 mid, 3 off, 4 jungle).</summary>
    private static double[] LanePrior(double s)
    {
        double[] core = [0, 0.5, 0.25, 0.25, 0];
        double[] support = [0, 0.55, 0.03, 0.42, 0];
        return core.Select((c, i) => (c * (1 - s)) + (support[i] * s)).ToArray();
    }

    private static double Weighted(double a, long weightA, double b, long weightB) =>
        weightA + weightB == 0 ? 0 : ((a * weightA) + (b * weightB)) / (weightA + weightB);

    private static double[] Normalize(double[] shares)
    {
        var sum = shares.Sum();
        return sum <= 0 ? [0.2, 0.2, 0.2, 0.2, 0.2] : shares.Select(x => x / sum).ToArray();
    }
}
