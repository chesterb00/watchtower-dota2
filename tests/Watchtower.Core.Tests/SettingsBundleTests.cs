using Watchtower.Core.Configuration;

namespace Watchtower.Core.Tests;

public sealed class SettingsBundleTests
{
    private static readonly DateTimeOffset ExportedAt = new(2026, 11, 27, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Export_never_contains_secrets_or_machine_specific_values()
    {
        var settings = Customised();

        var bundle = SettingsBundle.Create(settings, "{ \"timers\": [] }", ExportedAt);

        Assert.DoesNotContain(settings.Gsi.AuthToken!, bundle, StringComparison.Ordinal);
        Assert.DoesNotContain("ENCRYPTED-STRATZ", bundle, StringComparison.Ordinal);
        Assert.DoesNotContain(@"D:\Games\dota 2 beta", bundle.Replace(@"\\", @"\", StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.DoesNotContain("{headset-id}", bundle, StringComparison.Ordinal);
        Assert.DoesNotContain("Gaming Headset", bundle, StringComparison.Ordinal);
        Assert.Equal(new string('a', 32), settings.Gsi.AuthToken); // the live settings object is untouched
    }

    [Fact]
    public void Export_then_import_round_trips_portable_settings_and_timers()
    {
        var bundle = SettingsBundle.Create(Customised(), "// my timers\n{ \"timers\": [] }", ExportedAt);

        Assert.True(SettingsBundle.TryRead(bundle, out var imported, out var timers, out var error), error);

        Assert.Equal("Ctrl+Alt+Numpad1", imported!.Hotkeys.RoshanKilled);
        Assert.Null(imported.Hotkeys.Mute);
        Assert.Equal(1.5, imported.Overlay.HudScale);
        Assert.Equal(0.42, imported.Audio.MasterVolume);
        Assert.False(imported.Audio.VoiceCues);
        Assert.Equal("// my timers\n{ \"timers\": [] }", timers);
    }

    [Fact]
    public void Import_keeps_this_pcs_token_port_dota_folder_and_audio_device()
    {
        var bundle = SettingsBundle.Create(Customised(), "{}", ExportedAt);
        SettingsBundle.TryRead(bundle, out var imported, out _, out _);
        var target = new AppSettings();
        target.Gsi.AuthToken = new string('f', 32);
        target.Gsi.Port = 50000;
        target.Gsi.DotaPathOverride = @"E:\Steam\dota 2 beta";
        target.Data.StratzTokenProtected = "MINE";
        target.Audio.OutputDeviceId = "{speakers}";
        target.Audio.OutputDeviceName = "Speakers";

        SettingsBundle.ApplyPortable(imported!, target);

        Assert.Equal(new string('f', 32), target.Gsi.AuthToken);
        Assert.Equal(50000, target.Gsi.Port);
        Assert.Equal(@"E:\Steam\dota 2 beta", target.Gsi.DotaPathOverride);
        Assert.Equal("MINE", target.Data.StratzTokenProtected);
        Assert.Equal("{speakers}", target.Audio.OutputDeviceId);
        Assert.Equal("Ctrl+Alt+Numpad1", target.Hotkeys.RoshanKilled);
        Assert.Equal(0.42, target.Audio.MasterVolume);
    }

    [Theory]
    [InlineData("{ \"format\": \"something-else\", \"version\": 1 }", "not a Watchtower settings export")]
    [InlineData("{ \"format\": \"watchtower-settings\", \"version\": 99 }", "newer Watchtower")]
    [InlineData("not json at all", "could not be read")]
    public void Foreign_newer_or_broken_files_are_refused(string json, string expected)
    {
        Assert.False(SettingsBundle.TryRead(json, out _, out _, out var error));
        Assert.Contains(expected, error, StringComparison.Ordinal);
    }

    [Fact]
    public void Reset_restores_defaults_but_keeps_the_connection()
    {
        var settings = Customised();

        SettingsBundle.ResetPortable(settings);

        Assert.Equal(HotkeyDefaults.RoshanKilled, settings.Hotkeys.RoshanKilled);
        Assert.Equal(1.0, settings.Overlay.HudScale);
        Assert.Equal(0.8, settings.Audio.MasterVolume);
        Assert.True(settings.Audio.VoiceCues);
        Assert.Equal(new string('a', 32), settings.Gsi.AuthToken);
        Assert.Equal("{headset-id}", settings.Audio.OutputDeviceId);
    }

    private static AppSettings Customised()
    {
        var settings = new AppSettings();
        settings.Gsi.AuthToken = new string('a', 32);
        settings.Gsi.DotaPathOverride = @"D:\Games\dota 2 beta";
        settings.Data.StratzTokenProtected = "ENCRYPTED-STRATZ";
        settings.Audio.OutputDeviceId = "{headset-id}";
        settings.Audio.OutputDeviceName = "Gaming Headset";
        settings.Audio.MasterVolume = 0.42;
        settings.Audio.VoiceCues = false;
        settings.Hotkeys.RoshanKilled = "Ctrl+Alt+Numpad1";
        settings.Hotkeys.Mute = null;
        settings.Overlay.HudScale = 1.5;
        return settings;
    }
}
