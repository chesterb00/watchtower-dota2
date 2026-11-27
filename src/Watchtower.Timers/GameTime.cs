using System.Globalization;

namespace Watchtower.Timers;

/// <summary>Game-clock time parsing ("m:ss", "-1:30", "420") and countdown formatting.</summary>
public static class GameTime
{
    public static bool TryParse(string? text, out int seconds)
    {
        seconds = 0;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var value = text.Trim();
        var negative = value.StartsWith('-');
        if (negative)
        {
            value = value[1..];
        }

        var colon = value.IndexOf(':');
        if (colon < 0)
        {
            if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out seconds))
            {
                return false;
            }
        }
        else
        {
            var minutesText = value[..colon];
            var secondsText = value[(colon + 1)..];
            if (secondsText.Length != 2
                || !int.TryParse(minutesText, NumberStyles.None, CultureInfo.InvariantCulture, out var minutes)
                || !int.TryParse(secondsText, NumberStyles.None, CultureInfo.InvariantCulture, out var rest)
                || rest > 59
                || minutes > 600)
            {
                return false;
            }

            seconds = (minutes * 60) + rest;
        }

        if (negative)
        {
            seconds = -seconds;
        }

        return true;
    }

    /// <summary>"m:ss" for a whole number of seconds (negative values get a leading '-').</summary>
    public static string Format(int seconds)
    {
        var sign = seconds < 0 ? "-" : string.Empty;
        var abs = Math.Abs(seconds);
        return string.Create(CultureInfo.InvariantCulture, $"{sign}{abs / 60}:{abs % 60:00}");
    }

    /// <summary>Countdown display: rounds up so "0:01" shows until the spawn actually happens.</summary>
    public static string FormatCountdown(double remainingSeconds) =>
        Format((int)Math.Ceiling(Math.Max(0, remainingSeconds) - 1e-9));

    /// <summary>Clock display: rounds down like Dota's own clock.</summary>
    public static string FormatClock(double clockSeconds) => Format((int)Math.Floor(clockSeconds + 1e-9));
}
