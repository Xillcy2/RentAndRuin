using RentAndRuin.Core;

namespace RentAndRuin.Tests;

public class SmokeTests
{
    [Fact]
    public void CoreLoads() => Assert.Equal("RentAndRuin.Core", typeof(RentRules).Assembly.GetName().Name);
}

public class RentCalculatorTests
{
    static readonly RentRules Weekly = new() { Adaptation = Adaptation.Off };

    [Fact]
    public void WeeklyRentIsPriceOverPaybackWeeks() =>
        Assert.Equal(923, RentCalculator.Quote(24_000, RentFactors.None, Weekly).PerPeriod);

    [Fact]
    public void DepositIsOnePeriod()
    {
        var q = RentCalculator.Quote(24_000, RentFactors.None, Weekly);
        Assert.Equal(q.PerPeriod, q.Deposit);
        Assert.Equal(168, q.PeriodHours);
        Assert.Equal(1_846, q.ToSign);
    }

    [Fact]
    public void DailyCostsFifteenPercentMore() =>
        Assert.Equal(152, RentCalculator.Quote(24_000, RentFactors.None, Weekly with { Cadence = Cadence.Daily }).PerPeriod);

    [Theory]
    [InlineData(4_000, 154)]
    [InlineData(40_000, 1_538)]
    [InlineData(72_000, 2_769)]
    public void ReportExamples(long price, long weekly) =>
        Assert.Equal(weekly, RentCalculator.Quote(price, RentFactors.None, Weekly).PerPeriod);

    [Fact]
    public void EconomyFactorIsIgnoredWhenAdaptationIsOff() =>
        Assert.Equal(923, RentCalculator.Quote(24_000, new RentFactors(Economy: 0.5), Weekly).PerPeriod);

    [Fact]
    public void EconomyFactorIsClampedToAQuarterAndFourTimes()
    {
        var r = new RentRules { Adaptation = Adaptation.ModList };
        Assert.Equal(3_692, RentCalculator.Quote(24_000, new RentFactors(Economy: 10), r).PerPeriod);
        Assert.Equal(231, RentCalculator.Quote(24_000, new RentFactors(Economy: 0.01), r).PerPeriod);
    }

    [Fact]
    public void IncomeCapsRentAtItsShareButNotBelowTheFloor()
    {
        var r = new RentRules { Adaptation = Adaptation.ModListAndIncome };
        Assert.Equal(250, RentCalculator.Quote(24_000, RentFactors.None, r, weeklyIncome: 1_000).PerPeriod);
        Assert.Equal(231, RentCalculator.Quote(24_000, RentFactors.None, r, weeklyIncome: 100).PerPeriod);
        Assert.Equal(923, RentCalculator.Quote(24_000, RentFactors.None, r, weeklyIncome: 100_000).PerPeriod);
        Assert.Equal(923, RentCalculator.Quote(24_000, RentFactors.None, r, weeklyIncome: null).PerPeriod);
    }

    [Fact]
    public void NoIncomeAtAllGivesTheFloorNotTheFullRent() =>
        Assert.Equal(231, RentCalculator.Quote(24_000, RentFactors.None, new RentRules(), weeklyIncome: 0).PerPeriod);

    [Fact]
    public void RentIsNeverBelowOneCat() =>
        Assert.Equal(1, RentCalculator.Quote(0, RentFactors.None, Weekly).PerPeriod);

    [Fact]
    public void ReportIllustrationOwnersStephouse()
    {
        // Report 5.2: the owner's 72,000 Stephouse with factor ~0.41 rents for about 1,130 a week rather than 2,769.
        var q = RentCalculator.Quote(72_000, new RentFactors(Economy: 0.41), new RentRules { Adaptation = Adaptation.ModList });
        Assert.InRange(q.PerPeriod, 1_120, 1_140);
    }

    [Theory]
    [InlineData(TownKind.Town, 1.0, 1.0)]
    [InlineData(TownKind.Village, 1.0, 0.85)]
    [InlineData(TownKind.Outpost, 1.0, 0.75)]
    [InlineData(TownKind.Town, 1.2, 1.2)]
    [InlineData(TownKind.Town, 3.0, 1.3)]
    [InlineData(TownKind.Village, 0.0, 0.85)]
    public void TownFactor(TownKind kind, double market, double expected) =>
        Assert.Equal(expected, RentCalculator.TownFactor(kind, market, new RentRules()), 6);

    [Theory]
    [InlineData(0, 0, 1.0)]
    [InlineData(60, 0, 0.85)]
    [InlineData(100, 0, 0.85)]
    [InlineData(-60, 0, 1.15)]
    [InlineData(30, 0, 0.925)]
    [InlineData(0, 8, 0.9)]
    [InlineData(60, 8, 0.765)]
    public void StandingFactor(double relation, int streak, double expected) =>
        Assert.Equal(expected, RentCalculator.StandingFactor(relation, new TenantRecord { OnTimeStreak = streak }, new RentRules()), 6);

    [Fact]
    public void DefaultsRaiseTheDepositUpToDouble()
    {
        var r = new RentRules();
        Assert.Equal(1.25, RentCalculator.DepositMultiple(new TenantRecord { Defaults = 1 }, r), 6);
        Assert.Equal(2.0, RentCalculator.DepositMultiple(new TenantRecord { Defaults = 9 }, r), 6);
        var q = RentCalculator.Quote(24_000, new RentFactors(DepositMultiple: 1.25), r with { Adaptation = Adaptation.Off });
        Assert.Equal(923, q.PerPeriod);
        Assert.Equal(1_154, q.Deposit);
    }
}

public class EconomyIndexTests
{
    static IncomeInputs Vanilla() => new(VanillaData.LootMult, VanillaData.GearMult, VanillaData.ArmourMult, 1);

    [Fact]
    public void VanillaTablesAreFilled()
    {
        Assert.Equal(50, VanillaData.HouseBase.Count);
        Assert.True(VanillaData.FactionMult.Count > 50);
        Assert.Equal(13, VanillaData.Basket.Count);
        Assert.Equal(12_000, VanillaData.HouseBase["4063-TwoStorey.mod"]);   // Stephouse
    }

    [Fact]
    public void VanillaIsOne()
    {
        double h = EconomyIndex.Housing(1, 2.0, "unknown faction");
        Assert.Equal(1.0, EconomyIndex.Factor(h, EconomyIndex.Income(Vanilla()), blend: 0.5), 6);
        Assert.Equal(1.0, EconomyIndex.Income(Vanilla()), 6);
    }

    [Fact]
    public void AVanillaFactionIsMeasuredAgainstItsOwnVanillaMultiplier()
    {
        string fisher = VanillaData.FactionMult.First(f => Math.Abs(f.Value - 0.8) < 1e-6).Key;
        Assert.Equal(1.0, EconomyIndex.Housing(1, 0.8, fisher), 6);
        Assert.Equal(2.0, EconomyIndex.Housing(1, 1.6, fisher), 6);
    }

    [Fact]
    public void OwnersListUnitedCities()
    {
        // Measured 2026-11-15 (report 2.3, scan-output): UC building cost mult 6.0 (vanilla 2.0); loot 0.34, gear 0.0625, armour 0.125; basket 1.
        string uc = VanillaData.FactionMult.Keys.First(k => VanillaData.FactionMult[k] == 2.0);   // any x2 vanilla faction stands in for UC
        double h = EconomyIndex.Housing(1, 6.0, uc);
        double i = EconomyIndex.Income(new IncomeInputs(0.34, 0.0625, 0.125, 1));
        Assert.Equal(3.0, h, 6);
        Assert.Equal(0.540, i, 3);
        Assert.Equal(0.424, EconomyIndex.Factor(h, i, blend: 0.5), 3);   // report 5.2's illustration: ~0.41 with I = 0.5
    }

    [Fact]
    public void BlendZeroKeepsTheModListsPrices() => Assert.Equal(1.0, EconomyIndex.Factor(3, 0.5, blend: 0), 6);

    [Fact]
    public void AFactionThatSellsForNothingLeavesRentAlone() => Assert.Equal(1.0, EconomyIndex.Factor(0, 1, blend: 0.5), 6);

    [Fact]
    public void ClampedToAQuarterAndFourTimes()
    {
        Assert.Equal(4.0, EconomyIndex.Factor(0.000625, 1, blend: 1), 6);
        Assert.Equal(0.25, EconomyIndex.Factor(1, 5e-5, blend: 1), 6);
    }

    [Fact]
    public void MissingIncomeSignalsAreLeftOut()
    {
        Assert.Equal(1.0, EconomyIndex.Income(new IncomeInputs(null, null, null, null)), 6);
        Assert.Equal(0.25 / 0.25 * 1, EconomyIndex.Income(new IncomeInputs(null, 0.25, null, 0)), 6);
    }

    [Fact]
    public void MaterialsLevelIsTheMedianRatioOfKnownHouses()
    {
        var houses = new[] { ("4063-TwoStorey.mod", 24_000.0), ("4092-TwoStorey.mod", 2_000.0), ("4030-TwoStorey.mod", 32_000.0), ("modded", 5.0) };
        Assert.Equal(2.0, EconomyIndex.MaterialsLevel(houses), 6);   // ratios 2, 1, 2 -> 2; the modded house is not compared
        Assert.Equal(1.0, EconomyIndex.MaterialsLevel([("modded", 9.0)]), 6);
    }

    [Fact]
    public void BasketLevelIsTheMedianRatioOfKnownItems()
    {
        Assert.Equal(2.0, EconomyIndex.BasketLevel([("1946-gamedata.base", 600), ("209-gamedata.base", 400), ("580-gamedata.base", 150)]));
        Assert.Null(EconomyIndex.BasketLevel([("not an item", 5)]));
    }
}

public class IncomeTrackerTests
{
    [Fact]
    public void NoMedianBeforeAWholeWeek()
    {
        var t = new IncomeTracker();
        t.Sample(hour: 0, purse: 0, paidByMod: 0);
        t.Sample(hour: 100, purse: 5_000, paidByMod: 0);
        Assert.Null(t.WeeklyMedian());
    }

    [Fact]
    public void CountsOnlyMoneyComingIn()
    {
        var t = new IncomeTracker();
        t.Sample(0, 0, 0);
        t.Sample(10, 3_000, 0);
        t.Sample(20, 1_000, 0);
        t.Sample(170, 2_000, 0);
        Assert.Equal(3_000, t.WeeklyMedian());
    }

    [Fact]
    public void MoneyTheModTookIsAddedBackSoRentDoesNotLowerRent()
    {
        var t = new IncomeTracker();
        t.Sample(0, 1_000, 0);
        t.Sample(10, 2_000, paidByMod: 923);
        t.Sample(170, 2_000, 0);
        Assert.Equal(1_923, t.WeeklyMedian());
    }

    [Fact]
    public void MedianOfTheLastThreeWholeWeeks()
    {
        var t = new IncomeTracker();
        long purse = 0;
        t.Sample(0, purse, 0);
        long[] weeks = [100, 9_000, 300, 500];
        for (int w = 0; w < weeks.Length; w++)
        {
            purse += weeks[w];
            t.Sample(w * 168 + 1, purse, 0);
        }

        t.Sample(4 * 168 + 1, purse, 0);
        Assert.Equal(500, t.WeeklyMedian());
    }

    [Fact]
    public void WeeksWithoutIncomeCountAsZero()
    {
        var t = new IncomeTracker();
        t.Sample(0, 0, 0);
        t.Sample(1, 9_000, 0);         // one good week...
        t.Sample(168 * 5 + 1, 9_000, 0); // ...then four weeks of nothing
        Assert.Equal(0, t.WeeklyMedian());
    }
}
