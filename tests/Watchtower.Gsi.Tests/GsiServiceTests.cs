using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Watchtower.Gsi.Config;
using Watchtower.Gsi.State;
using Watchtower.Gsi.Steam;

namespace Watchtower.Gsi.Tests;

public sealed class GsiServiceTests : IDisposable
{
    private static readonly DateTimeOffset Start = new(2026, 11, 26, 20, 0, 0, TimeSpan.Zero);
    private readonly TempDirectory _dir = new();
    private readonly ManualTimeProvider _time = new(Start);
    private readonly int _port = Ports.Free();
    private bool _dotaWindowOpen;

    public void Dispose() => _dir.Dispose();

    [Fact]
    public async Task Start_installs_config_and_listens()
    {
        await using var service = CreateService(withDota: true);

        service.Start();
        var snapshot = service.GetSnapshot();

        Assert.Equal(GsiConfigState.UpToDate, snapshot.ConfigState);
        Assert.True(File.Exists(snapshot.ConfigPath));
        Assert.NotNull(snapshot.ListenerEndpoint);
        Assert.Null(snapshot.ListenerError);
        Assert.DoesNotContain(snapshot.Notices, n => n.Severity == NoticeSeverity.Error);
    }

    [Fact]
    public async Task Missing_dota_is_reported()
    {
        await using var service = CreateService(withDota: false);

        service.Start();

        Assert.Contains(service.GetSnapshot().Notices, n => n.Id == "dota-not-found");
    }

    [Fact]
    public async Task Fresh_install_while_dota_runs_asks_for_a_restart()
    {
        await using var service = CreateService(withDota: true);
        service.Start();
        _dotaWindowOpen = true;

        TickFiveTimes(service);

        Assert.Contains(service.GetSnapshot().Notices, n => n.Id == "restart-dota");
    }

    [Fact]
    public async Task Dota_open_with_config_but_no_data_suggests_the_launch_option_after_a_grace_period()
    {
        new GsiConfigInstaller(new DotaInstallation(DotaRoot())).Install(_port, Payloads.Token);
        await using var service = CreateService(withDota: true);
        service.Start();
        _dotaWindowOpen = true;

        TickFiveTimes(service);
        Assert.DoesNotContain(service.GetSnapshot().Notices, n => n.Id is "launch-option" or "restart-dota");

        _time.Advance(TimeSpan.FromSeconds(25));
        TickFiveTimes(service);
        Assert.Contains(service.GetSnapshot().Notices, n => n.Id == "launch-option");

        new GsiPayloadProcessor(Payloads.Token, service.Store).Process(Encoding.UTF8.GetBytes(Payloads.PlayerInGame));
        Assert.DoesNotContain(service.GetSnapshot().Notices, n => n.Id == "launch-option");
    }

    [Fact]
    public async Task Observations_record_what_valve_sends()
    {
        await using var service = CreateService(withDota: true);
        service.Start();
        var processor = new GsiPayloadProcessor(Payloads.Token, service.Store);

        processor.Process(Encoding.UTF8.GetBytes(Payloads.PlayerInGame));
        var o = service.GetSnapshot().Observations;

        Assert.True(o.SawDraftBlock);
        Assert.False(o.SawDraftContentDuringHeroSelection);
        Assert.Contains("roshan_killed", o.EventTypes);
        Assert.Contains(nameof(GameRulesState.GameInProgress), o.GameStates);
        Assert.Equal(GsiConnectionStatus.Connected, service.GetSnapshot().Connection);
    }

    [Fact]
    public async Task Remove_config_disables_auto_install_and_deletes_the_file()
    {
        await using var service = CreateService(withDota: true);
        service.Start();
        var path = service.GetSnapshot().ConfigPath!;

        Assert.True(service.RemoveConfig());

        Assert.False(File.Exists(path));
        var snapshot = service.GetSnapshot();
        Assert.False(snapshot.AutoInstallConfig);
        Assert.Contains(snapshot.Notices, n => n.Id == "config-removed");
        Assert.Equal(GsiInstallOutcome.Created, service.InstallConfig());
    }

    [Fact]
    public async Task An_outdated_config_is_reported_instead_of_blaming_the_launch_option()
    {
        new GsiConfigInstaller(new DotaInstallation(DotaRoot())).Install(_port, new string('e', 32)); // other token
        var options = new GsiServiceOptions(_port, Payloads.Token, DotaRoot(), _dir.Combine("recordings")) { AutoInstallConfig = false };
        await using var service = new GsiService(options, new SteamLocator(new NoRoots()), () => _dotaWindowOpen, NullLoggerFactory.Instance, _time);
        service.Start();
        _dotaWindowOpen = true;

        _time.Advance(TimeSpan.FromSeconds(60));
        TickFiveTimes(service);
        TickFiveTimes(service);

        var ids = service.GetSnapshot().Notices.Select(n => n.Id).ToList();
        Assert.Contains("config-removed", ids);
        Assert.DoesNotContain("launch-option", ids);
    }

    private static void TickFiveTimes(GsiService service)
    {
        for (var i = 0; i < 5; i++)
        {
            service.Tick();
        }
    }

    private string DotaRoot()
    {
        var root = _dir.Combine("dota 2 beta");
        Directory.CreateDirectory(Path.Combine(root, "game", "dota", "cfg"));
        return root;
    }

    private GsiService CreateService(bool withDota)
    {
        var root = withDota ? DotaRoot() : _dir.Combine("missing");
        var options = new GsiServiceOptions(_port, Payloads.Token, root, _dir.Combine("recordings"));
        return new GsiService(options, new SteamLocator(new NoRoots()), () => _dotaWindowOpen, NullLoggerFactory.Instance, _time);
    }

    private sealed class NoRoots : ISteamRootProvider
    {
        public IEnumerable<string> GetSteamRoots() => [];
    }
}
