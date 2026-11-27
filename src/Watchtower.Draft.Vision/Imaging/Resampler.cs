namespace Watchtower.Draft.Vision.Imaging;

/// <summary>
/// Exact box-filter resampling weights: each target pixel averages the source span it covers, with
/// fractional weights at the edges. Unlike sampling the first source pixel of each cell, this introduces
/// no shift, which matters because the matcher reports offsets to judge the slot calibration.
/// </summary>
internal static class Resampler
{
    /// <summary>For each target index: the first source index and the weights (summing to 1) from there.</summary>
    public static (int Start, float[] Weights)[] Taps(int source, int target)
    {
        var taps = new (int, float[])[target];
        var scale = (double)source / target;
        for (var t = 0; t < target; t++)
        {
            var from = t * scale;
            var to = (t + 1) * scale;
            var start = (int)Math.Floor(from);
            var end = Math.Min(source, (int)Math.Ceiling(to));
            var weights = new float[Math.Max(1, end - start)];
            for (var s = start; s < end; s++)
            {
                weights[s - start] = (float)((Math.Min(to, s + 1) - Math.Max(from, s)) / (to - from));
            }

            taps[t] = (Math.Min(start, source - 1), weights);
        }

        return taps;
    }
}
