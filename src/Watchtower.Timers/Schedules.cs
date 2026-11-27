namespace Watchtower.Timers;

/// <summary>A set of spawn times on the game clock.</summary>
public interface ISchedule
{
    /// <summary>The first occurrence at or after <paramref name="from"/>, or null if there are no more.</summary>
    double? Next(double from);
}

/// <summary><c>first</c>, then every <c>every</c> seconds, optionally ending at <c>until</c>.</summary>
public sealed record RecurringSchedule(int First, int Every, int? Until) : ISchedule
{
    public double? Next(double from)
    {
        double candidate = First;
        if (from > First)
        {
            var steps = Math.Ceiling(((from - First) / Every) - 1e-9);
            candidate = First + (steps * Every);
        }

        return Until is { } until && candidate > until + 1e-9 ? null : candidate;
    }
}

/// <summary>A fixed list of times (e.g. water runes at 2:00 and 4:00).</summary>
public sealed record ListSchedule(IReadOnlyList<int> Times) : ISchedule
{
    public double? Next(double from)
    {
        foreach (var time in Times)
        {
            if (time >= from - 1e-9)
            {
                return time;
            }
        }

        return null;
    }
}

/// <summary>Every minute at the given seconds (e.g. stacks at :53), from <c>from</c> until <c>until</c>.</summary>
public sealed record PerMinuteSchedule(IReadOnlyList<int> Seconds, int From, int? Until) : ISchedule
{
    public double? Next(double from)
    {
        var start = Math.Max(from, From);
        var minute = (int)Math.Floor(start / 60);
        for (var m = minute; m <= minute + 1; m++)
        {
            foreach (var second in Seconds)
            {
                double candidate = (m * 60) + second;
                if (candidate >= start - 1e-9)
                {
                    return Until is { } until && candidate > until + 1e-9 ? null : candidate;
                }
            }
        }

        return null;
    }
}
