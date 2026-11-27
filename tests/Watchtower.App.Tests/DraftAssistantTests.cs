using System.Diagnostics;
using Watchtower.App.Draft;
using Watchtower.Core.Configuration;
using Watchtower.Draft.Vision;
using Watchtower.Draft.Vision.Matching;

namespace Watchtower.App.Tests;

public sealed class DraftAssistantTests : IDisposable
{
    private readonly DraftTestWorld _world = new();

    public void Dispose() => _world.Dispose();

    private static DraftRecognition Recognition(int[] allies, int[] enemies, int session = 1) => new(
        session,
        1,
        DraftSide.Radiant,
        [],
        allies,
        enemies,
        new RoiHealth(RoiHealthState.Good, "ok"),
        TimeSpan.Zero);

    private DraftView ReadyView(DraftAssistant assistant, int[] allies, int[] enemies)
    {
        assistant.Preview(); // loads the model synchronously
        return assistant.Build(allies, enemies, null);
    }

    [Fact]
    public void Blind_view_lists_every_position_with_three_suggestions()
    {
        var view = ReadyView(_world.Assistant(), [], []);

        Assert.True(view.IsBlind);
        Assert.Equal([1, 2, 3, 4, 5], view.Positions.Select(p => p.Position));
        Assert.All(view.Positions, p => Assert.Equal(3, p.Rows.Count));
        Assert.All(view.Positions.SelectMany(p => p.Rows), r => Assert.StartsWith("Safe blind pick", r.Badge.Replace("Meta pick", "Safe blind pick", StringComparison.Ordinal), StringComparison.Ordinal));
        Assert.Contains("All brackets · STRATZ · patch 7.42", view.Title, StringComparison.Ordinal);
        Assert.All(view.Positions.SelectMany(p => p.Rows), r => Assert.NotNull(r.IconPath));
    }

    [Fact]
    public void Picked_heroes_are_shown_and_never_suggested()
    {
        var view = ReadyView(_world.Assistant(), [1, 12], [7, 23]);

        Assert.Equal([1, 12], view.Allies.Select(c => c.Id));
        Assert.Equal([7, 23], view.Enemies.Select(c => c.Id));
        Assert.Equal(1, view.Allies[0].Position);
        Assert.Equal(2, view.Allies[1].Position);
        Assert.DoesNotContain(view.Positions.SelectMany(p => p.Rows), r => r.HeroId is 1 or 12 or 7 or 23);
        Assert.Equal("Hero 1", view.Positions[0].TakenBy);
        Assert.Empty(view.Positions[0].Rows);
    }

    [Fact]
    public void A_hard_counter_tops_its_position_with_a_green_badge()
    {
        var view = ReadyView(_world.Assistant(), [], [7]);

        var position2 = view.Positions.Single(p => p.Position == 2).Rows;
        Assert.Equal(2, position2[0].HeroId);
        Assert.Equal(BadgeTone.Good, position2[0].Tone);
        Assert.Contains("vs Hero 7", position2[0].Badge, StringComparison.Ordinal);
    }

    [Fact]
    public void Compact_view_shows_open_positions_and_pins_narrow_it_further()
    {
        _world.Settings.Draft.CompactView = true;
        var assistant = _world.Assistant();

        var compact = ReadyView(assistant, [1], []);
        _world.Settings.Draft.PinnedPositions = [2, 4];
        var pinned = assistant.Build([1], [], null);
        _world.Settings.Draft.PinnedPositions = [1];
        var pinnedTaken = assistant.Build([1], [], null);

        Assert.Equal([2, 3, 4, 5], compact.Positions.Select(p => p.Position));
        Assert.Equal([2, 4], pinned.Positions.Select(p => p.Position));
        Assert.True(pinned.Positions.All(p => p.Pinned));
        Assert.Equal([2, 3, 4, 5], pinnedTaken.Positions.Select(p => p.Position)); // the pinned one is taken: show all open
    }

    [Fact]
    public void A_favorite_outside_the_top_rows_still_gets_a_row()
    {
        // Hero 56 plays position 1 but has a low win rate: not in the top 3.
        _world.Settings.Draft.FavoritesByPosition["1"] = ["hero56"];
        _world.Settings.Draft.FavoriteMode = FavoriteModes.Highlight;

        var rows = ReadyView(_world.Assistant(), [], []).Positions[0].Rows;

        Assert.Equal(4, rows.Count);
        Assert.True(rows[^1].IsExtraFavorite);
        Assert.True(rows[^1].IsFavorite);
        Assert.Equal(56, rows[^1].HeroId);
    }

    [Fact]
    public void Prioritized_favorites_get_a_bonus_highlighted_ones_do_not()
    {
        _world.Settings.Draft.FavoritesByPosition["1"] = ["hero51"];
        var assistant = _world.Assistant();

        _world.Settings.Draft.FavoriteMode = FavoriteModes.Prioritize;
        var prioritized = ReadyView(assistant, [], []).Positions[0].Rows;
        _world.Settings.Draft.FavoriteMode = FavoriteModes.Highlight;
        var highlighted = assistant.Build([], [], null).Positions[0].Rows;

        Assert.Contains(prioritized.Take(3), r => r.HeroId == 51 && r.IsFavorite);
        Assert.Equal(51, highlighted.Single(r => r.IsFavorite).HeroId);
    }

    [Fact]
    public void More_suggestions_per_position_when_asked()
    {
        _world.Settings.Draft.SuggestionsPerPosition = 5;

        var view = ReadyView(_world.Assistant(), [], []);

        Assert.All(view.Positions, p => Assert.Equal(5, p.Rows.Count));
    }

    [Fact]
    public async Task Recognitions_load_the_model_in_the_background_and_publish_once_per_change()
    {
        var assistant = _world.Assistant();
        var views = new List<DraftView>();
        assistant.Updated += (_, v) =>
        {
            lock (views)
            {
                views.Add(v);
            }
        };

        assistant.OnRecognition(Recognition([], []));
        var watch = Stopwatch.StartNew();
        while (!assistant.IsReady || views.Count < 2)
        {
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), "model not ready in time");
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }

        var count = views.Count;
        assistant.OnRecognition(Recognition([], []));
        assistant.OnRecognition(Recognition([1], []));

        Assert.Equal(count + 1, views.Count);
        Assert.Equal([1], views[^1].Allies.Select(a => a.Id));
        Assert.Contains("Loading", views[0].Notice, StringComparison.Ordinal);
    }

    [Fact]
    public void Without_data_the_panel_says_so()
    {
        _world.Settings.Draft.Bracket = "DivineImmortal"; // not downloaded in this world

        var view = _world.Assistant().Preview();

        Assert.Empty(view.Positions);
        Assert.Contains("No hero statistics", view.Notice, StringComparison.Ordinal);
    }
}
