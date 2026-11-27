namespace Watchtower.Gsi.Steam;

public enum DotaDisplayMode
{
    Unknown,
    ExclusiveFullscreen,
    Borderless,
    Windowed,
}

public sealed record DisplayModeInfo(DotaDisplayMode Mode, string Detail);

/// <summary>
/// Best-effort, read-only check of Dota's display mode. Overlays are only visible in Borderless or Windowed
/// mode. Dota keeps video settings per Steam user in <c>&lt;Steam&gt;\userdata\&lt;account&gt;\570\local\cfg\video.txt</c>
/// (older builds: <c>game\dota\cfg\video.txt</c>); the most recently written one is used. Files are never
/// modified, and the account folder name is never logged or stored.
/// </summary>
public static class DisplayModeReader
{
    public static DisplayModeInfo Read(DotaInstallation installation, IEnumerable<string> steamRoots)
    {
        var candidates = new List<string> { installation.VideoConfigFile };
        foreach (var root in steamRoots)
        {
            var userdata = Path.Combine(root, "userdata");
            try
            {
                if (Directory.Exists(userdata))
                {
                    candidates.AddRange(Directory.EnumerateDirectories(userdata)
                        .Select(account => Path.Combine(account, SteamLocator.DotaAppId, "local", "cfg", "video.txt")));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Unreadable userdata: fall back to the remaining candidates.
            }
        }

        var newest = candidates
            .Where(path => File.Exists(path))
            .OrderByDescending(path => File.GetLastWriteTimeUtc(path))
            .FirstOrDefault();
        return newest is null
            ? new DisplayModeInfo(DotaDisplayMode.Unknown, "video settings not found")
            : ReadFile(newest);
    }

    internal static DisplayModeInfo ReadFile(string path)
    {
        try
        {
            var config = VdfParser.Parse(File.ReadAllText(path)).Children.Values.FirstOrDefault();
            if (config is null)
            {
                return new DisplayModeInfo(DotaDisplayMode.Unknown, "video settings have no settings block");
            }

            var fullscreen = config.Value("setting.fullscreen");
            var coop = config.Value("setting.coop_fullscreen");
            var noBorder = config.Value("setting.nowindowborder");
            var width = config.Value("setting.defaultres");
            var height = config.Value("setting.defaultresheight");
            var detail = (width is not null && height is not null ? $"{width}x{height}, " : string.Empty)
                + $"fullscreen={fullscreen ?? "?"}, coop_fullscreen={coop ?? "?"}, nowindowborder={noBorder ?? "?"}";
            return new DisplayModeInfo(Interpret(fullscreen, coop, noBorder), detail);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException)
        {
            return new DisplayModeInfo(DotaDisplayMode.Unknown, "video settings unreadable: " + ex.GetType().Name);
        }
    }

    internal static DotaDisplayMode Interpret(string? fullscreen, string? coopFullscreen, string? noWindowBorder)
    {
        if (coopFullscreen == "1" || (fullscreen != "1" && noWindowBorder == "1"))
        {
            return DotaDisplayMode.Borderless;
        }

        return fullscreen switch
        {
            "1" => DotaDisplayMode.ExclusiveFullscreen,
            "0" => DotaDisplayMode.Windowed,
            _ => DotaDisplayMode.Unknown,
        };
    }
}
