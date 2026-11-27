namespace Watchtower.Draft.Scoring;

/// <summary>
/// Which position each picked ally most likely plays: the assignment of allies to distinct positions
/// that maximises the product of their position shares (exact, by dynamic programming over position
/// sets; at most 5 × 2^5 steps, the same answer the Hungarian method gives).
/// </summary>
public static class PositionAssigner
{
    private const double Floor = 1e-3; // a position a hero never plays is unlikely, not impossible

    /// <param name="allies">Ally hero ids, in pick order.</param>
    /// <param name="share">Share of a hero's games at a position (1-5).</param>
    /// <returns>Ally hero id → position.</returns>
    public static IReadOnlyDictionary<int, int> Assign(IReadOnlyList<int> allies, Func<int, int, double> share)
    {
        var count = Math.Min(allies.Count, Positions.Count);
        var result = new Dictionary<int, int>(count);
        if (count == 0)
        {
            return result;
        }

        const int Masks = 1 << Positions.Count;
        var best = new double[count + 1, Masks];
        var choice = new int[count + 1, Masks];
        for (var a = 0; a <= count; a++)
        {
            for (var m = 0; m < Masks; m++)
            {
                best[a, m] = double.NegativeInfinity;
            }
        }

        best[0, 0] = 0;
        for (var a = 0; a < count; a++)
        {
            for (var mask = 0; mask < Masks; mask++)
            {
                if (double.IsNegativeInfinity(best[a, mask]))
                {
                    continue;
                }

                for (var p = 0; p < Positions.Count; p++)
                {
                    if ((mask & (1 << p)) != 0)
                    {
                        continue;
                    }

                    var next = mask | (1 << p);
                    var value = best[a, mask] + Math.Log(Math.Max(Floor, share(allies[a], p + 1)));
                    if (value > best[a + 1, next] + 1e-12)
                    {
                        best[a + 1, next] = value;
                        choice[a + 1, next] = p;
                    }
                }
            }
        }

        var end = 0;
        for (var mask = 1; mask < Masks; mask++)
        {
            if (best[count, mask] > best[count, end] + 1e-12 || double.IsNegativeInfinity(best[count, end]))
            {
                end = mask;
            }
        }

        for (var a = count; a > 0; a--)
        {
            var p = choice[a, end];
            result[allies[a - 1]] = p + 1;
            end &= ~(1 << p);
        }

        return result;
    }
}
