using Watchtower.Core.Configuration;
using Watchtower.Core.Logging;

namespace Watchtower.Core.Tests;

public sealed class AppPathsTests : IDisposable
{
    private readonly TempDirectory _dir = new();

    public void Dispose() => _dir.Dispose();

    [Fact]
    public void Installed_mode_uses_roaming_for_config_and_local_for_cache_and_logs()
    {
        var paths = AppPaths.Resolve(_dir.Path, roamingRoot: @"C:\Roaming", localRoot: @"C:\Local");

        Assert.False(paths.IsPortable);
        Assert.Equal(@"C:\Roaming\Watchtower", paths.ConfigDirectory);
        Assert.Equal(@"C:\Local\Watchtower\cache", paths.CacheDirectory);
        Assert.Equal(@"C:\Local\Watchtower\logs", paths.LogDirectory);
        Assert.Equal(@"C:\Roaming\Watchtower\settings.json", paths.SettingsFile);
    }

    [Fact]
    public void Portable_marker_keeps_everything_next_to_the_executable()
    {
        File.WriteAllText(_dir.File(AppPaths.PortableMarkerFileName), string.Empty);

        var paths = AppPaths.Resolve(_dir.Path, roamingRoot: @"C:\Roaming", localRoot: @"C:\Local");

        Assert.True(paths.IsPortable);
        Assert.StartsWith(Path.Combine(_dir.Path, "data"), paths.ConfigDirectory, StringComparison.OrdinalIgnoreCase);
        Assert.StartsWith(Path.Combine(_dir.Path, "data"), paths.LogDirectory, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(@"C:\Users\alice\AppData\Roaming\Watchtower", @"%USERPROFILE%\AppData\Roaming\Watchtower")]
    [InlineData(@"c:\users\ALICE\x", @"%USERPROFILE%\x")]
    [InlineData(@"C:\Users\alice2\x", @"C:\Users\alice2\x")]
    [InlineData(@"D:\Games\Watchtower", @"D:\Games\Watchtower")]
    public void Paths_in_logs_hide_the_user_name(string input, string expected) =>
        Assert.Equal(expected, PathRedactor.Redact(input, @"C:\Users\alice"));
}
