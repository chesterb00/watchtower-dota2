using Watchtower.Core.Configuration;

namespace Watchtower.Core.Tests;

public sealed class SettingsStoreTests : IDisposable
{
    private readonly TempDirectory _dir = new();

    public void Dispose() => _dir.Dispose();

    [Fact]
    public void Missing_file_yields_defaults_and_writes_them()
    {
        var store = new SettingsStore(_dir.File("settings.json"));

        var settings = store.Load();

        Assert.True(File.Exists(store.FilePath));
        Assert.Equal(AppSettings.CurrentSchemaVersion, settings.SchemaVersion);
        Assert.Equal(GsiSettings.DefaultPort, settings.Gsi.Port);
        Assert.Null(settings.Audio.OutputDeviceId);
    }

    [Fact]
    public void Default_hotkeys_match_the_approved_plan()
    {
        var hotkeys = new AppSettings().Hotkeys;

        Assert.Equal("Ctrl+Shift+F9", hotkeys.RoshanKilled);
        Assert.Equal("Ctrl+Shift+F10", hotkeys.TormentorKilled);
        Assert.Equal("Ctrl+Shift+F11", hotkeys.Undo);
        Assert.Equal("Ctrl+Shift+F12", hotkeys.Mute);
        Assert.Equal("Ctrl+Shift+F8", hotkeys.DraftRescan);
        Assert.Equal("Ctrl+Shift+F7", hotkeys.InteractiveMode);
        Assert.Equal(6, hotkeys.Describe().Count);
    }

    [Fact]
    public void Round_trip_preserves_values_including_disabled_hotkeys_and_audio_device()
    {
        var store = new SettingsStore(_dir.File("settings.json"));
        var settings = store.Load();
        settings.Hotkeys.RoshanKilled = "Ctrl+Alt+Numpad1";
        settings.Hotkeys.Mute = null;
        settings.Audio.OutputDeviceId = "{0.0.0.00000000}.{headset}";
        settings.Audio.OutputDeviceName = "Headset";
        settings.Audio.MasterVolume = 0.35;
        settings.Draft.FavoritesByPosition["1"] = ["npc_dota_hero_juggernaut"];

        store.Save(settings);
        var reloaded = new SettingsStore(store.FilePath).Load();

        Assert.Equal("Ctrl+Alt+Numpad1", reloaded.Hotkeys.RoshanKilled);
        Assert.Null(reloaded.Hotkeys.Mute);
        Assert.Equal("{0.0.0.00000000}.{headset}", reloaded.Audio.OutputDeviceId);
        Assert.Equal("Headset", reloaded.Audio.OutputDeviceName);
        Assert.Equal(0.35, reloaded.Audio.MasterVolume);
        Assert.Equal("npc_dota_hero_juggernaut", Assert.Single(reloaded.Draft.FavoritesByPosition["1"]));
    }

    [Fact]
    public void Missing_properties_keep_defaults_and_comments_are_allowed()
    {
        var path = _dir.File("settings.json");
        File.WriteAllText(path, """
            {
              // hand-edited: only one value present
              "audio": { "masterVolume": 0.5, },
            }
            """);

        var settings = new SettingsStore(path).Load();

        Assert.Equal(0.5, settings.Audio.MasterVolume);
        Assert.Equal(HotkeyDefaults.RoshanKilled, settings.Hotkeys.RoshanKilled);
        Assert.Equal(GsiSettings.DefaultPort, settings.Gsi.Port);
    }

    [Fact]
    public void Out_of_range_and_null_values_are_repaired()
    {
        var path = _dir.File("settings.json");
        File.WriteAllText(path, """
            { "gsi": { "port": 80 }, "audio": { "masterVolume": 7, "outputDeviceId": "  " },
              "overlay": null, "hotkeys": { "undo": "   " }, "diagnostics": { "logRetentionDays": 0 } }
            """);

        var settings = new SettingsStore(path).Load();

        Assert.Equal(GsiSettings.DefaultPort, settings.Gsi.Port);
        Assert.Equal(1.0, settings.Audio.MasterVolume);
        Assert.Null(settings.Audio.OutputDeviceId);
        Assert.NotNull(settings.Overlay);
        Assert.Null(settings.Hotkeys.Undo);
        Assert.Equal(7, settings.Diagnostics.LogRetentionDays);
    }

    [Fact]
    public void Corrupt_file_is_backed_up_and_replaced_with_defaults()
    {
        var path = _dir.File("settings.json");
        File.WriteAllText(path, "{ this is not json");
        var time = new FixedTimeProvider(new DateTimeOffset(2026, 11, 26, 14, 30, 5, TimeSpan.Zero));

        var settings = new SettingsStore(path, time: time).Load();

        Assert.Equal(GsiSettings.DefaultPort, settings.Gsi.Port);
        var backup = _dir.File("settings.json.corrupt-20261126-143005");
        Assert.True(File.Exists(backup));
        Assert.Equal("{ this is not json", File.ReadAllText(backup));
        Assert.Contains("\"schemaVersion\"", File.ReadAllText(path), StringComparison.Ordinal);
    }

    [Fact]
    public void Written_file_is_human_readable()
    {
        var store = new SettingsStore(_dir.File("settings.json"));
        store.Load();

        var text = File.ReadAllText(store.FilePath);

        Assert.Contains("\"roshanKilled\": \"Ctrl+Shift+F9\"", text, StringComparison.Ordinal);
        Assert.DoesNotContain("\\u002B", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Save_is_atomic_and_leaves_no_temp_file()
    {
        var store = new SettingsStore(_dir.File("settings.json"));
        store.Save(new AppSettings());

        Assert.False(File.Exists(store.FilePath + ".tmp"));
    }
}
