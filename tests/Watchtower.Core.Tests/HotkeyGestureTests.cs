using Watchtower.Core.Configuration;
using Watchtower.Core.Hotkeys;

namespace Watchtower.Core.Tests;

public sealed class HotkeyGestureTests
{
    [Theory]
    [InlineData("Ctrl+Shift+F9", HotkeyModifiers.Control | HotkeyModifiers.Shift, "F9", 0x78u)]
    [InlineData("control + shift + f10", HotkeyModifiers.Control | HotkeyModifiers.Shift, "F10", 0x79u)]
    [InlineData("Alt+Num5", HotkeyModifiers.Alt, "Numpad5", 0x65u)]
    [InlineData("Ctrl+PgUp", HotkeyModifiers.Control, "PageUp", 0x21u)]
    [InlineData("Shift+Ctrl+R", HotkeyModifiers.Control | HotkeyModifiers.Shift, "R", 0x52u)]
    [InlineData("Win+Alt+1", HotkeyModifiers.Win | HotkeyModifiers.Alt, "1", 0x31u)]
    [InlineData("F24", HotkeyModifiers.None, "F24", 0x87u)]
    public void Parses_with_aliases_and_any_modifier_order(string text, HotkeyModifiers modifiers, string key, uint vk)
    {
        Assert.True(HotkeyGesture.TryParse(text, out var gesture, out var error), error);

        Assert.Equal(modifiers, gesture.Modifiers);
        Assert.Equal(key, gesture.Key);
        Assert.Equal(vk, gesture.VirtualKey);
    }

    [Theory]
    [InlineData("Shift+Ctrl+R", "Ctrl+Shift+R")]
    [InlineData("alt+ctrl+num1", "Ctrl+Alt+Numpad1")]
    public void Formats_canonically(string text, string expected)
    {
        Assert.True(HotkeyGesture.TryParse(text, out var gesture, out _));
        Assert.Equal(expected, gesture.ToString());
    }

    [Theory]
    [InlineData("", "No key combination")]
    [InlineData("Ctrl+Shift", "Add a main key")]
    [InlineData("Ctrl+A+B", "more than one main key")]
    [InlineData("Ctrl+Banana", "not a supported key")]
    [InlineData("Ctrl++", "not a key combination")]
    public void Rejects_malformed_text_with_a_reason(string text, string expected)
    {
        Assert.False(HotkeyGesture.TryParse(text, out _, out var error));
        Assert.Contains(expected, error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("R")]
    [InlineData("Shift+Q")]
    [InlineData("Space")]
    [InlineData("F9")]
    public void Plain_or_shift_only_keys_are_refused_because_dota_would_lose_them(string text)
    {
        Assert.True(HotkeyGesture.TryParse(text, out var gesture, out _));
        var (error, _) = HotkeyRules.Check(gesture);
        Assert.NotNull(error);
    }

    [Theory]
    [InlineData("F24")]
    [InlineData("Pause")]
    [InlineData("Ctrl+Shift+F9")]
    [InlineData("Alt+F9")]
    public void Safe_combinations_pass(string text)
    {
        Assert.True(HotkeyGesture.TryParse(text, out var gesture, out _));
        Assert.Equal((null, null), HotkeyRules.Check(gesture));
    }

    [Fact]
    public void Ctrl_alt_is_allowed_with_an_altgr_warning()
    {
        Assert.True(HotkeyGesture.TryParse("Ctrl+Alt+R", out var gesture, out _));
        var (error, warning) = HotkeyRules.Check(gesture);

        Assert.Null(error);
        Assert.Contains("AltGr", warning, StringComparison.Ordinal);
    }

    [Fact]
    public void Every_default_hotkey_parses_and_is_safe()
    {
        foreach (var action in Enum.GetValues<HotkeyAction>())
        {
            Assert.True(HotkeyGesture.TryParse(HotkeyDefaults.For(action), out var gesture, out var error), error);
            Assert.Equal((null, null), HotkeyRules.Check(gesture));
        }
    }

    [Fact]
    public void Virtual_keys_map_back_to_names_for_the_recorder()
    {
        Assert.Equal("F9", HotkeyKeys.NameFor(0x78));
        Assert.Equal("Numpad0", HotkeyKeys.NameFor(0x60));
        Assert.Null(HotkeyKeys.NameFor(0x5B)); // left Windows key on its own is not a main key
    }

    [Fact]
    public void Settings_get_and_set_cover_every_action()
    {
        var settings = new HotkeySettings();
        foreach (var action in Enum.GetValues<HotkeyAction>())
        {
            Assert.Equal(HotkeyDefaults.For(action), settings.Get(action));
            settings.Set(action, "  ");
            Assert.Null(settings.Get(action));
            settings.Set(action, "Ctrl+Alt+F1");
            Assert.Equal("Ctrl+Alt+F1", settings.Get(action));
        }
    }
}
