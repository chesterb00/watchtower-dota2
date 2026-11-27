namespace Watchtower.Core.Configuration;

/// <summary>
/// Root of <c>settings.json</c>. Missing properties keep their defaults, unknown properties are ignored,
/// and <see cref="Normalize"/> repairs out-of-range values, so hand edits can never crash the app.
/// Later issues extend these sections (timers live in their own timers.jsonc, Issue 4).
/// </summary>
public sealed class AppSettings
{
    public const int CurrentSchemaVersion = 1;

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;

    public GsiSettings Gsi { get; set; } = new();

    public HotkeySettings Hotkeys { get; set; } = new();

    public AudioSettings Audio { get; set; } = new();

    public OverlaySettings Overlay { get; set; } = new();

    public DraftSettings Draft { get; set; } = new();

    public DataSettings Data { get; set; } = new();

    public DiagnosticsSettings Diagnostics { get; set; } = new();

    /// <summary>Replaces null sections with defaults and clamps values into their valid ranges.</summary>
    public AppSettings Normalize()
    {
        Gsi ??= new();
        Hotkeys ??= new();
        Audio ??= new();
        Overlay ??= new();
        Draft ??= new();
        Data ??= new();
        Diagnostics ??= new();

        Gsi.Port = Gsi.Port is >= GsiSettings.MinPort and <= GsiSettings.MaxPort ? Gsi.Port : GsiSettings.DefaultPort;
        Gsi.AuthToken = GsiSettings.IsValidAuthToken(Gsi.AuthToken) ? Gsi.AuthToken : null;
        Gsi.DotaPathOverride = string.IsNullOrWhiteSpace(Gsi.DotaPathOverride) ? null : Gsi.DotaPathOverride.Trim();
        Hotkeys.Normalize();
        Audio.OutputDeviceId = string.IsNullOrWhiteSpace(Audio.OutputDeviceId) ? null : Audio.OutputDeviceId.Trim();
        Audio.MasterVolume = Clamp(Audio.MasterVolume, 0, 1, 0.8);
        Overlay.HudScale = Clamp(Overlay.HudScale, 0.5, 3, 1);
        Overlay.HudOpacity = Clamp(Overlay.HudOpacity, 0.2, 1, 0.9);
        Overlay.DraftScale = Clamp(Overlay.DraftScale, 0.5, 3, 1);
        Overlay.Normalize();
        Draft.Bracket = string.IsNullOrWhiteSpace(Draft.Bracket) ? DraftSettings.DefaultBracket : Draft.Bracket.Trim();
        Draft.FavoritesByPosition ??= new();
        Draft.FavoriteMode = Draft.FavoriteMode == FavoriteModes.Highlight ? FavoriteModes.Highlight : FavoriteModes.Prioritize;
        Draft.SuggestionsPerPosition = Math.Clamp(Draft.SuggestionsPerPosition, 3, 5);
        Draft.PinnedPositions = (Draft.PinnedPositions ?? []).Where(p => p is >= 1 and <= 5).Distinct().Order().ToList();
        Diagnostics.LogRetentionDays = Diagnostics.LogRetentionDays is >= 1 and <= 90 ? Diagnostics.LogRetentionDays : 7;
        Diagnostics.LogLevel = string.IsNullOrWhiteSpace(Diagnostics.LogLevel) ? "Information" : Diagnostics.LogLevel.Trim();
        return this;
    }

    private static double Clamp(double value, double min, double max, double fallback) =>
        double.IsFinite(value) ? Math.Clamp(value, min, max) : fallback;
}

public sealed class GsiSettings
{
    public const int DefaultPort = 47570;
    public const int MinPort = 1024;
    public const int MaxPort = 65535;

    /// <summary>Loopback port for the GSI listener (127.0.0.1 only).</summary>
    public int Port { get; set; } = DefaultPort;

    /// <summary>
    /// Shared secret written into the GSI config. Dota echoes it in every payload; anything without it is
    /// rejected, so other local programs cannot feed Watchtower fake game state. Generated on first run.
    /// </summary>
    public string? AuthToken { get; set; }

    /// <summary>Optional Dota 2 folder (".../dota 2 beta") when automatic Steam discovery fails.</summary>
    public string? DotaPathOverride { get; set; }

    /// <summary>Install/refresh the GSI config on startup. Set to false by "Remove config" in Settings.</summary>
    public bool AutoInstallConfig { get; set; } = true;

    public static bool IsValidAuthToken(string? token) =>
        token is { Length: >= 32 and <= 128 } && token.All(char.IsAsciiHexDigit);

    /// <summary>Creates a new 128-bit random token (32 lower-case hex characters).</summary>
    public static string CreateAuthToken() =>
        System.Security.Cryptography.RandomNumberGenerator.GetHexString(32, lowercase: true);
}

/// <summary>
/// Global hotkeys as text, e.g. "Ctrl+Shift+F9". Null (or empty) means the action is disabled.
/// Parsing, conflict detection and live rebinding arrive in Issue 5; the editor in Issue 7.
/// </summary>
public sealed class HotkeySettings
{
    public string? RoshanKilled { get; set; } = HotkeyDefaults.RoshanKilled;

    public string? TormentorKilled { get; set; } = HotkeyDefaults.TormentorKilled;

    public string? Undo { get; set; } = HotkeyDefaults.Undo;

    public string? Mute { get; set; } = HotkeyDefaults.Mute;

    public string? DraftRescan { get; set; } = HotkeyDefaults.DraftRescan;

    public string? InteractiveMode { get; set; } = HotkeyDefaults.InteractiveMode;

    internal void Normalize()
    {
        RoshanKilled = Clean(RoshanKilled);
        TormentorKilled = Clean(TormentorKilled);
        Undo = Clean(Undo);
        Mute = Clean(Mute);
        DraftRescan = Clean(DraftRescan);
        InteractiveMode = Clean(InteractiveMode);
    }

    /// <summary>All actions with their display names, in menu order.</summary>
    public IReadOnlyList<(string Action, string? Binding)> Describe() =>
        Enum.GetValues<Hotkeys.HotkeyAction>().Select(a => (HotkeyDefaults.DisplayName(a), Get(a))).ToList();

    public string? Get(Hotkeys.HotkeyAction action) => action switch
    {
        Hotkeys.HotkeyAction.RoshanKilled => RoshanKilled,
        Hotkeys.HotkeyAction.TormentorKilled => TormentorKilled,
        Hotkeys.HotkeyAction.Undo => Undo,
        Hotkeys.HotkeyAction.Mute => Mute,
        Hotkeys.HotkeyAction.DraftRescan => DraftRescan,
        Hotkeys.HotkeyAction.InteractiveMode => InteractiveMode,
        _ => throw new ArgumentOutOfRangeException(nameof(action)),
    };

    public void Set(Hotkeys.HotkeyAction action, string? gesture)
    {
        var value = string.IsNullOrWhiteSpace(gesture) ? null : gesture.Trim();
        switch (action)
        {
            case Hotkeys.HotkeyAction.RoshanKilled: RoshanKilled = value; break;
            case Hotkeys.HotkeyAction.TormentorKilled: TormentorKilled = value; break;
            case Hotkeys.HotkeyAction.Undo: Undo = value; break;
            case Hotkeys.HotkeyAction.Mute: Mute = value; break;
            case Hotkeys.HotkeyAction.DraftRescan: DraftRescan = value; break;
            case Hotkeys.HotkeyAction.InteractiveMode: InteractiveMode = value; break;
            default: throw new ArgumentOutOfRangeException(nameof(action));
        }
    }

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}

public static class HotkeyDefaults
{
    public const string RoshanKilled = "Ctrl+Shift+F9";
    public const string TormentorKilled = "Ctrl+Shift+F10";
    public const string Undo = "Ctrl+Shift+F11";
    public const string Mute = "Ctrl+Shift+F12";
    public const string DraftRescan = "Ctrl+Shift+F8";
    public const string InteractiveMode = "Ctrl+Shift+F7";

    public static string For(Hotkeys.HotkeyAction action) => action switch
    {
        Hotkeys.HotkeyAction.RoshanKilled => RoshanKilled,
        Hotkeys.HotkeyAction.TormentorKilled => TormentorKilled,
        Hotkeys.HotkeyAction.Undo => Undo,
        Hotkeys.HotkeyAction.Mute => Mute,
        Hotkeys.HotkeyAction.DraftRescan => DraftRescan,
        Hotkeys.HotkeyAction.InteractiveMode => InteractiveMode,
        _ => throw new ArgumentOutOfRangeException(nameof(action)),
    };

    public static string DisplayName(Hotkeys.HotkeyAction action) => action switch
    {
        Hotkeys.HotkeyAction.RoshanKilled => "Roshan killed",
        Hotkeys.HotkeyAction.TormentorKilled => "Tormentor killed",
        Hotkeys.HotkeyAction.Undo => "Undo last kill",
        Hotkeys.HotkeyAction.Mute => "Mute alerts",
        Hotkeys.HotkeyAction.DraftRescan => "Draft rescan",
        Hotkeys.HotkeyAction.InteractiveMode => "Interactive mode",
        _ => action.ToString(),
    };
}

public sealed class AudioSettings
{
    /// <summary>Playback endpoint ID; null follows the Windows default device. Picker arrives in Issue 6/7.</summary>
    public string? OutputDeviceId { get; set; }

    /// <summary>Friendly name of <see cref="OutputDeviceId"/>, for display only.</summary>
    public string? OutputDeviceName { get; set; }

    public double MasterVolume { get; set; } = 0.8;

    public bool Muted { get; set; }

    /// <summary>Spoken cues ("Wisdom in 30 seconds") using Windows' offline voices.</summary>
    public bool VoiceCues { get; set; } = true;

    /// <summary>A short chime before each cue (distinct pitch per timer).</summary>
    public bool Chimes { get; set; } = true;
}

public sealed class OverlaySettings
{
    public double HudScale { get; set; } = 1.0;

    public double HudOpacity { get; set; } = 0.9;

    public double DraftScale { get; set; } = 1.0;

    /// <summary>Show overlays only while Dota 2 (or a Watchtower window) is the active window.</summary>
    public bool OnlyWhenDotaFocused { get; set; } = true;

    /// <summary>Hide overlays from screenshots, recordings and streams (SetWindowDisplayAffinity).</summary>
    public bool HideFromScreenCapture { get; set; } = true;

    /// <summary>
    /// Dragged positions per overlay and resolution, e.g. "hud@3840x2160", as fractions of the game area.
    /// Missing entries use the default anchors.
    /// </summary>
    public Dictionary<string, OverlayPositionSetting> Positions { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    internal void Normalize()
    {
        Positions ??= new(StringComparer.OrdinalIgnoreCase);
        foreach (var key in Positions.Keys.ToList())
        {
            var position = Positions[key];
            if (position is null || !IsFraction(position.X) || !IsFraction(position.Y))
            {
                Positions.Remove(key);
            }
        }
    }

    private static bool IsFraction(double value) => double.IsFinite(value) && value is >= 0 and <= 1;
}

public sealed class OverlayPositionSetting
{
    public double X { get; set; }

    public double Y { get; set; }
}

public sealed class DraftSettings
{
    public const string DefaultBracket = "All";

    public string Bracket { get; set; } = DefaultBracket;

    /// <summary>Favorite hero pool per position ("1".."5" to hero names). Issue 12.</summary>
    public Dictionary<string, List<string>> FavoritesByPosition { get; set; } = new();

    /// <summary>"Prioritize" gives favorites a bonus (≈ +2.5 percentage points); "Highlight" only stars them.</summary>
    public string FavoriteMode { get; set; } = FavoriteModes.Prioritize;

    /// <summary>Suggestions shown per position (3-5).</summary>
    public int SuggestionsPerPosition { get; set; } = 3;

    /// <summary>Compact view: only positions still open (and only the pinned ones, if any are pinned).</summary>
    public bool CompactView { get; set; }

    /// <summary>Positions (1-5) you usually play; the compact view shows only these while they are open.</summary>
    public List<int> PinnedPositions { get; set; } = [];
}

public static class FavoriteModes
{
    public const string Prioritize = "Prioritize";
    public const string Highlight = "Highlight";
}

public sealed class DataSettings
{
    /// <summary>STRATZ token encrypted with Windows DPAPI (current user). Never stored in plain text. Issue 8.</summary>
    public string? StratzTokenProtected { get; set; }

    /// <summary>The Dota client version GSI last reported; a change prompts a meta data refresh. Issue 8.</summary>
    public int? LastGsiProviderVersion { get; set; }
}

public sealed class DiagnosticsSettings
{
    public string LogLevel { get; set; } = "Information";

    public int LogRetentionDays { get; set; } = 7;
}
