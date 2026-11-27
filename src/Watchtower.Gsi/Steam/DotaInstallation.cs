namespace Watchtower.Gsi.Steam;

/// <summary>A Dota 2 install folder (".../steamapps/common/dota 2 beta").</summary>
public sealed record DotaInstallation(string RootDirectory)
{
    public string GameDotaDirectory => Path.Combine(RootDirectory, "game", "dota");

    public string CfgDirectory => Path.Combine(GameDotaDirectory, "cfg");

    public string GsiDirectory => Path.Combine(CfgDirectory, "gamestate_integration");

    public string VideoConfigFile => Path.Combine(CfgDirectory, "video.txt");

    /// <summary>
    /// Accepts the install root or its game\dota subfolder; returns null unless game\dota exists.
    /// </summary>
    public static DotaInstallation? TryFromPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        string root;
        try
        {
            root = Path.GetFullPath(path.Trim().Trim('"'));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }

        var trimmed = root.TrimEnd('\\', '/');
        var gameDota = Path.Combine("game", "dota");
        if (trimmed.EndsWith(Path.DirectorySeparatorChar + gameDota, StringComparison.OrdinalIgnoreCase))
        {
            root = trimmed[..^(gameDota.Length + 1)];
        }

        return Directory.Exists(Path.Combine(root, "game", "dota")) ? new DotaInstallation(root.TrimEnd('\\', '/')) : null;
    }
}
