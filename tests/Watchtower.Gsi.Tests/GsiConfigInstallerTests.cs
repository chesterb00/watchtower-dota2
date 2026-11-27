using Watchtower.Gsi.Config;
using Watchtower.Gsi.Steam;

namespace Watchtower.Gsi.Tests;

public sealed class GsiConfigInstallerTests : IDisposable
{
    private readonly TempDirectory _dir = new();
    private readonly DotaInstallation _install;

    public GsiConfigInstallerTests()
    {
        _install = new DotaInstallation(_dir.Path);
        Directory.CreateDirectory(_install.CfgDirectory);
    }

    public void Dispose() => _dir.Dispose();

    [Fact]
    public void Rendered_config_points_at_loopback_with_minimal_data_blocks_and_token()
    {
        var text = GsiConfigInstaller.Render(47570, Payloads.Token);

        Assert.Contains("\"uri\"           \"http://127.0.0.1:47570/\"", text, StringComparison.Ordinal);
        Assert.Contains($"\"token\"         \"{Payloads.Token}\"", text, StringComparison.Ordinal);
        Assert.Contains("\"heartbeat\"     \"5.0\"", text, StringComparison.Ordinal);
        foreach (var block in new[] { "provider", "map", "player", "hero", "draft", "events" })
        {
            Assert.Contains($"\"{block}\"", text, StringComparison.Ordinal);
        }

        foreach (var unwanted in new[] { "abilities", "items", "wearables", "buildings", "minimap", "couriers" })
        {
            Assert.DoesNotContain(unwanted, text, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData(80, Payloads.Token)]
    [InlineData(47570, "not-hex\"injection")]
    [InlineData(47570, "abc")]
    public void Render_rejects_values_that_could_corrupt_the_file(int port, string token) =>
        Assert.ThrowsAny<ArgumentException>(() => GsiConfigInstaller.Render(port, token));

    [Fact]
    public void Install_creates_then_reports_unchanged_then_updates_on_port_change()
    {
        var installer = new GsiConfigInstaller(_install);

        Assert.Equal(GsiConfigState.Missing, installer.Inspect(47570, Payloads.Token));
        Assert.Equal(GsiInstallOutcome.Created, installer.Install(47570, Payloads.Token));
        Assert.Equal(GsiInstallOutcome.Unchanged, installer.Install(47570, Payloads.Token));
        Assert.Equal(GsiConfigState.Outdated, installer.Inspect(47571, Payloads.Token));
        Assert.Equal(GsiInstallOutcome.Updated, installer.Install(47571, Payloads.Token));
        Assert.Equal(GsiConfigState.UpToDate, installer.Inspect(47571, Payloads.Token));
    }

    [Fact]
    public void Only_one_file_is_written_inside_the_dota_folder_at_the_fixed_path()
    {
        var before = Directory.EnumerateFiles(_dir.Path, "*", SearchOption.AllDirectories).ToHashSet();
        var installer = new GsiConfigInstaller(_install);

        installer.Install(47570, Payloads.Token);

        var added = Directory.EnumerateFiles(_dir.Path, "*", SearchOption.AllDirectories).Except(before).ToList();
        var file = Assert.Single(added);
        Assert.Equal(Path.Combine(_install.CfgDirectory, "gamestate_integration", "gamestate_integration_watchtower.cfg"), file);
    }

    [Fact]
    public void Remove_deletes_only_watchtowers_file()
    {
        var installer = new GsiConfigInstaller(_install);
        installer.Install(47570, Payloads.Token);
        var other = _dir.WriteFile(@"game\dota\cfg\gamestate_integration\gamestate_integration_other.cfg", "keep");

        Assert.True(installer.Remove());
        Assert.False(File.Exists(installer.TargetPath));
        Assert.True(File.Exists(other));
        Assert.False(installer.Remove());
    }

    [Fact]
    public void Install_refuses_a_folder_that_is_not_a_dota_install()
    {
        var installer = new GsiConfigInstaller(new DotaInstallation(_dir.Combine("not-dota")));

        Assert.Throws<DirectoryNotFoundException>(() => installer.Install(47570, Payloads.Token));
    }
}
