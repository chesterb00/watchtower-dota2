using Watchtower.Draft.Vision.Matching;
using Watchtower.Draft.Vision.Simulation;

namespace Watchtower.Draft.Vision.Tests;

public sealed class DraftRecognizerTests
{
    private static readonly IReadOnlyList<(int Id, BgraImage Icon)> Portraits = SyntheticPortraits.Make();
    private static readonly PortraitMatcher Matcher = PortraitMatcher.FromIcons(Portraits);
    private DraftSide? _side = DraftSide.Radiant;
    private int? _ownHero;

    private DraftRecognizer Recognizer() => new(() => _side, () => _ownHero) { Matcher = Matcher };

    private static BgraImage Pick(int portrait, int seed, int offsetX = 0, double dim = 0) =>
        SyntheticSlots.Portrait(Portraits[portrait].Icon, new SlotRender { Width = 62, Height = 36, OffsetX = offsetX, Noise = 2, Dim = dim }, seed);

    private static BgraImage? At(DraftSlot slot, DraftSide side, int index, BgraImage image) => slot.Side == side && slot.Index == index ? image : null;

    [Fact]
    public void A_pick_locks_after_two_matching_scans_and_counts_for_the_right_team()
    {
        var recognizer = Recognizer();

        var first = recognizer.Process(Frames.Make(1, s => At(s, DraftSide.Radiant, 2, Pick(0, 1)) ?? At(s, DraftSide.Dire, 0, Pick(6, 1))));
        var second = recognizer.Process(Frames.Make(1, s => At(s, DraftSide.Radiant, 2, Pick(0, 2)) ?? At(s, DraftSide.Dire, 0, Pick(6, 2))));

        Assert.Equal(SlotStatus.Candidate, first.Slots[2].Status);
        Assert.Empty(first.Allies);
        Assert.Equal(SlotStatus.Locked, second.Slots[2].Status);
        Assert.Equal([Portraits[0].Id], second.Allies);
        Assert.Equal([Portraits[6].Id], second.Enemies);
        Assert.Equal(SlotStatus.Empty, second.Slots[0].Status);
    }

    [Fact]
    public void Playing_Dire_swaps_allies_and_enemies()
    {
        _side = DraftSide.Dire;
        var recognizer = Recognizer();

        recognizer.Process(Frames.Make(1, s => At(s, DraftSide.Radiant, 0, Pick(0, 1))));
        var result = recognizer.Process(Frames.Make(1, s => At(s, DraftSide.Radiant, 0, Pick(0, 2))));

        Assert.Empty(result.Allies);
        Assert.Equal([Portraits[0].Id], result.Enemies);
    }

    [Fact]
    public void Hovered_slots_never_lock()
    {
        var recognizer = Recognizer();
        DraftRecognition? result = null;

        for (var scan = 0; scan < 6; scan++)
        {
            result = recognizer.Process(Frames.Make(1, s => At(s, DraftSide.Radiant, 1, Pick(3, scan, dim: 0.55))));
        }

        Assert.Equal(SlotStatus.Hovered, result!.Slots[1].Status);
        Assert.Equal(Portraits[3].Id, result.Slots[1].HeroId);
        Assert.Empty(result.Allies);
    }

    [Fact]
    public void An_unchanged_slot_reuses_its_last_result()
    {
        var recognizer = Recognizer();
        var image = Pick(10, 1);

        var a = recognizer.Process(Frames.Make(1, s => At(s, DraftSide.Radiant, 0, image)));
        var b = recognizer.Process(Frames.Make(1, s => At(s, DraftSide.Radiant, 0, image)));

        Assert.Same(a.Slots[0].Match, b.Slots[0].Match);
        Assert.Equal(SlotStatus.Locked, b.Slots[0].Status); // the same stable picture on two scans
    }

    [Fact]
    public void Locked_picks_stay_when_the_slot_changes_afterwards()
    {
        var recognizer = Recognizer();
        recognizer.Process(Frames.Make(1, s => At(s, DraftSide.Radiant, 0, Pick(0, 1))));
        recognizer.Process(Frames.Make(1, s => At(s, DraftSide.Radiant, 0, Pick(0, 2))));

        var later = recognizer.Process(Frames.Make(1, s => At(s, DraftSide.Radiant, 0, Pick(11, 3))));

        Assert.Equal(SlotStatus.Locked, later.Slots[0].Status);
        Assert.Equal(Portraits[0].Id, later.Slots[0].HeroId);
    }

    [Fact]
    public void A_hero_is_locked_in_one_slot_only()
    {
        var recognizer = Recognizer();
        DraftRecognition? result = null;

        for (var scan = 0; scan < 3; scan++)
        {
            result = recognizer.Process(Frames.Make(1, s => At(s, DraftSide.Radiant, 0, Pick(0, scan)) ?? At(s, DraftSide.Dire, 4, Pick(0, scan + 10))));
        }

        Assert.Equal(1, result!.Slots.Count(s => s.Status == SlotStatus.Locked));
    }

    [Fact]
    public void A_new_draft_starts_from_scratch()
    {
        var recognizer = Recognizer();
        recognizer.Process(Frames.Make(1, s => At(s, DraftSide.Radiant, 0, Pick(0, 1))));
        recognizer.Process(Frames.Make(1, s => At(s, DraftSide.Radiant, 0, Pick(0, 2))));

        var next = recognizer.Process(Frames.Make(2, _ => null));

        Assert.Empty(next.Allies);
        Assert.Equal(1, next.Scan);
        Assert.All(next.Slots, s => Assert.Equal(SlotStatus.Empty, s.Status));
    }

    [Fact]
    public void The_players_own_hero_comes_from_GSI()
    {
        _ownHero = 99;
        var recognizer = Recognizer();

        var result = recognizer.Process(Frames.Make(1, _ => null));

        Assert.Equal([99], result.Allies);
    }

    [Fact]
    public void Without_a_known_team_nothing_is_assigned()
    {
        _side = null;
        var recognizer = Recognizer();
        recognizer.Process(Frames.Make(1, s => At(s, DraftSide.Radiant, 0, Pick(0, 1))));

        var result = recognizer.Process(Frames.Make(1, s => At(s, DraftSide.Radiant, 0, Pick(0, 2))));

        Assert.Empty(result.Allies);
        Assert.Empty(result.Enemies);
        Assert.Equal(SlotStatus.Locked, result.Slots[0].Status);
    }

    [Fact]
    public void Health_without_portraits_asks_for_the_meta_data()
    {
        var recognizer = new DraftRecognizer(() => DraftSide.Radiant, () => null);

        var result = recognizer.Process(Frames.Make(1, _ => null));

        Assert.Equal(RoiHealthState.NoPortraits, result.Health.State);
        Assert.Contains("meta data", result.Health.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Health_is_good_once_portraits_are_recognised_and_waits_before()
    {
        var recognizer = Recognizer();

        var empty = recognizer.Process(Frames.Make(1, _ => null));
        var picked = recognizer.Process(Frames.Make(1, s => At(s, DraftSide.Radiant, 0, Pick(0, 1))));

        Assert.Equal(RoiHealthState.Waiting, empty.Health.State);
        Assert.Equal(RoiHealthState.Good, picked.Health.State);
    }

    [Fact]
    public void Health_warns_when_portraits_sit_off_centre_in_their_boxes()
    {
        var recognizer = Recognizer();
        DraftRecognition? result = null;

        for (var scan = 0; scan < 4; scan++)
        {
            result = recognizer.Process(Frames.Make(1, s => s.Side == DraftSide.Radiant ? Pick(s.Index, (scan * 10) + s.Index, offsetX: 3) : null));
        }

        Assert.Equal(RoiHealthState.Shifted, result!.Health.State);
        Assert.True(result.Health.ShiftX > 1.5, $"shift {result.Health.ShiftX}");
        Assert.Contains("right", result.Health.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Health_warns_when_full_slots_never_look_like_heroes()
    {
        var recognizer = Recognizer();
        var random = new Random(4);
        DraftRecognition? result = null;

        for (var scan = 0; scan < 6; scan++)
        {
            result = recognizer.Process(Frames.Make(1, s =>
            {
                var noise = BgraImage.Filled(62, 36, 0, 0, 0);
                random.NextBytes(noise.Pixels);
                return noise; // e.g. boxes on the wrong part of the screen
            }));
        }

        Assert.Equal(RoiHealthState.NotRecognised, result!.Health.State);
        Assert.Empty(result.Allies);
        Assert.Empty(result.Enemies);
    }

    [Fact]
    public void New_portraits_are_used_from_the_next_scan()
    {
        var recognizer = new DraftRecognizer(() => DraftSide.Radiant, () => null);
        var image = Pick(0, 1);
        var before = recognizer.Process(Frames.Make(1, s => At(s, DraftSide.Radiant, 0, image)));

        recognizer.Matcher = Matcher;
        var after = recognizer.Process(Frames.Make(1, s => At(s, DraftSide.Radiant, 0, image)));

        Assert.Equal(SlotStatus.Unknown, before.Slots[0].Status);
        Assert.Equal(SlotStatus.Candidate, after.Slots[0].Status);
    }
}
