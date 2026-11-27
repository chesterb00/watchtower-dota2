using Watchtower.Timers.Config;

namespace Watchtower.Timers.Tests;

public sealed class ConfigTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("watchtower-timers-").FullName;

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public void Built_in_defaults_are_valid_and_complete()
    {
        var result = TimerConfigLoader.Load(TimerConfigLoader.DefaultConfigText);

        Assert.True(result.IsValid, string.Join("; ", result.Errors));
        Assert.Equal("7.42", result.Config!.Patch);
        Assert.Equal(
            new[] { "bounty", "water", "power", "wisdom", "lotus", "stack", "pull", "tormentor", "roshan" },
            result.Config.Timers.Select(t => t.Id));
    }

    [Fact]
    public void Default_audio_matches_the_plan()
    {
        var withAudio = TimerConfigLoader.Defaults.Timers.Where(t => t.Audio.Enabled).Select(t => t.Id).Order();

        Assert.Equal(new[] { "lotus", "power", "roshan", "tormentor", "wisdom" }, withAudio);
        Assert.All(TimerConfigLoader.Defaults.Timers, t => Assert.Equal(new[] { 60, 30, 10 }, t.Audio.Leads));
    }

    [Fact]
    public void Roshan_defaults_match_7_42()
    {
        var roshan = TimerConfigLoader.Defaults.Timers.Single(t => t.Id == "roshan").Objective!;

        Assert.Equal(480, roshan.BaseRespawn);
        Assert.Equal(180, roshan.RespawnVariance);
        Assert.Equal(60, roshan.DecrementPerKill);
        Assert.Equal(300, roshan.MinimumBase);
        Assert.Equal(300, roshan.Aegis);
    }

    [Theory]
    [InlineData("7:00", 420)]
    [InlineData("0:53", 53)]
    [InlineData("-1:30", -90)]
    [InlineData("420", 420)]
    [InlineData(" 15:00 ", 900)]
    public void Times_parse(string text, int seconds)
    {
        Assert.True(GameTime.TryParse(text, out var parsed));
        Assert.Equal(seconds, parsed);
    }

    [Theory]
    [InlineData("7:60")]
    [InlineData("7:5")]
    [InlineData("abc")]
    [InlineData("")]
    [InlineData("1:2:3")]
    public void Bad_times_are_rejected(string text) => Assert.False(GameTime.TryParse(text, out _));

    [Fact]
    public void Numbers_comments_and_trailing_commas_are_accepted()
    {
        var result = TimerConfigLoader.Load("""
            {
              // a comment
              "timers": [
                { "id": "x", "schedule": { "type": "recurring", "first": 60, "every": "1:00", }, },
              ],
            }
            """);

        Assert.True(result.IsValid, string.Join("; ", result.Errors));
        Assert.Equal(60, ((RecurringSchedule)result.Config!.Timers[0].Schedule!).First);
    }

    [Fact]
    public void All_problems_are_reported_with_their_location()
    {
        var result = TimerConfigLoader.Load("""
            {
              "display": { "maxRows": 0 },
              "timers": [
                { "id": "a", "schedule": { "type": "recurring", "every": "0:00" } },
                { "id": "a", "schedule": { "type": "list", "at": ["2:00"] } },
                { "id": "Bad Id", "schedule": { "type": "list", "at": ["2:00"] } },
                { "id": "b", "schedule": { "type": "perMinute", "atSecond": [60] } },
                { "id": "c", "schedule": { "type": "list", "at": ["2:61"] } },
                { "id": "d", "type": "dragon" },
                { "id": "e", "type": "roshan" },
                { "id": "f", "schedule": { "type": "list", "at": ["1:00"] }, "audio": { "volume": 3, "leads": [0] } }
              ]
            }
            """);

        Assert.False(result.IsValid);
        var all = string.Join("\n", result.Errors);
        Assert.Contains("display.maxRows", all, StringComparison.Ordinal);
        Assert.Contains("timers[0] \"a\": schedule.every must be at least 0:01", all, StringComparison.Ordinal);
        Assert.Contains("duplicate id \"a\"", all, StringComparison.Ordinal);
        Assert.Contains("\"id\" is required", all, StringComparison.Ordinal);
        Assert.Contains("atSecond must list seconds between 0 and 59", all, StringComparison.Ordinal);
        Assert.Contains("\"2:61\" is not a time", all, StringComparison.Ordinal);
        Assert.Contains("unknown type \"dragon\"", all, StringComparison.Ordinal);
        Assert.Contains("baseRespawn is required", all, StringComparison.Ordinal);
        Assert.Contains("volume must be between 0 and 1", all, StringComparison.Ordinal);
        Assert.Contains("leads must be seconds between 1 and 600", all, StringComparison.Ordinal);
    }

    [Fact]
    public void Broken_json_reports_a_line_number()
    {
        var result = TimerConfigLoader.Load("{\n  \"timers\": [\n    { \"id\": \"x\" \n  ]\n}");

        Assert.False(result.IsValid);
        Assert.Contains("line", Assert.Single(result.Errors), StringComparison.Ordinal);
    }

    [Fact]
    public void Turbo_overrides_merge_over_the_normal_schedule()
    {
        var result = TimerConfigLoader.Load("""
            { "timers": [ { "id": "x", "schedule": { "type": "recurring", "first": "6:00", "every": "2:00" }, "turbo": { "every": "1:00" } } ] }
            """);

        var timer = result.Config!.Timers[0];
        Assert.Equal(new RecurringSchedule(360, 60, null), timer.ScheduleFor(turbo: true));
        Assert.Equal(new RecurringSchedule(360, 120, null), timer.ScheduleFor(turbo: false));
    }

    [Fact]
    public void Disabled_and_sound_only_timers_have_no_hud_row()
    {
        var config = TimerConfigLoader.Load("""
            { "timers": [
                { "id": "a", "schedule": { "type": "list", "at": ["1:00"] } },
                { "id": "b", "enabled": false, "schedule": { "type": "list", "at": ["1:00"] } },
                { "id": "c", "visible": false, "schedule": { "type": "list", "at": ["1:00"] } } ] }
            """).Config!;

        var rows = TimerEngine.Evaluate(config, new TimerContext(0, false, true, false));

        Assert.Equal("a", Assert.Single(rows).Id);
    }

    [Fact]
    public void Store_writes_defaults_and_schema_on_first_start()
    {
        using var store = new TimerConfigStore(_dir);

        var snapshot = store.Start(watch: false);

        Assert.Equal(TimerConfigSource.File, snapshot.Source);
        Assert.Equal(TimerConfigLoader.DefaultConfigText, File.ReadAllText(Path.Combine(_dir, "timers.jsonc")));
        Assert.True(File.Exists(Path.Combine(_dir, "timers.schema.json")));
    }

    [Fact]
    public void A_broken_edit_keeps_the_last_valid_config_and_a_fix_is_picked_up()
    {
        using var store = new TimerConfigStore(_dir);
        store.Start(watch: false);
        var path = Path.Combine(_dir, "timers.jsonc");

        File.WriteAllText(path, TimerConfigLoader.DefaultConfigText.Replace("\"every\": \"2:00\"", "\"every\": \"two\"", StringComparison.Ordinal));
        var broken = store.Reload();
        Assert.Equal(TimerConfigSource.LastValid, broken.Source);
        Assert.Contains("\"two\" is not a time", broken.Errors[0], StringComparison.Ordinal);
        Assert.Equal(9, broken.Config.Timers.Count);

        File.WriteAllText(path, TimerConfigLoader.DefaultConfigText.Replace("\"every\": \"2:00\"", "\"every\": \"3:00\"", StringComparison.Ordinal));
        var fixedUp = store.Reload();
        Assert.Equal(TimerConfigSource.File, fixedUp.Source);
        Assert.Equal(180, ((RecurringSchedule)fixedUp.Config.Timers.Single(t => t.Id == "power").Schedule!).Every);
    }

    [Fact]
    public void A_broken_file_at_startup_falls_back_to_built_in_defaults()
    {
        File.WriteAllText(Path.Combine(_dir, "timers.jsonc"), "{ nope");
        using var store = new TimerConfigStore(_dir);

        var snapshot = store.Start(watch: false);

        Assert.Equal(TimerConfigSource.BuiltInDefaults, snapshot.Source);
        Assert.NotEmpty(snapshot.Errors);
        Assert.Equal(9, snapshot.Config.Timers.Count);
    }

    [Fact]
    public void Restore_defaults_keeps_a_backup()
    {
        File.WriteAllText(Path.Combine(_dir, "timers.jsonc"), "{ \"timers\": [ { \"id\": \"mine\", \"schedule\": { \"type\": \"list\", \"at\": [\"1:00\"] } } ] }");
        using var store = new TimerConfigStore(_dir);
        store.Start(watch: false);

        var restored = store.RestoreDefaults();

        Assert.Equal(9, restored.Config.Timers.Count);
        Assert.Contains("\"mine\"", File.ReadAllText(Path.Combine(_dir, "timers.jsonc.bak")), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Saving_the_file_reloads_automatically()
    {
        using var store = new TimerConfigStore(_dir);
        store.Start(watch: true);
        var reloaded = new TaskCompletionSource<TimerConfigSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        store.Changed += (_, s) =>
        {
            if (s.Config.Timers.Count == 1)
            {
                reloaded.TrySetResult(s);
            }
        };

        await File.WriteAllTextAsync(
            Path.Combine(_dir, "timers.jsonc"),
            "{ \"timers\": [ { \"id\": \"only\", \"schedule\": { \"type\": \"list\", \"at\": [\"1:00\"] } } ] }",
            TestContext.Current.CancellationToken);

        var snapshot = await reloaded.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.Equal("only", snapshot.Config.Timers[0].Id);
    }
}
