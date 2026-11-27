using System.Windows.Threading;
using Microsoft.Extensions.Logging;
using Watchtower.Timers;
using Watchtower.Timers.Config;

namespace Watchtower.App.Overlays;

/// <summary>
/// Steps the alert scheduler four times a second from the HUD's smoothed game clock (whether or not the HUD is
/// visible) and hands due alerts to the audio manager. Also keeps common spoken phrases pre-rendered.
/// </summary>
internal sealed class AlertController : IDisposable
{
    private readonly HudController _hud;
    private readonly TimerConfigStore _timers;
    private readonly IAlertSink _audio;
    private readonly ILogger _log;
    private readonly AlertScheduler _scheduler = new();
    private readonly DispatcherTimer _timer;
    private bool _prewarmed;

    public AlertController(HudController hud, TimerConfigStore timers, IAlertSink audio, ILogger log)
    {
        _hud = hud;
        _timers = timers;
        _audio = audio;
        _log = log;
        var dispatcher = Dispatcher.CurrentDispatcher;
        hud.MatchReset += (_, _) => _scheduler.Reset();

        // Speech is pre-rendered only once a match clock runs, so an idle Watchtower never loads the
        // Windows speech engine (keeps the tray footprint small).
        timers.Changed += (_, snapshot) => dispatcher.BeginInvoke(() =>
        {
            if (_prewarmed)
            {
                Prewarm(snapshot.Config);
            }
        });
        // Twice a second is plenty: alerts are announced seconds ahead (Issue 13: CPU).
        _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(500), DispatcherPriority.Background, (_, _) => Tick(), dispatcher);
        _timer.Start();
    }

    public void Dispose() => _timer.Stop();

    /// <summary>Every phrase the current config can produce for a single timer, so first alerts have no delay.</summary>
    internal static IEnumerable<string> PhrasesFor(TimerConfig config)
    {
        foreach (var timer in config.Timers.Where(t => t.Enabled && t.Audio.Enabled && t.Audio.Sound is null))
        {
            foreach (var lead in timer.Audio.Leads)
            {
                yield return CueComposer.Sentence([new AlertEvent(timer.Id, timer.Label, AlertKind.BeforeSpawn, lead, 0, 0, timer.Audio)]);
            }

            if (timer.AlertAtMaxRespawn)
            {
                yield return CueComposer.Sentence([new AlertEvent(timer.Id, timer.Label, AlertKind.RoshanGuaranteed, 0, 0, 0, timer.Audio)]);
            }
        }
    }

    internal void Tick()
    {
        if (!_hud.TryGetAlertContext(out var context, out var paused))
        {
            _scheduler.Pause();
            return;
        }

        if (!_prewarmed)
        {
            _prewarmed = true;
            Prewarm(_timers.Current.Config); // the pre-game clock leaves ample time before the first alert
        }

        var due = _scheduler.Step(_timers.Current.Config, context, paused);
        if (due.Count == 0)
        {
            return;
        }

        _log.LogInformation(
            "Alerts due at {Clock}: {Alerts}",
            GameTime.FormatClock(context.Clock),
            string.Join(", ", due.Select(a => $"{a.TimerId}{(a.Kind == AlertKind.RoshanGuaranteed ? " up" : $" -{a.LeadSeconds}s")}")));
        _audio.Enqueue(due);
    }

    private void Prewarm(TimerConfig config) => _audio.Prewarm(PhrasesFor(config).Distinct());
}
