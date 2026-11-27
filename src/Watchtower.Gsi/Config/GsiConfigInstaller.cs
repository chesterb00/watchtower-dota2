using System.Globalization;
using System.Text;
using Watchtower.Core.Configuration;
using Watchtower.Gsi.Steam;

namespace Watchtower.Gsi.Config;

public enum GsiConfigState
{
    Missing,
    UpToDate,
    Outdated,
}

public enum GsiInstallOutcome
{
    Unchanged,
    Created,
    Updated,
}

/// <summary>
/// Writes, checks and removes Watchtower's Game State Integration config. This is the ONLY file Watchtower
/// ever writes inside the Dota 2 folder (docs/FAIR_PLAY.md, rule 3); its path is fixed and never user-supplied.
/// </summary>
public sealed class GsiConfigInstaller
{
    public const string FileName = "gamestate_integration_watchtower.cfg";

    /// <summary>Exactly the data blocks Watchtower needs, nothing more (data minimisation).</summary>
    public static readonly IReadOnlyList<string> DataBlocks = ["provider", "map", "player", "hero", "draft", "events"];

    private readonly DotaInstallation _installation;

    public GsiConfigInstaller(DotaInstallation installation)
    {
        _installation = installation;
        TargetPath = Path.Combine(installation.GsiDirectory, FileName);
    }

    public string TargetPath { get; }

    public static string Render(int port, string token)
    {
        if (port is < GsiSettings.MinPort or > GsiSettings.MaxPort)
        {
            throw new ArgumentOutOfRangeException(nameof(port));
        }

        if (!GsiSettings.IsValidAuthToken(token))
        {
            throw new ArgumentException("Auth token must be 32-128 hex characters", nameof(token));
        }

        var builder = new StringBuilder()
            .Append("\"Watchtower\"\n{\n")
            .Append(CultureInfo.InvariantCulture, $"    \"uri\"           \"http://127.0.0.1:{port}/\"\n")
            .Append("    \"timeout\"       \"5.0\"\n")
            .Append("    \"buffer\"        \"0.1\"\n")
            .Append("    \"throttle\"      \"0.1\"\n")
            .Append("    \"heartbeat\"     \"5.0\"\n")
            .Append("    \"data\"\n    {\n");
        foreach (var block in DataBlocks)
        {
            builder.Append(CultureInfo.InvariantCulture, $"        \"{block}\"{new string(' ', 14 - block.Length)}\"1\"\n");
        }

        return builder
            .Append("    }\n    \"auth\"\n    {\n")
            .Append(CultureInfo.InvariantCulture, $"        \"token\"         \"{token}\"\n")
            .Append("    }\n}\n")
            .ToString();
    }

    public GsiConfigState Inspect(int port, string token)
    {
        if (!File.Exists(TargetPath))
        {
            return GsiConfigState.Missing;
        }

        return string.Equals(File.ReadAllText(TargetPath), Render(port, token), StringComparison.Ordinal)
            ? GsiConfigState.UpToDate
            : GsiConfigState.Outdated;
    }

    /// <summary>Creates or refreshes the config. Dota reads it at startup, so a running Dota must be restarted.</summary>
    public GsiInstallOutcome Install(int port, string token)
    {
        if (!Directory.Exists(_installation.CfgDirectory))
        {
            throw new DirectoryNotFoundException("Dota 2 cfg folder not found; is this a Dota 2 install?");
        }

        var state = Inspect(port, token);
        if (state == GsiConfigState.UpToDate)
        {
            return GsiInstallOutcome.Unchanged;
        }

        Directory.CreateDirectory(_installation.GsiDirectory);
        File.WriteAllText(TargetPath, Render(port, token), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        return state == GsiConfigState.Missing ? GsiInstallOutcome.Created : GsiInstallOutcome.Updated;
    }

    /// <summary>Deletes Watchtower's config (and nothing else). Returns false if it was not there.</summary>
    public bool Remove()
    {
        if (!File.Exists(TargetPath))
        {
            return false;
        }

        File.Delete(TargetPath);
        return true;
    }
}
