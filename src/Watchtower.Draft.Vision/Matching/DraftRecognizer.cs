using System.Diagnostics;

namespace Watchtower.Draft.Vision.Matching;

public enum SlotStatus
{
    Empty,
    Unknown,

    /// <summary>A dimmed / greyed hero: a hover or preview, never counted as a pick.</summary>
    Hovered,

    /// <summary>Matched once; needs another scan to lock.</summary>
    Candidate,

    /// <summary>A confirmed pick. Stays for the rest of the draft.</summary>
    Locked,
}

public sealed record SlotState(DraftSlot Slot, SlotStatus Status, int? HeroId, MatchResult? Match);

public enum RoiHealthState
{
    /// <summary>No hero portraits to compare with (meta data not downloaded).</summary>
    NoPortraits,

    /// <summary>Nothing to judge yet (empty slots).</summary>
    Waiting,

    Good,

    /// <summary>Portraits are found, but consistently off-centre in their boxes.</summary>
    Shifted,

    /// <summary>The slots are not empty, but nothing looks like a hero: the boxes are probably in the wrong place.</summary>
    NotRecognised,
}

/// <summary>How well the slot boxes sit on the portraits. Shifts are in 1080p reference pixels (+ = right / down).</summary>
public sealed record RoiHealth(RoiHealthState State, string Message, double ShiftX = 0, double ShiftY = 0);

/// <summary>The draft as recognised from the top bar.</summary>
public sealed record DraftRecognition(
    int Session,
    int Scan,
    DraftSide? OurSide,
    IReadOnlyList<SlotState> Slots,
    IReadOnlyList<int> Allies,
    IReadOnlyList<int> Enemies,
    RoiHealth Health,
    TimeSpan MatchTime);

public sealed record RecognizerOptions
{
    /// <summary>Consecutive matching scans before a pick is locked.</summary>
    public int ScansToLock { get; init; } = 2;

    /// <summary>A slot whose hash moved at most this many bits is unchanged (its last result is reused).</summary>
    public int UnchangedHashDistance { get; init; } = 3;

    /// <summary>Matches needed before the box offset is judged.</summary>
    public int HealthMinSamples { get; init; } = 3;

    /// <summary>Average offset (working pixels) that counts as shifted.</summary>
    public double ShiftWarning { get; init; } = 1.2;

    /// <summary>Scans with non-empty slots but no recognisable hero before warning.</summary>
    public int NotRecognisedAfterScans { get; init; } = 5;
}

/// <summary>
/// Turns scans into a draft: each slot is matched (reusing the last result while its hash is unchanged),
/// a hero is locked after <see cref="RecognizerOptions.ScansToLock"/> consecutive matches, and locked
/// picks stay for the rest of the draft. A hero can be locked in one slot only. The player's own hero
/// comes from GSI. Also judges whether the slot boxes sit on the portraits (<see cref="RoiHealth"/>).
/// Thread-safe; normally called on the capture thread.
/// </summary>
public sealed class DraftRecognizer(Func<DraftSide?> ourSide, Func<int?> ownHeroId, RecognizerOptions? options = null)
{
    private readonly RecognizerOptions _options = options ?? new RecognizerOptions();
    private readonly Lock _gate = new();
    private readonly Tracker[] _trackers = Enumerable.Range(0, 10).Select(_ => new Tracker()).ToArray();
    private readonly List<(int X, int Y)> _offsets = [];
    private PortraitMatcher? _matcher;
    private DraftRecognition? _current;
    private int _session = -1;
    private int _scan;
    private int _unrecognisedScans;
    private bool _anyRecognised;

    public event EventHandler<DraftRecognition>? Updated;

    /// <summary>The portrait templates; replaced when the meta data is updated. Null until loaded.</summary>
    public PortraitMatcher? Matcher
    {
        get
        {
            lock (_gate)
            {
                return _matcher;
            }
        }

        set
        {
            lock (_gate)
            {
                _matcher = value;
                foreach (var tracker in _trackers)
                {
                    tracker.LastHash = null; // re-match with the new templates
                }
            }
        }
    }

    public DraftRecognition? Current
    {
        get
        {
            lock (_gate)
            {
                return _current;
            }
        }
    }

    public DraftRecognition Process(DraftFrame frame)
    {
        DraftRecognition result;
        lock (_gate)
        {
            if (frame.Session != _session)
            {
                Reset(frame.Session);
            }

            _scan++;
            var watch = Stopwatch.StartNew();
            var states = new List<SlotState>(10);
            var nonEmpty = 0;
            var recognisedNow = false;
            foreach (var capture in frame.Slots)
            {
                var index = DraftSlot.All.ToList().IndexOf(capture.Slot);
                var state = Track(_trackers[index], capture);
                states.Add(state);
                if (state.Status != SlotStatus.Empty)
                {
                    nonEmpty++;
                }

                if (state.Status is SlotStatus.Locked or SlotStatus.Candidate or SlotStatus.Hovered)
                {
                    recognisedNow = true;
                }
            }

            watch.Stop();
            _anyRecognised |= recognisedNow;
            _unrecognisedScans = nonEmpty >= 3 && !recognisedNow ? _unrecognisedScans + 1 : 0;

            var side = ourSide();
            var locked = states.Where(s => s.Status == SlotStatus.Locked && s.HeroId is not null).ToList();
            var allies = side is null ? [] : locked.Where(s => s.Slot.Side == side).Select(s => s.HeroId!.Value).ToList();
            var enemies = side is null ? [] : locked.Where(s => s.Slot.Side != side).Select(s => s.HeroId!.Value).ToList();
            if (side is not null && ownHeroId() is { } own && own > 0 && !allies.Contains(own) && !enemies.Contains(own))
            {
                allies.Insert(0, own);
            }

            result = new DraftRecognition(frame.Session, _scan, side, states, allies, enemies, Health(frame), watch.Elapsed);
            _current = result;
        }

        Updated?.Invoke(this, result);
        return result;
    }

    private void Reset(int session)
    {
        _session = session;
        _scan = 0;
        _unrecognisedScans = 0;
        _anyRecognised = false;
        _offsets.Clear();
        foreach (var tracker in _trackers)
        {
            tracker.Clear();
        }
    }

    private SlotState Track(Tracker tracker, SlotCapture capture)
    {
        if (tracker.Locked is { } locked)
        {
            return new SlotState(capture.Slot, SlotStatus.Locked, locked, tracker.LastResult);
        }

        if (_matcher is null)
        {
            return new SlotState(capture.Slot, SlotStatus.Unknown, null, null);
        }

        var unchanged = tracker.LastHash is { } hash && tracker.LastResult is not null
            && BgraImage.HashDistance(hash, capture.Hash) <= _options.UnchangedHashDistance;
        var match = unchanged ? tracker.LastResult! : _matcher.Match(capture.Image);
        tracker.LastHash = capture.Hash;
        tracker.LastResult = match;
        if (!unchanged && match.Verdict is SlotVerdict.Match or SlotVerdict.Hovered)
        {
            _offsets.Add((match.OffsetX, match.OffsetY));
            if (_offsets.Count > 30)
            {
                _offsets.RemoveAt(0);
            }
        }

        if (match.Verdict != SlotVerdict.Match || match.HeroId is not { } hero)
        {
            tracker.Candidate = null;
            tracker.Consecutive = 0;
            return new SlotState(capture.Slot, match.Verdict switch
            {
                SlotVerdict.Empty => SlotStatus.Empty,
                SlotVerdict.Hovered => SlotStatus.Hovered,
                _ => SlotStatus.Unknown,
            }, match.Verdict == SlotVerdict.Hovered ? match.HeroId : null, match);
        }

        tracker.Consecutive = tracker.Candidate == hero ? tracker.Consecutive + 1 : 1;
        tracker.Candidate = hero;
        var takenElsewhere = _trackers.Any(t => t != tracker && t.Locked == hero);
        if (tracker.Consecutive >= _options.ScansToLock && !takenElsewhere)
        {
            tracker.Locked = hero;
            return new SlotState(capture.Slot, SlotStatus.Locked, hero, match);
        }

        return new SlotState(capture.Slot, SlotStatus.Candidate, hero, match);
    }

    private RoiHealth Health(DraftFrame frame)
    {
        if (_matcher is null || _matcher.TemplateCount == 0)
        {
            return new RoiHealth(RoiHealthState.NoPortraits, "Hero portraits are not downloaded yet: update the meta data (tray).");
        }

        if (_offsets.Count >= _options.HealthMinSamples)
        {
            var dx = _offsets.Average(o => o.X);
            var dy = _offsets.Average(o => o.Y);
            if (Math.Abs(dx) >= _options.ShiftWarning || Math.Abs(dy) >= _options.ShiftWarning)
            {
                var shiftX = dx * frame.Layout.SlotWidth / _matcher.Options.WorkWidth;
                var shiftY = dy * frame.Layout.SlotHeight / _matcher.Options.WorkHeight;
                return new RoiHealth(RoiHealthState.Shifted, $"The slot boxes look off by about {Describe(shiftX, shiftY)}: recalibrate (tray → Calibrate draft slots).", shiftX, shiftY);
            }
        }

        if (_anyRecognised)
        {
            return new RoiHealth(RoiHealthState.Good, "Portraits are recognised.");
        }

        return _unrecognisedScans >= _options.NotRecognisedAfterScans
            ? new RoiHealth(RoiHealthState.NotRecognised, "The slots are not empty, but no hero is recognised: check the calibration (tray → Calibrate draft slots).")
            : new RoiHealth(RoiHealthState.Waiting, "Waiting for picks.");
    }

    private static string Describe(double x, double y)
    {
        var parts = new List<string>();
        if (Math.Abs(x) >= 0.5)
        {
            parts.Add($"{Math.Abs(x):0.#} px {(x > 0 ? "right" : "left")}");
        }

        if (Math.Abs(y) >= 0.5)
        {
            parts.Add($"{Math.Abs(y):0.#} px {(y > 0 ? "down" : "up")}");
        }

        return parts.Count == 0 ? "a little" : string.Join(" and ", parts) + " (portraits sit that way inside the boxes)";
    }

    private sealed class Tracker
    {
        public ulong? LastHash { get; set; }

        public MatchResult? LastResult { get; set; }

        public int? Candidate { get; set; }

        public int Consecutive { get; set; }

        public int? Locked { get; set; }

        public void Clear()
        {
            LastHash = null;
            LastResult = null;
            Candidate = null;
            Consecutive = 0;
            Locked = null;
        }
    }
}
