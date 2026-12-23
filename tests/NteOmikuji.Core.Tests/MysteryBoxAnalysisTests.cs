using NteOmikuji.Core.Analysis;
using NteOmikuji.Core.Mapping;
using NteOmikuji.Core.Protocol;
using Xunit;

namespace NteOmikuji.Core.Tests;

public class MysteryBoxAnalysisTests
{
    private static HistoryRow Row(string pool, string reward, string timestamp) =>
        new() { EventId = pool, RewardId = reward, TimestampDecoded = timestamp, SourceType = "mystery_box" };

    private static IReadOnlyCollection<string>? Prizes(string pool) =>
        pool.Equals("MangHe_006", StringComparison.OrdinalIgnoreCase) ? ["Vehicle054"] : null;

    [Fact]
    public void DrawsAreNumberedInTheOrderTheyCame()
    {
        // Saved rows are newest first.
        var rows = new[]
        {
            Row("Manghe_006", "Vehicle054", "2026-12-23 14:09:35"),
            Row("Manghe_006", "Vehicle059", "2026-12-23 14:09:08"),
            Row("Manghe_006", "Gold", "2026-12-23 14:05:59"),
        };

        var pool = Assert.Single(MysteryBoxAnalyzer.Pools(rows, Prizes));

        Assert.Equal(["Gold", "Vehicle059", "Vehicle054"], pool.Draws.Select(draw => draw.Row.RewardId));
        Assert.Equal([1, 2, 3], pool.Draws.Select(draw => draw.Number));
        Assert.Equal(3, pool.GrandPrizeAt);
        Assert.True(pool.GrandPrizeSet);
        Assert.False(pool.Finished);
    }

    [Fact]
    public void BothSpellingsOfAPoolAreOneBox()
    {
        var rows = new[]
        {
            Row("MangHe_006", "Gold", "2026-12-23 14:06:00"),
            Row("Manghe_006", "Fons", "2026-12-23 14:05:00"),
        };

        Assert.Equal(2, Assert.Single(MysteryBoxAnalyzer.Pools(rows, Prizes)).Pulls);
    }

    [Fact]
    public void PoolsAreSeparateAndTheLatestComesFirst()
    {
        var rows = new[]
        {
            Row("MangHe_006", "Gold", "2026-12-23 14:06:00"),
            Row("MangHe_bsj", "vehicle026", "2026-10-04 17:06:44"),
            Row("MangHe_bsj", "Gold", "2026-10-04 17:05:00"),
        };

        var pools = MysteryBoxAnalyzer.Pools(rows, Prizes);

        Assert.Equal(["MangHe_006", "MangHe_bsj"], pools.Select(pool => pool.Id));
        Assert.Null(pools[0].GrandPrizeAt);
        Assert.False(pools[1].GrandPrizeSet);
        Assert.Null(pools[1].GrandPrizeAt);
    }

    [Fact]
    public void RowsWithoutAPoolGatherUnderAnEmptyId()
    {
        var pool = Assert.Single(MysteryBoxAnalyzer.Pools([Row(null!, "Gold", "2026-08-01 10:00:00")], Prizes));

        Assert.Equal("", pool.Id);
        Assert.False(pool.GrandPrizeSet);
    }

    [Fact]
    public void AGrandPrizeIsNotALimitedCharacter()
    {
        var issues = new List<string>();
        var catalog = RewardCatalog.FromTables(
            CsvTable.Parse("id,type,rank,name.zh-hant\nVehicle054,item,S,OFFLINE\n"),
            CsvTable.Parse("id,name\n"),
            issues,
            CsvTable.Parse("id,featured\nMangHe_006,Vehicle054\n"));

        Assert.Equal(catalog.FocusOf("Vehicle054"), catalog.FocusOf("Vehicle054", "Manghe_006"));
        Assert.False(catalog.FocusOf("Vehicle054", "Manghe_006").IsLimited());
    }

    [Fact]
    public void EveryBundledMysteryBoxHasAGrandPrize()
    {
        using var seed = RewardCatalog.OpenSeed(MappingStore.EventsFile);
        using var reader = new StreamReader(seed);
        var table = CsvTable.Parse(reader.ReadToEnd());
        var pools = table.Rows.Where(row => MysteryBoxDecoder.IsPoolId(row.Get("id"))).ToList();

        Assert.Equal(["MangHe_bsj", "MangHe_shinku", "MangHe_summer_01", "MangHe_bsj2", "MangHe_005", "MangHe_006"], pools.Select(row => row.Get("id")));
        Assert.All(pools, row => Assert.NotEmpty(EventEntry.ParseFeatured(row.Get(EventEntry.FeaturedColumn))));
        Assert.Equal("OFFLINE", RewardCatalog.Bundled.Value.Find("Vehicle054")?.Name);
    }

    private static MysteryBoxDefinition BundledBox(string pool)
    {
        using var seed = RewardCatalog.OpenSeed(MappingStore.MysteryBoxesFile);
        using var reader = new StreamReader(seed);
        var issues = new List<string>();
        var table = MysteryBoxTable.Parse(CsvTable.Parse(reader.ReadToEnd()), MappingStore.MysteryBoxesFile, issues);
        Assert.Empty(issues);
        return table.Find(pool)!;
    }

    private static readonly string[] CampingDraws =
    [
        "SpecialGift_ticket", "CharacterUpMaterial_lv3", "BussinessCard_MangHe_006", "DiceNormal", "CityAbility_UpMaterial",
        "Gold", "Frame_MangHe_006", "CharacterUpMaterial_lv3", "Gold", "BigWorldFurniture_Tower_001",
        "weeklycloneboss_selectbox_04", "Fons", "SpecialGift_letter", "Vehicle059", "Vehicle054",
    ];

    private static readonly string[] SpeedDraws =
    [
        "DiceNormal", "Fons", "CityAbility_UpMaterial", "CharacterUpMaterial_lv3", "SpecialGift_ticket",
        "BussinessCard_MangHe_bsj", "Gold", "Frame_MangHe_bsj", "Gold", "CharacterUpMaterial_lv3",
        "DiceNormal", "Fons", "vehicle026",
    ];

    [Fact]
    public void EveryBundledBoxIsWhole()
    {
        foreach (var pool in new[] { "MangHe_bsj", "MangHe_shinku", "MangHe_summer_01", "MangHe_bsj2", "MangHe_005", "MangHe_006" })
        {
            var box = BundledBox(pool);
            Assert.Equal(MysteryBoxTable.BoxSize, box.Prizes.Sum(prize => prize.Count));
            Assert.Equal(MysteryBoxTable.BoxSize, box.Prices.Count);
            Assert.NotNull(box.Name("zh-hant"));
        }
        Assert.Equal("失速狂飆", BundledBox("MangHe_bsj").Name("zh-hant"));
        Assert.Equal("Everdriving", BundledBox("MangHe_bsj").Name("en"));
        // No English name yet, so English falls back to Chinese.
        Assert.Equal("露營環遊記", BundledBox("MangHe_006").Name("en"));
    }

    /// <summary>A grand prize on the last draw is what most players get, so it ranks below the middle but not far.</summary>
    [Fact]
    public void AGrandPrizeOnTheLastDrawIsOnlySlightlyUnlucky()
    {
        var score = MysteryBoxModel.Score(BundledBox("MangHe_006"), new Dictionary<string, double> { ["Vehicle054"] = 1 }, CampingDraws)!;

        Assert.Equal(-0.41, Math.Round(score.Sigma, 2));
        Assert.Equal(LuckTier.Normal, score.Tier);
    }

    [Fact]
    public void EarlyMinorPrizesLiftTheCombinedScore()
    {
        var values = new Dictionary<string, double> { ["Vehicle054"] = 1, ["BigWorldFurniture_Tower_001"] = 0.375, ["Vehicle059"] = 0.375 };

        Assert.Equal(0.21, Math.Round(MysteryBoxModel.Score(BundledBox("MangHe_006"), values, CampingDraws)!.Sigma, 2));
    }

    [Fact]
    public void AnEarlyGrandPrizeIsLuckyAndAMissingMinorOneCostsSome()
    {
        var box = BundledBox("MangHe_bsj");

        Assert.Equal(1.19, Math.Round(MysteryBoxModel.Score(box, new Dictionary<string, double> { ["Vehicle026"] = 1 }, SpeedDraws)!.Sigma, 2));
        Assert.Equal(0.40, Math.Round(MysteryBoxModel.Score(box, new Dictionary<string, double> { ["Vehicle026"] = 1, ["Fashion_character_1051_07"] = 0.75 }, SpeedDraws)!.Sigma, 2));
    }

    [Fact]
    public void TheAverageCostOfTheGrandPrizeFollowsTheWeights()
    {
        Assert.Equal(11724, Math.Round(MysteryBoxModel.ExpectedCostToFirst(BundledBox("MangHe_006"), ["Vehicle054"])!.Value));
        Assert.Equal(8708, Math.Round(MysteryBoxModel.ExpectedCostToFirst(BundledBox("MangHe_bsj2"), ["Vehicle038", "Vehicle037"])!.Value));
        Assert.Equal(12980, BundledBox("MangHe_006").CostOf(15));
    }

    [Fact]
    public void NothingValuedGivesNoScore()
    {
        Assert.Null(MysteryBoxModel.Score(BundledBox("MangHe_006"), new Dictionary<string, double> { ["Vehicle054"] = 0 }, CampingDraws));
        Assert.Null(MysteryBoxModel.Score(BundledBox("MangHe_006"), new Dictionary<string, double> { ["Vehicle054"] = 1 }, []));
    }

    [Fact]
    public void AnIncompleteBoxIsLeftOutWithAReason()
    {
        var issues = new List<string>();
        var table = MysteryBoxTable.Parse(CsvTable.Parse("id,pool,kind,reward,quantity,count,by_draw\nX/price,X,price,Annulith,,,1;1;1;1;1;1;1;1;1;1;1;1;1;1;1\nX/a,X,prize,a,1,14,1;1;1;1;1;1;1;1;1;1;1;1;1;1;1\n"), "mystery_boxes.csv", issues);

        Assert.Null(table.Find("X"));
        Assert.Single(issues);
    }

    [Fact]
    public void MinorPrizesAreMarkedButNotAsGrand()
    {
        var rows = new[] { Row("MangHe_006", "Vehicle059", "2026-12-23 14:09:08"), Row("MangHe_006", "Gold", "2026-12-23 14:05:59") };

        var pool = Assert.Single(MysteryBoxAnalyzer.Pools(rows, Prizes, _ => ["Vehicle059", "Vehicle054"]));

        Assert.False(pool.Draws[0].IsMinorPrize);
        Assert.True(pool.Draws[1].IsMinorPrize);
        Assert.False(pool.Draws[1].IsGrandPrize);
    }

    [Fact]
    public void OneBoxCombinedIsItsOwnScore()
    {
        var box = BundledBox("MangHe_006");
        var values = new Dictionary<string, double> { ["Vehicle054"] = 1 };

        Assert.Equal(MysteryBoxModel.Score(box, values, CampingDraws)!.Percentile, MysteryBoxModel.Combine([MysteryBoxModel.Outcome(box, values, CampingDraws)!])!.Percentile);
    }

    [Fact]
    public void AllBoxesTogetherFallBetweenTheirOwnScores()
    {
        var camping = MysteryBoxModel.Outcome(BundledBox("MangHe_006"), new Dictionary<string, double> { ["Vehicle054"] = 1 }, CampingDraws)!;
        var speed = MysteryBoxModel.Outcome(BundledBox("MangHe_bsj"), new Dictionary<string, double> { ["Vehicle026"] = 1 }, SpeedDraws)!;

        var both = MysteryBoxModel.Combine([camping, speed])!;

        Assert.InRange(both.Sigma, -0.41, 1.19);
        Assert.Equal(28, both.Pulls);
    }

    [Fact]
    public void BoxesComeNewestReleaseFirst()
    {
        using var seed = RewardCatalog.OpenSeed(MappingStore.MysteryBoxesFile);
        using var reader = new StreamReader(seed);
        var table = MysteryBoxTable.Parse(CsvTable.Parse(reader.ReadToEnd()), MappingStore.MysteryBoxesFile, []);
        // The 1.1 box drawn last, a box the table lacks, and rows from before pools were named.
        var rows = new[]
        {
            Row("MangHe_bsj", "Gold", "2026-12-23 15:00:00"),
            Row("MangHe_new", "Gold", "2026-12-01 10:00:00"),
            Row("MangHe_006", "Gold", "2026-12-20 10:00:00"),
            Row(null!, "Gold", "2026-12-24 10:00:00"),
            Row("MangHe_shinku", "Gold", "2026-09-01 10:00:00"),
        };

        var order = MysteryBoxReports.Build(rows, table, Prizes, _ => null, (_, _) => 0).Select(report => report.Pool.Id);

        Assert.Equal(["MangHe_new", "MangHe_006", "MangHe_shinku", "MangHe_bsj", ""], order);
    }
}
