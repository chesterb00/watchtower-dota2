namespace Watchtower.Draft.Data;

/// <summary>Plausibility checks that catch a source silently changing what its numbers mean.</summary>
public static class MetaSanity
{
    /// <summary>
    /// A strong hero should win most of its matchups. Only meaningful when win rates and matchups come from
    /// the same games (STRATZ), not for OpenDota, whose matchups are a different sample. Returns the correlation (-1..1) between each hero's
    /// overall win rate and its average win rate in its "vs" rows, or null when there is too little data.
    /// A clearly negative value means the vs numbers are the opponents' wins, i.e. reversed.
    /// </summary>
    public static double? MatchupDirectionCorrelation(MetaDataset dataset, int minimumHeroes = 30)
    {
        var points = dataset.Heroes
            .Where(h => h.Matches >= 100 && h.Vs.Sum(v => (long)v.Matches) >= 100)
            .Select(h => (Overall: h.WinRate, Vs: (double)h.Vs.Sum(v => (long)v.Wins) / h.Vs.Sum(v => (long)v.Matches)))
            .ToList();
        if (points.Count < minimumHeroes)
        {
            return null;
        }

        var meanX = points.Average(p => p.Overall);
        var meanY = points.Average(p => p.Vs);
        var cov = points.Sum(p => (p.Overall - meanX) * (p.Vs - meanY));
        var varX = points.Sum(p => (p.Overall - meanX) * (p.Overall - meanX));
        var varY = points.Sum(p => (p.Vs - meanY) * (p.Vs - meanY));
        return varX <= 0 || varY <= 0 ? null : cov / Math.Sqrt(varX * varY);
    }

    /// <summary>Returns a problem description when the dataset's matchups look reversed, else null.</summary>
    public static string? CheckMatchupDirection(MetaDataset dataset) =>
        MatchupDirectionCorrelation(dataset) is { } r && r < -0.25
            ? $"{MetaSources.DisplayName(dataset.Source)} matchup numbers look reversed (correlation {r:0.00}); the data was not used."
            : null;
}
