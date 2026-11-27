using Watchtower.Timers.Config;

namespace Watchtower.Timers.Tests;

public sealed class TimerConfigWriterTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("watchtower-writer-").FullName;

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
    public void Defaults_round_trip_through_the_editor_unchanged()
    {
        var file = TimerConfigWriter.Parse(TimerConfigLoader.DefaultConfigText)!;

        var written = TimerConfigWriter.Write(file);
        var reloaded = TimerConfigLoader.Load(written);

        Assert.True(reloaded.IsValid, string.Join("; ", reloaded.Errors));
        Assert.StartsWith("// Watchtower timers.", written, StringComparison.Ordinal);
        Assert.Contains("\"$schema\": \"./timers.schema.json\"", written, StringComparison.Ordinal);
        Assert.DoesNotContain("null", written, StringComparison.Ordinal);
        Assert.Equal(TimerConfigLoader.Defaults.Timers.Select(t => t.Id), reloaded.Config!.Timers.Select(t => t.Id));
        Assert.Equal(SpawnTimeline(TimerConfigLoader.Defaults), SpawnTimeline(reloaded.Config));
        Assert.Equal(TimerConfigLoader.Defaults.Timers.Select(t => t.Objective), reloaded.Config.Timers.Select(t => t.Objective));
        Assert.Equal(TimerConfigLoader.Defaults.Timers.Select(t => t.Audio.Enabled), reloaded.Config.Timers.Select(t => t.Audio.Enabled));
        Assert.True(reloaded.Config.Timers.Single(t => t.Id == "roshan").AlertAtMaxRespawn);
    }

    /// <summary>Every timer's next spawn (normal and Turbo) every 7 s across a 30-minute match.</summary>
    private static List<string> SpawnTimeline(TimerConfig config)
    {
        var timeline = new List<string>();
        foreach (var timer in config.Timers.Where(t => t.Kind == TimerKind.Schedule))
        {
            for (var clock = -90; clock <= 1800; clock += 7)
            {
                timeline.Add($"{timer.Id}@{clock}: {TimerEngine.NextSpawn(timer, clock, turbo: false)} / {TimerEngine.NextSpawn(timer, clock, turbo: true)}");
            }
        }

        return timeline;
    }

    [Fact]
    public void Editor_changes_are_written_and_take_effect()
    {
        var file = TimerConfigWriter.Parse(TimerConfigLoader.DefaultConfigText)!;
        var bounty = file.Timers!.Single(t => t.Id == "bounty");
        bounty.Audio = new AudioEntry { Enabled = true, Leads = [45, 15], Volume = 0.5, Sound = @"C:\sounds\bounty.ogg" };
        file.Timers!.Single(t => t.Id == "pull").Enabled = false;
        file.Timers!.Single(t => t.Id == "stack").Visible = false;
        file.Display = new DisplayEntry { MaxRows = 4 };

        var config = TimerConfigLoader.Load(TimerConfigWriter.Write(file)).Config!;

        var compiled = config.Timers.Single(t => t.Id == "bounty").Audio;
        Assert.True(compiled.Enabled);
        Assert.Equal(new[] { 45, 15 }, compiled.Leads);
        Assert.Equal(0.5, compiled.Volume);
        Assert.Equal(@"C:\sounds\bounty.ogg", compiled.Sound);
        Assert.False(config.Timers.Single(t => t.Id == "pull").Enabled);
        Assert.False(config.Timers.Single(t => t.Id == "stack").Visible);
        Assert.Equal(4, config.Display.MaxRows);
    }

    [Fact]
    public void Non_ascii_labels_stay_readable()
    {
        var file = TimerConfigWriter.Parse(TimerConfigLoader.DefaultConfigText)!;
        file.Timers![0].Label = "Bounty · Rune";

        Assert.Contains("\"label\": \"Bounty · Rune\"", TimerConfigWriter.Write(file), StringComparison.Ordinal);
    }

    [Fact]
    public void Invalid_json_cannot_be_edited()
    {
        Assert.Null(TimerConfigWriter.Parse("{ not json"));
    }

    [Theory]
    [InlineData("60, 30, 10", new[] { 60, 30, 10 })]
    [InlineData("10 30;60", new[] { 60, 30, 10 })]
    [InlineData("30,30", new[] { 30 })]
    [InlineData("", new int[0])]
    public void Warning_times_parse(string text, int[] expected)
    {
        Assert.Equal(expected, TimerConfigWriter.ParseLeads(text, out var error));
        Assert.Null(error);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("601")]
    [InlineData("abc")]
    [InlineData("-5")]
    public void Bad_warning_times_are_rejected(string text)
    {
        Assert.Null(TimerConfigWriter.ParseLeads(text, out var error));
        Assert.NotNull(error);
    }

    [Fact]
    public void Store_save_rejects_invalid_text_and_leaves_the_file_alone()
    {
        using var store = new TimerConfigStore(_dir);
        store.Start(watch: false);
        var before = File.ReadAllText(store.FilePath);

        var errors = store.Save("{ \"timers\": [ { \"id\": \"x\", \"schedule\": { \"type\": \"list\" } } ] }");

        Assert.NotEmpty(errors);
        Assert.Equal(before, File.ReadAllText(store.FilePath));
        Assert.False(File.Exists(store.FilePath + ".bak"));
    }

    [Fact]
    public void Store_save_backs_up_writes_and_reloads()
    {
        using var store = new TimerConfigStore(_dir);
        store.Start(watch: false);
        var file = TimerConfigWriter.Parse(store.ReadText())!;
        file.Timers!.Single(t => t.Id == "water").Enabled = false;

        var errors = store.Save(TimerConfigWriter.Write(file));

        Assert.Empty(errors);
        Assert.Equal(TimerConfigLoader.DefaultConfigText, File.ReadAllText(store.FilePath + ".bak"));
        Assert.False(store.Current.Config.Timers.Single(t => t.Id == "water").Enabled);
        Assert.Equal(TimerConfigSource.File, store.Current.Source);
    }
}
