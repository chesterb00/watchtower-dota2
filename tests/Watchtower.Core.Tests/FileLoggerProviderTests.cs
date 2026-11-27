using Microsoft.Extensions.Logging;
using Watchtower.Core.Logging;

namespace Watchtower.Core.Tests;

public sealed class FileLoggerProviderTests : IDisposable
{
    private readonly TempDirectory _dir = new();

    public void Dispose() => _dir.Dispose();

    [Fact]
    public void Writes_lines_at_or_above_the_minimum_level()
    {
        string path;
        using (var provider = new FileLoggerProvider(_dir.Path, minimumLevel: LogLevel.Information))
        {
            var logger = provider.CreateLogger("Watchtower.Tests.Sample");
            logger.LogDebug("hidden debug line");
            logger.LogInformation("hello {Name}", "world");
            logger.LogError(new InvalidOperationException("boom"), "failure");
            path = provider.CurrentFilePath;
        }

        var text = File.ReadAllText(path);
        Assert.Contains("[INF] Sample: hello world", text, StringComparison.Ordinal);
        Assert.Contains("[ERR] Sample: failure", text, StringComparison.Ordinal);
        Assert.Contains("InvalidOperationException: boom", text, StringComparison.Ordinal);
        Assert.DoesNotContain("hidden debug line", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Minimum_level_can_change_at_runtime()
    {
        string path;
        using (var provider = new FileLoggerProvider(_dir.Path, minimumLevel: LogLevel.Warning))
        {
            var logger = provider.CreateLogger("Cat");
            logger.LogInformation("before");
            provider.MinimumLevel = LogLevel.Debug;
            logger.LogDebug("after");
            path = provider.CurrentFilePath;
        }

        var text = File.ReadAllText(path);
        Assert.DoesNotContain("before", text, StringComparison.Ordinal);
        Assert.Contains("after", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Expired_log_files_are_deleted_on_start_and_others_kept()
    {
        var old = _dir.File("watchtower-20200101.log");
        var recent = _dir.File("watchtower-20991231.log");
        var unrelated = _dir.File("notes.txt");
        File.WriteAllText(old, "old");
        File.WriteAllText(recent, "recent");
        File.WriteAllText(unrelated, "keep");
        File.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddDays(-30));

        using (new FileLoggerProvider(_dir.Path, retentionDays: 7))
        {
        }

        Assert.False(File.Exists(old));
        Assert.True(File.Exists(recent));
        Assert.True(File.Exists(unrelated));
    }
}
