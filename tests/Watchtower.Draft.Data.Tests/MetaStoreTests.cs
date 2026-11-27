using System.Diagnostics;
using Watchtower.Draft.Data.Storage;

namespace Watchtower.Draft.Data.Tests;

public sealed class MetaStoreTests : IDisposable
{
    private readonly TempDirectory _dir = new();
    private readonly MetaStore _store;

    public MetaStoreTests() => _store = new MetaStore(_dir.Combine("meta"));

    public void Dispose() => _dir.Dispose();

    [Fact]
    public void Saves_under_patch_and_bracket_and_loads_it_back()
    {
        var saved = Datasets.FullSize(bracket: Bracket.DivineImmortal);

        var path = _store.Save(saved);
        var loaded = _store.Load(Bracket.DivineImmortal);

        Assert.Equal(_dir.Combine("meta", "7.42", "divine-immortal.json"), path);
        Assert.NotNull(loaded.Dataset);
        Assert.False(loaded.UsedPrevious);
        Assert.Null(loaded.Problem);
        Assert.Equal(127, loaded.Dataset!.Heroes.Count);
        Assert.Equal(saved.Heroes[5].Vs[3], loaded.Dataset.Heroes[5].Vs[3]);
        Assert.Equal(saved.Heroes[5].PositionWins, loaded.Dataset.Heroes[5].PositionWins);
        Assert.Equal(saved.FetchedAt, loaded.Dataset.FetchedAt);
        Assert.Null(_store.Load(Bracket.All).Dataset);
    }

    [Fact]
    public void A_full_size_dataset_loads_in_under_200_ms()
    {
        foreach (var bracket in Brackets.Every)
        {
            _store.Save(Datasets.FullSize(bracket: bracket));
        }

        _store.Load(Bracket.LegendAncient); // warm up the serializer once, as the app does at startup
        var watch = Stopwatch.StartNew();
        var result = _store.Load(Bracket.DivineImmortal);
        watch.Stop();

        Assert.NotNull(result.Dataset);
        Assert.True(watch.ElapsedMilliseconds < 200, $"took {watch.ElapsedMilliseconds} ms");
        Assert.True(result.Elapsed < TimeSpan.FromMilliseconds(200));
    }

    [Fact]
    public void Matchups_are_stored_compactly()
    {
        var path = _store.Save(Datasets.FullSize());

        var text = File.ReadAllText(path);
        Assert.Contains("\"vs\":[[2,5002,2500],[3,5003,2500]", text, StringComparison.Ordinal);
        Assert.InRange(new FileInfo(path).Length, 100_000, 1_200_000);
    }

    [Fact]
    public void Saving_again_keeps_the_previous_file_for_rollback()
    {
        var first = Datasets.FullSize(fetchedAt: new DateTimeOffset(2026, 11, 20, 0, 0, 0, TimeSpan.Zero));
        var second = Datasets.FullSize(fetchedAt: new DateTimeOffset(2026, 11, 27, 0, 0, 0, TimeSpan.Zero));
        _store.Save(first);
        _store.Save(second);

        Assert.Equal(second.FetchedAt, _store.Load(Bracket.All).Dataset!.FetchedAt);
        Assert.True(_store.GetInfo(Bracket.All)!.HasPrevious);

        Assert.NotNull(_store.RollBack(Bracket.All));
        Assert.Equal(first.FetchedAt, _store.Load(Bracket.All).Dataset!.FetchedAt);

        // Rolling back again swaps forward: the newer file was kept as the alternative.
        Assert.NotNull(_store.RollBack(Bracket.All));
        Assert.Equal(second.FetchedAt, _store.Load(Bracket.All).Dataset!.FetchedAt);
    }

    [Fact]
    public void Newest_patch_wins_and_rollback_can_return_to_the_old_patch()
    {
        _store.Save(Datasets.FullSize(patch: "7.41"));
        _store.Save(Datasets.FullSize(patch: "7.42"));

        Assert.Equal("7.42", _store.Load(Bracket.All).Dataset!.Patch);
        Assert.NotNull(_store.RollBack(Bracket.All));
        Assert.Equal("7.41", _store.Load(Bracket.All).Dataset!.Patch);
        Assert.Null(_store.RollBack(Bracket.All));

        _store.Save(Datasets.FullSize(patch: "7.42"));
        Assert.Equal("7.42", _store.Load(Bracket.All).Dataset!.Patch);
        Assert.False(File.Exists(_dir.Combine("meta", "7.42", "all.rolledback.json")));
    }

    [Fact]
    public void Patch_letters_sort_after_the_base_patch()
    {
        _store.Save(Datasets.FullSize(patch: "7.41c"));
        _store.Save(Datasets.FullSize(patch: "7.41"));
        _store.Save(Datasets.FullSize(patch: "7.9"));

        Assert.Equal("7.41c", _store.Load(Bracket.All).Dataset!.Patch);
    }

    [Fact]
    public void A_damaged_file_falls_back_to_the_previous_one()
    {
        _store.Save(Datasets.FullSize(fetchedAt: new DateTimeOffset(2026, 11, 20, 0, 0, 0, TimeSpan.Zero)));
        var path = _store.Save(Datasets.FullSize());
        File.WriteAllText(path, "{\"formatVersion\":1,\"heroes\":[[[");

        var result = _store.Load(Bracket.All);

        Assert.NotNull(result.Dataset);
        Assert.True(result.UsedPrevious);
        Assert.NotNull(result.Problem);
        Assert.Equal(new DateTimeOffset(2026, 11, 20, 0, 0, 0, TimeSpan.Zero), result.Dataset!.FetchedAt);
    }

    [Fact]
    public void Invalid_data_is_never_saved()
    {
        var tooSmall = Datasets.FullSize(heroes: 20);
        var impossible = Datasets.FullSize();
        impossible.Heroes[0].Wins = impossible.Heroes[0].Matches + 1;

        Assert.Throws<InvalidDataException>(() => _store.Save(tooSmall));
        Assert.Throws<InvalidDataException>(() => _store.Save(impossible));
        Assert.False(Directory.Exists(_dir.Combine("meta", "7.42")));
    }

    [Fact]
    public void Only_the_newest_three_patches_are_kept()
    {
        foreach (var patch in new[] { "7.38", "7.39", "7.40", "7.41", "7.42" })
        {
            _store.Save(Datasets.FullSize(patch: patch));
        }

        var folders = Directory.GetDirectories(_dir.Combine("meta")).Select(Path.GetFileName).Order().ToList();
        Assert.Equal(["7.40", "7.41", "7.42"], folders);
    }

    [Fact]
    public void Unexpected_patch_names_cannot_escape_the_cache_folder()
    {
        var path = _store.Save(Datasets.FullSize(patch: "..\\..\\evil"));

        Assert.Equal(_dir.Combine("meta", "unknown", "all.json"), path);
    }

    [Fact]
    public void Info_reads_only_the_header()
    {
        _store.Save(Datasets.FullSize(bracket: Bracket.CrusaderArchon, source: MetaSources.OpenDota));

        var info = _store.GetInfo(Bracket.CrusaderArchon)!;

        Assert.Equal(MetaSources.OpenDota, info.Header.Source);
        Assert.Equal(127, info.Header.HeroCount);
        Assert.Equal("7.42", info.Header.Patch);
        Assert.False(info.HasPrevious);
        Assert.Single(_store.GetAllInfo());
    }

    [Fact]
    public void Typed_hero_names_resolve()
    {
        static HeroDefinition Hero(int id, string shortName, string display) =>
            new() { Id = id, NpcName = "npc_dota_hero_" + shortName, ShortName = shortName, DisplayName = display };
        var catalog = new HeroCatalog
        {
            Heroes =
            [
                Hero(5, "crystal_maiden", "Crystal Maiden"),
                Hero(53, "furion", "Nature's Prophet"),
                Hero(1, "antimage", "Anti-Mage"),
                Hero(25, "lina", "Lina"),
                Hero(26, "lion", "Lion"),
            ],
        };

        Assert.Equal(5, catalog.Resolve("crystal maiden")!.Id);
        Assert.Equal(5, catalog.Resolve("Crystal")!.Id);
        Assert.Equal(53, catalog.Resolve("natures prophet")!.Id);
        Assert.Equal(53, catalog.Resolve("furion")!.Id);
        Assert.Equal(1, catalog.Resolve("anti mage")!.Id);
        Assert.Equal(1, catalog.Resolve("npc_dota_hero_antimage")!.Id);
        Assert.Equal(26, catalog.Resolve("26")!.Id);
        Assert.Null(catalog.Resolve("li")); // Lina or Lion: ambiguous
        Assert.Null(catalog.Resolve("pudge"));
        Assert.Null(catalog.Resolve("  "));
    }

    [Fact]
    public void Hero_list_round_trips()
    {
        var catalog = new HeroCatalog
        {
            FetchedAt = DateTimeOffset.UnixEpoch,
            Heroes = [new HeroDefinition { Id = 1, NpcName = "npc_dota_hero_antimage", ShortName = "antimage", DisplayName = "Anti-Mage", Roles = ["Carry"] }],
        };

        _store.SaveHeroes(catalog);
        var loaded = _store.LoadHeroes()!;

        Assert.Equal("Anti-Mage", loaded.Find(1)!.DisplayName);
        Assert.Equal(1, loaded.FindByName("npc_dota_hero_antimage")!.Id);
        Assert.Equal(1, loaded.FindByName("ANTIMAGE")!.Id);
        Assert.Equal(["Carry"], loaded.Heroes[0].Roles);
    }
}
