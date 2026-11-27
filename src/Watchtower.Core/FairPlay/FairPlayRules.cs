namespace Watchtower.Core.FairPlay;

/// <summary>User-facing summary of the rules in docs/FAIR_PLAY.md (shown from the tray menu).</summary>
public static class FairPlayRules
{
    public static IReadOnlyList<string> Rules { get; } =
    [
        "Match state comes only from Valve's official Game State Integration, received on 127.0.0.1.",
        "Watchtower never opens, reads or writes the Dota 2 process or its memory. It uses no injection, hooks or drivers.",
        "Game files are never modified. The only file written into Dota's folder is the GSI config in cfg/gamestate_integration.",
        "There is no packet capture and no input automation. Watchtower never clicks, types, picks or bans for you.",
        "Players are never looked up: no Steam IDs, profiles, match histories or hero pools.",
        "Draft screen capture runs only while GSI reports hero selection, and reads only the ten top-bar portraits.",
        "Overlays are separate click-through windows. Nothing is drawn inside the game.",
        "Nothing is downloaded during a match. Meta data updates only when you press the button.",
    ];

    public static string AsNumberedText() =>
        string.Join(Environment.NewLine + Environment.NewLine, Rules.Select((rule, i) => $"{i + 1}. {rule}"));
}
