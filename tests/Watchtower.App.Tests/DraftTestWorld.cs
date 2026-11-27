using System.IO;
using Microsoft.Extensions.Logging.Abstractions;
using Watchtower.App.Draft;
using Watchtower.Core.Configuration;
using Watchtower.Draft.Data;
using Watchtower.Draft.Vision;
using Watchtower.Draft.Vision.Imaging;
using Watchtower.Draft.Vision.Simulation;

namespace Watchtower.App.Tests;

/// <summary>
/// A temporary meta cache for draft tests: 60 heroes (synthetic portraits as icons), each mainly playing
/// position ((id - 1) % 5) + 1, with neutral matchups except Hero 2 countering Hero 7 hard.
/// </summary>
internal sealed class DraftTestWorld : IDisposable
{
    public const int Heroes = 60;

    public DraftTestWorld()
    {
        Directory = System.IO.Directory.CreateTempSubdirectory("watchtower-draft-world-").FullName;
        Portraits = SyntheticPortraits.Make(Heroes);
        Settings = new AppSettings();
        Settings.Draft.Bracket = nameof(Bracket.All);
        Meta = new MetaDataController(
            Path.Combine(Directory, "meta"),
            Settings,
            new StratzTokenStore(Settings, () => { }),
            () => false,
            NullLoggerFactory.Instance,
            minimumHeroes: 10);

        var catalog = new HeroCatalog
        {
            FetchedAt = DateTimeOffset.UtcNow,
            Heroes = Portraits.Select(p => new HeroDefinition
            {
                Id = p.Id,
                NpcName = $"npc_dota_hero_hero{p.Id}",
                ShortName = $"hero{p.Id}",
                DisplayName = $"Hero {p.Id}",
            }).ToList(),
        };
        Meta.Store.SaveHeroes(catalog);
        System.IO.Directory.CreateDirectory(Meta.Store.IconDirectory);
        foreach (var (id, icon) in Portraits)
        {
            File.WriteAllBytes(Path.Combine(Meta.Store.IconDirectory, $"hero{id}.png"), PngCodec.Encode(icon));
        }

        Meta.Store.Save(Dataset());
    }

    public string Directory { get; }

    public IReadOnlyList<(int Id, BgraImage Icon)> Portraits { get; }

    public AppSettings Settings { get; }

    public MetaDataController Meta { get; }

    public static int MainPosition(int heroId) => ((heroId - 1) % 5) + 1;

    public DraftAssistant Assistant() => new(Meta, Settings, NullLogger.Instance);

    public void Dispose()
    {
        Meta.Dispose();
        try
        {
            System.IO.Directory.Delete(Directory, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private static MetaDataset Dataset()
    {
        var dataset = new MetaDataset
        {
            Source = MetaSources.Stratz,
            Bracket = Bracket.All,
            Patch = "7.42",
            FetchedAt = DateTimeOffset.UtcNow,
            MatchupsAreBracketSpecific = false,
            HasSynergy = true,
        };
        for (var id = 1; id <= Heroes; id++)
        {
            var meta = new HeroMeta { HeroId = id };
            var main = MainPosition(id) - 1;
            for (var p = 0; p < 5; p++)
            {
                meta.PositionMatches[p] = p == main ? 9000 : 300;
                meta.PositionWins[p] = (int)(meta.PositionMatches[p] * (0.48 + ((id % 7) * 0.006)));
            }

            meta.Matches = meta.PositionMatches.Sum();
            meta.Wins = meta.PositionWins.Sum();
            for (var other = 1; other <= Heroes; other++)
            {
                if (other == id)
                {
                    continue;
                }

                var wins = (id, other) switch
                {
                    (2, 7) => 1300,
                    (7, 2) => 700,
                    _ => 1000,
                };
                meta.Vs.Add(new MatchupStat(other, 2000, wins));
                meta.With.Add(new MatchupStat(other, 1500, 750));
            }

            dataset.Heroes.Add(meta);
        }

        return dataset;
    }
}
