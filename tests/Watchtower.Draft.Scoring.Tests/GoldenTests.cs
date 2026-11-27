using System.Diagnostics;
using System.Globalization;
using System.Text;
using Watchtower.Draft.Data;

namespace Watchtower.Draft.Scoring.Tests;

public sealed class BadgeTests
{
    private static string Name(int id) => id switch
    {
        1 => "Axe",
        2 => "Huskar",
        3 => "Lina",
        4 => "Lion",
        _ => $"Hero {id}",
    };

    private static HeroEffect Points(int id, double points) => new(id, LogOdds.Logit(0.5 + (points / 100)));

    [Fact]
    public void Counter_badges_name_up_to_two_enemies_with_the_summed_advantage()
    {
        Assert.Equal("+3.4% vs Axe, Huskar", Badges.For(Name, [Points(1, 2.0), Points(2, 1.4)], [], 0.52, false, false, 0.5));
        Assert.Equal("+5.0% vs Axe, Huskar +1", Badges.For(Name, [Points(1, 2.5), Points(2, 2.5), Points(3, 1.0)], [], 0.52, false, false, 0.5));
        Assert.Equal("+2.0% vs Axe", Badges.For(Name, [Points(1, 2.0), Points(2, 0.3), Points(3, -1)], [], 0.52, false, false, 0.5));
    }

    [Fact]
    public void Without_a_counter_the_badge_falls_back_to_synergy_a_warning_or_even()
    {
        Assert.Equal("+1.2% with Lion", Badges.For(Name, [Points(1, 0.1)], [Points(4, 1.2)], 0.5, false, false, 0.5));
        Assert.Equal("51.0% WR · −2.0% vs Huskar", Badges.For(Name, [Points(1, 0.2), Points(2, -2.0)], [], 0.51, false, false, 0.5));
        Assert.Equal("Even matchups · 50.0% WR", Badges.For(Name, [Points(1, 0.2), Points(2, -0.2)], [], 0.5, false, false, 0.5));
    }

    [Fact]
    public void Blind_badges_say_safe_or_meta_with_the_win_rate()
    {
        Assert.Equal("Safe blind pick · 53.2% WR", Badges.For(Name, [], [], 0.532, true, true, 0.5));
        Assert.Equal("Meta pick · 55.0% WR", Badges.For(Name, [], [], 0.55, true, false, 0.5));
        Assert.Equal("Safe blind pick · 53.2% WR · +1.2% with Lion", Badges.For(Name, [], [Points(4, 1.2)], 0.532, true, true, 0.5));
    }

    [Fact]
    public void Numbers_do_not_depend_on_the_Windows_number_format()
    {
        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("ro-RO");
            Assert.Equal("+3.4%", Badges.Signed(3.44));
            Assert.Equal("−0.1%", Badges.Signed(-0.06));
            Assert.Equal("53.2%", Badges.Percent(0.5324));
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }
}

public sealed class PropertyTests
{
    [Fact]
    public void Picked_and_banned_heroes_are_never_suggested()
    {
        var (dataset, catalog) = TestMeta.World();
        var scorer = new DraftScorer(ScoringModel.Build(dataset, catalog));
        var ids = dataset.Heroes.Select(h => h.HeroId).ToArray();
        var random = new Random(3);

        for (var run = 0; run < 500; run++)
        {
            var shuffled = ids.OrderBy(_ => random.Next()).ToArray();
            var a = random.Next(0, 6);
            var e = random.Next(0, 6);
            var b = random.Next(0, 16);
            var draft = new DraftState { Allies = shuffled[..a], Enemies = shuffled[a..(a + e)], Bans = shuffled[(a + e)..(a + e + b)] };
            var taken = shuffled[..(a + e + b)].ToHashSet();

            var result = scorer.Score(draft);

            Assert.Equal(5, result.Positions.Count);
            Assert.Equal(e == 0, result.IsBlind);
            foreach (var position in result.Positions)
            {
                Assert.InRange(position.Suggestions.Count, 1, 5);
                Assert.DoesNotContain(position.Suggestions, s => taken.Contains(s.HeroId));
                Assert.Equal(position.Suggestions.Select(s => s.Score).OrderDescending(), position.Suggestions.Select(s => s.Score));
                Assert.All(position.Suggestions, s => Assert.True(s.Badge.Length is > 0 and <= 60, s.Badge));
                Assert.All(position.Suggestions, s => Assert.True(scorer.Model.PositionShare(s.HeroId, s.Position) >= 0.10));
            }

            Assert.Equal(a, result.AllyPositions.Count);
            Assert.Equal(a, result.AllyPositions.Values.Distinct().Count());
        }
    }

    [Fact]
    public void Blind_mode_works_with_nothing_revealed()
    {
        var (dataset, catalog) = TestMeta.World();
        var result = new DraftScorer(ScoringModel.Build(dataset, catalog)).Score(DraftState.Empty);

        Assert.True(result.IsBlind);
        Assert.All(result.Positions, p => Assert.Equal(5, p.Suggestions.Count));
        Assert.All(result.Positions.SelectMany(p => p.Suggestions), s => Assert.Matches("^(Safe blind pick|Meta pick) · \\d+\\.\\d% WR", s.Badge));
        Assert.Contains(result.Positions.SelectMany(p => p.Suggestions), s => s.Badge.StartsWith("Safe", StringComparison.Ordinal));
        Assert.All(result.Positions.SelectMany(p => p.Suggestions), s => Assert.True(s.Parts.BlindRisk > 0));
    }

    [Fact]
    public void Scoring_is_deterministic()
    {
        var (dataset, catalog) = TestMeta.World();
        var draft = new DraftState { Allies = [dataset.Heroes[3].HeroId], Enemies = [dataset.Heroes[9].HeroId, dataset.Heroes[40].HeroId] };

        var first = Golden.Render(new DraftScorer(ScoringModel.Build(dataset, catalog)).Score(draft));
        var second = Golden.Render(new DraftScorer(ScoringModel.Build(dataset, catalog)).Score(draft));

        Assert.Equal(first, second);
    }
}

public sealed class PerformanceTests
{
    [Fact]
    public void All_five_positions_score_in_under_5_ms()
    {
        var (dataset, catalog) = TestMeta.World(heroes: 127);
        var build = Stopwatch.StartNew();
        var scorer = new DraftScorer(ScoringModel.Build(dataset, catalog));
        build.Stop();
        var ids = dataset.Heroes.Select(h => h.HeroId).ToArray();
        var drafts = Enumerable.Range(0, 200).Select(i => new DraftState
        {
            Allies = ids.Skip(i % 50).Take(i % 5).ToArray(),
            Enemies = ids.Skip(60 + (i % 40)).Take(i % 6).ToArray(),
            Bans = ids.Skip(110).Take(i % 14).ToArray(),
        }).ToList();
        foreach (var draft in drafts.Take(20))
        {
            scorer.Score(draft); // warm up (JIT)
        }

        var times = new List<double>();
        foreach (var draft in drafts)
        {
            var watch = Stopwatch.StartNew();
            scorer.Score(draft);
            times.Add(watch.Elapsed.TotalMilliseconds);
        }

        times.Sort();
        var p95 = times[(int)(times.Count * 0.95)];
        Assert.True(p95 < 5, $"95th percentile {p95:0.000} ms (median {times[times.Count / 2]:0.000} ms)");
        Assert.True(build.Elapsed < TimeSpan.FromMilliseconds(500), $"model build took {build.Elapsed.TotalMilliseconds:0} ms");
    }
}

/// <summary>
/// Golden snapshots: the full ranked output for fixed drafts on a fixed synthetic world, compared with
/// files in Golden/. Any change to the scoring shows up as a diff. To accept an intended change, run the
/// tests with WATCHTOWER_UPDATE_GOLDEN=1 and review the rewritten files.
/// </summary>
public sealed class GoldenSnapshotTests
{
    public static TheoryData<string> Scenarios => ["blind", "early", "mid-draft", "last-pick", "opendota"];

    [Theory]
    [MemberData(nameof(Scenarios))]
    public void Output_matches_the_golden_file(string scenario)
    {
        var source = scenario == "opendota" ? MetaSources.OpenDota : MetaSources.Stratz;
        var (dataset, catalog) = TestMeta.World(seed: 11, source: source);
        var ids = dataset.Heroes.Select(h => h.HeroId).ToArray();
        var draft = scenario switch
        {
            "blind" => DraftState.Empty,
            "early" => new DraftState { Allies = [ids[0]], Bans = [ids[100], ids[101]] },
            "mid-draft" => new DraftState { Allies = [ids[0], ids[5]], Enemies = [ids[10], ids[20]], Bans = [ids[100]] },
            "last-pick" => new DraftState { Allies = [ids[0], ids[5], ids[7], ids[30]], Enemies = [ids[10], ids[20], ids[40], ids[50], ids[60]] },
            _ => new DraftState { Allies = [ids[0]], Enemies = [ids[10], ids[20]] },
        };
        var actual = Golden.Render(new DraftScorer(ScoringModel.Build(dataset, catalog)).Score(draft));

        Golden.Check($"{scenario}.txt", actual);
    }
}

internal static class Golden
{
    public static string Render(DraftSuggestions result)
    {
        var text = new StringBuilder();
        text.AppendLine(CultureInfo.InvariantCulture, $"blind={result.IsBlind} allies={string.Join(",", result.AllyPositions.Select(kv => $"{kv.Key}@{kv.Value}"))}");
        foreach (var position in result.Positions)
        {
            text.AppendLine(CultureInfo.InvariantCulture, $"pos {position.Position} {(position.AllyHeroId is { } ally ? $"taken by {ally}" : "open")}");
            foreach (var s in position.Suggestions)
            {
                var p = s.Parts;
                text.AppendLine(CultureInfo.InvariantCulture,
                    $"  {s.HeroName} {s.Score:+0.0000;-0.0000} meta {p.Meta:+0.0000;-0.0000} counter {p.Counter:+0.0000;-0.0000} syn {p.Synergy:+0.0000;-0.0000} risk {p.BlindRisk:0.0000}{(s.LowConfidence ? " low" : string.Empty)} | {s.Badge}");
            }
        }

        return text.ToString().ReplaceLineEndings("\n");
    }

    public static void Check(string file, string actual)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Golden", file);
        var source = Path.Combine(RepoRoot(), "tests", "Watchtower.Draft.Scoring.Tests", "Golden", file);
        if (Environment.GetEnvironmentVariable("WATCHTOWER_UPDATE_GOLDEN") == "1")
        {
            Directory.CreateDirectory(Path.GetDirectoryName(source)!);
            File.WriteAllText(source, actual);
            return;
        }

        Assert.True(File.Exists(path), $"Golden file {file} is missing; run with WATCHTOWER_UPDATE_GOLDEN=1 to create it.");
        Assert.Equal(File.ReadAllText(path).ReplaceLineEndings("\n"), actual);
    }

    private static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Watchtower.slnx")))
            {
                return dir.FullName;
            }
        }

        throw new InvalidOperationException("Repository root not found.");
    }
}
