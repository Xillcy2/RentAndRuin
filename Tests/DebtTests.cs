using RentAndRuin.Core;

namespace RentAndRuin.Tests;

public class DebtBookTests
{
    static readonly RentRules R = new();

    static Debt New(long amount = 1_000) => DebtBook.Open("D1", "United Cities", "c:1.2", amount, now: 0, R);

    [Fact]
    public void FirstVisitAWeekAfterOpening() => Assert.Equal(168, New().NextVisitAt);

    [Fact]
    public void InterestWeeklyAndCappedAtDouble()
    {
        var d = DebtBook.Accrue(New(), now: 168, R);
        Assert.Equal(1_050, d.Balance);
        d = DebtBook.Accrue(d, now: 168 * 40, R);
        Assert.Equal(2_000, d.Balance);
    }

    [Fact]
    public void InstallmentIsAFifthOfTheBalanceAtLeastOne()
    {
        Assert.Equal(200, DebtBook.Installment(New(), R));
        Assert.Equal(1, DebtBook.Installment(New(3), R));
    }

    [Fact]
    public void PayingTheWholeBalanceClearsIt()
    {
        var (d, paid) = DebtBook.Pay(New(), 5_000);
        Assert.Equal(1_000, paid);
        Assert.True(d.Cleared);
        Assert.False(d.Open);
    }

    [Fact]
    public void ALostVisitAddsTheCollectionFeeAndRaisesTheTier()
    {
        var d = DebtBook.AfterVisit(New(), VisitOutcome.CollectorsBeaten, now: 168, R);
        Assert.Equal(1_250, d.Balance);
        Assert.Equal(1, d.Tier);
        Assert.Equal(1, d.FailedVisits);
        Assert.Equal(336, d.NextVisitAt);
    }

    [Fact]
    public void TierNeverAboveThree()
    {
        var d = New();
        for (int i = 0; i < 6; i++) d = DebtBook.AfterVisit(d, VisitOutcome.CollectorsBeaten, now: 168 * (i + 1), R);
        Assert.Equal(3, d.Tier);
        Assert.True(DebtBook.ShouldEscalate(d, R));
        Assert.False(DebtBook.ShouldEscalate(DebtBook.Escalate(d), R));
    }

    [Fact]
    public void AnAbsentTenantCountsAsFailedButAddsNoFee()
    {
        var d = DebtBook.AfterVisit(New(), VisitOutcome.TenantAbsent, now: 168, R);
        Assert.Equal(1_000, d.Balance);
        Assert.Equal(1, d.FailedVisits);
        Assert.Equal(0, d.Tier);
    }

    [Fact]
    public void ACollectionThatWorkedIsNotAFailedVisit()
    {
        var d = DebtBook.AfterVisit(New(), VisitOutcome.CollectorsWon, now: 168, R);
        Assert.Equal(0, d.FailedVisits);
        Assert.Equal(1, d.Visits);
    }

    [Fact]
    public void PayingTheInstallmentAheadSparesTheVisit()
    {
        var d = DebtBook.Pay(New(), 200).Item1;
        Assert.True(DebtBook.PaidAhead(d, R));
        Assert.False(DebtBook.PaidAhead(DebtBook.Pay(New(), 199).Item1, R));
        Assert.False(DebtBook.PaidAhead(d, R with { InstallmentSparesBeating = false }));
        Assert.Equal(0, DebtBook.AfterVisit(d, VisitOutcome.Skipped, 168, R).PaidSinceVisit);
    }

    [Fact]
    public void EscalationIsOffWhenTheSettingIsOff() =>
        Assert.False(DebtBook.ShouldEscalate(New() with { FailedVisits = 99 }, R with { Escalation = Escalation.Off }));

    [Fact]
    public void WriteOffAfterTheSetWeeksOnly()
    {
        var r = R with { WriteOffWeeks = 12 };
        Assert.False(DebtBook.ShouldWriteOff(New(), 168 * 12 - 1, r));
        Assert.True(DebtBook.ShouldWriteOff(New(), 168 * 12, r));
        Assert.False(DebtBook.ShouldWriteOff(New(), 168 * 100, R));
        Assert.False(DebtBook.WriteOff(New()).Open);
    }

    [Fact]
    public void GarnishmentTakesAShareOfASaleUpToTheBalance()
    {
        var r = R with { GarnishShare = 0.25 };
        Assert.Equal(250, DebtBook.Garnish(New(), 1_000, r));
        Assert.Equal(100, DebtBook.Garnish(New(100), 1_000, r));
        Assert.Equal(0, DebtBook.Garnish(New(), 1_000, R));
    }
}

public class LoanTests
{
    static readonly RentRules R = new();

    [Fact]
    public void OfferIsWeeksOfIncomeWithinLimits()
    {
        Assert.Equal(8_000, Loans.Offer(2_000, 0, R));
        Assert.Equal(1_000, Loans.Offer(null, 0, R));
        Assert.Equal(50_000, Loans.Offer(1_000_000, 0, R));
        Assert.Equal(5_000, Loans.Offer(2_000, 3_000, R));   // open debts lower it
        Assert.Equal(0, Loans.Offer(2_000, 0, R with { Loans = false }));
    }

    [Fact]
    public void ALoanIsADebtWithTheFee()
    {
        var d = Loans.Take("D2", "Traders Guild", "c:1", 5_000, 10, R);
        Assert.Equal(5_500, d.Balance);
        Assert.Equal(DebtKind.Loan, d.Kind);
        Assert.Equal(10 + 168, d.NextVisitAt);
    }
}

public class VisitTests
{
    static readonly RentRules R = new();
    static Debt D(long balance) => DebtBook.Open("D1", "UC", "c:1.2", balance, 0, R);

    [Fact]
    public void ChoicesOfferedFollowThePurse()
    {
        Assert.Equal(new[] { TalkChoice.PayAll, TalkChoice.PayInstallment, TalkChoice.AllIHave, TalkChoice.Refuse }, Visit.Choices(D(1_000), 5_000, R));
        Assert.Equal(new[] { TalkChoice.PayInstallment, TalkChoice.AllIHave, TalkChoice.Refuse }, Visit.Choices(D(1_000), 500, R));
        Assert.Equal(new[] { TalkChoice.AllIHave, TalkChoice.Refuse }, Visit.Choices(D(1_000), 50, R));
    }

    [Theory]
    [InlineData(TalkChoice.PayAll, 5_000, 1_000, false)]
    [InlineData(TalkChoice.PayInstallment, 5_000, 200, false)]
    [InlineData(TalkChoice.AllIHave, 150, 150, true)]
    [InlineData(TalkChoice.AllIHave, 250, 250, false)]
    [InlineData(TalkChoice.Refuse, 5_000, 0, true)]
    [InlineData(TalkChoice.PayAll, 10, 0, true)]   // a choice the purse cannot pay is a refusal
    public void TalkResult(TalkChoice c, long purse, long paid, bool beating)
    {
        var t = Visit.Talk(D(1_000), purse, c, R);
        Assert.Equal(paid, t.Paid);
        Assert.Equal(beating, t.Beating);
    }

    [Fact]
    public void WithoutThePaymentPlanOnlyFullPaymentSparesTheBeating() =>
        Assert.True(Visit.Talk(D(1_000), 5_000, TalkChoice.PayInstallment, R with { InstallmentSparesBeating = false }).Beating);

    [Fact]
    public void GuardWindowRunsFromTheStartUntilSixHoursAfterTheEnd()
    {
        var w = new GuardWindow(Start: 10, End: 12);
        Assert.False(w.Protects(9.9, R));
        Assert.True(w.Protects(11, R));
        Assert.True(w.Protects(17.9, R));
        Assert.False(w.Protects(18.1, R));
        Assert.False(w.Protects(11, R with { CollectorsMayKill = true }));
        Assert.True(new GuardWindow(10, null).Protects(1_000, R));
    }
}

public class CrewPlannerTests
{
    [Fact]
    public void AtLeastTwoAtMostTwelve()
    {
        Assert.Equal(2, CrewPlanner.Plan([], debtTier: 0).Size);
        Assert.Equal(12, CrewPlanner.Plan(Enumerable.Repeat(40.0, 30).ToArray(), 0).Size);
    }

    [Fact]
    public void SizeIsOnePointTwoTimesTheTenantsSide() => Assert.Equal(5, CrewPlanner.Plan([30, 30, 30, 30], 0).Size);

    [Theory]
    [InlineData(10, 0, 0)]
    [InlineData(30, 0, 1)]
    [InlineData(50, 0, 2)]
    [InlineData(80, 0, 3)]
    [InlineData(10, 2, 2)]
    [InlineData(80, 2, 3)]
    public void TierFromSkillRaisedByLostVisits(double skill, int debtTier, int tier) =>
        Assert.Equal(tier, CrewPlanner.Plan([skill], debtTier).Tier);
}

public class CollectionTests
{
    [Fact]
    public void MoneyFirst()
    {
        var c = Collection.Take(owed: 500, purse: 2_000, goods: []);
        Assert.Equal(500, c.Money);
        Assert.Empty(c.Goods);
    }

    [Fact]
    public void ThenTheMostValuableGoodsUntilTheDebtIsCovered()
    {
        var goods = new[] { new Good("g1", 300), new Good("g2", 900), new Good("g3", 100) };
        var c = Collection.Take(owed: 1_100, purse: 100, goods);
        Assert.Equal(100, c.Money);
        Assert.Equal(new[] { "g2", "g1" }, c.Goods.Select(g => g.Key));
        Assert.Equal(1_100, c.Credited);
    }

    [Fact]
    public void CreditNeverExceedsWhatIsOwed() => Assert.Equal(400, Collection.Take(owed: 400, purse: 0, [new Good("g", 900)]).Credited);

    [Fact]
    public void WorthlessGoodsAreLeft() => Assert.Empty(Collection.Take(400, 0, [new Good("junk", 0)]).Goods);
}

public class ImpoundTests
{
    static readonly RentRules R = new();

    static ImpoundLot Lot() => Impound.Open("I1", lease: "L1", creditor: "United Cities", town: 7, now: 100,
        items: [new ImpoundedItem("iron plates", 10, 50, 1_200), new ImpoundedItem("katana", 1, 70, 3_000)], R);

    [Fact]
    public void BuyBackCostsTenPercentOfTheValue() => Assert.Equal(420, Impound.BuyBackPrice(Lot(), R));

    [Fact]
    public void AFreeLotCostsNothingAndNeverExpires()
    {
        var free = Lot() with { Free = true };
        Assert.Equal(0, Impound.BuyBackPrice(free, R));
        Assert.False(Impound.Expired(free, 1e9));
    }

    [Fact]
    public void AnEmptyLotCostsNothing() => Assert.Equal(0, Impound.BuyBackPrice(Lot() with { Items = [] }, R));

    [Fact]
    public void ExpiresAfterFourteenDays()
    {
        Assert.False(Impound.Expired(Lot(), now: 100 + 14 * 24 - 1));
        Assert.True(Impound.Expired(Lot(), now: 100 + 14 * 24));
        Assert.False(Impound.Expired(Lot() with { Closed = true }, now: 100_000));
    }

    [Fact]
    public void SaleOnExpiryPaysTheDebtAtTheTownsBuyingPrice() =>
        Assert.Equal(1_260, Impound.SaleProceeds(Lot(), buyingPrice: i => (long)(i.Value * 0.3)));
}

public class LodgingAndPresetTests
{
    [Fact]
    public void AWeekCostsFiveNightsPerBed()
    {
        Assert.Equal(1_000, Lodging.WeekPrice(200, 1, new RentRules()));
        Assert.Equal(3_000, Lodging.WeekPrice(200, 3, new RentRules()));
        Assert.Equal(0, Lodging.WeekPrice(0, 3, new RentRules()));
    }

    [Fact]
    public void PresetsSetTheirRules()
    {
        var custom = new RentRules { PaybackWeeks = 40 };
        Assert.Same(custom, Presets.Apply(Preset.Custom, custom));
        Assert.False(Presets.Apply(Preset.Relaxed, custom).Collectors);
        Assert.Equal(3, Presets.Apply(Preset.Relaxed, custom).ExtensionsPerMiss);
        Assert.Equal(Cadence.Daily, Presets.Apply(Preset.Harsh, custom).Cadence);
        Assert.False(Presets.Apply(Preset.Harsh, custom).InstallmentSparesBeating);
        Assert.True(Presets.Apply(Preset.Hardcore, custom).CollectorsMayKill);
        var standard = Presets.Apply(Preset.Standard, custom with { Cadence = Cadence.Daily });
        Assert.Equal(Cadence.Weekly, standard.Cadence);
        Assert.Equal(40, standard.PaybackWeeks);                // the price settings are kept
    }

    [Fact]
    public void RecordsOfAlliesAreJoined()
    {
        var own = new TenantRecord { OnTimeStreak = 2 };
        var ally = new TenantRecord { Defaults = 1, OnTimeStreak = 9 };
        var c = TenantRecord.Combined(own, [ally, new TenantRecord { Blacklisted = true }]);
        Assert.Equal(1, c.Defaults);
        Assert.Equal(9, c.OnTimeStreak);
        Assert.True(c.Blacklisted);
        Assert.Equal(0, own.Defaulted().OnTimeStreak);
        Assert.Equal(1, own.Defaulted().Defaults);
    }
}

public class LedgerCodecTests
{
    [Fact]
    public void RoundTripKeepsEverything()
    {
        var s = new LedgerState();
        s.Leases["L1"] = LeaseMachinePayingTests.NewLease() with
        {
            Arrears = 5, ExtensionsUsed = 1, State = LeaseState.Late, StateUntil = 9, HouseName = "Stephouse", TownName = "Stack", Equity = 3,
            HolidayUntil = 77, TenantName = "Beep", TownFaction = "Holy Nation",
        };
        s.Debts["D1"] = new Debt
        {
            Id = "D1", Creditor = "United Cities", Tenant = "c:1.2", Principal = 100, Balance = 120, NextInterestAt = 300, NextVisitAt = 400,
            FailedVisits = 2, Tier = 1, Kind = DebtKind.Loan, PaidSinceVisit = 5, Escalated = true, TenantName = "Beep", Lease = "L1",
        };
        s.Impound["I1"] = Impound.Open("I1", "L1", "United Cities", 7, 100, [new ImpoundedItem("katana", 1, 70.5f, 3_000) { Name = "Katana" }],
            new RentRules());
        s.Records["United Cities"] = new TenantRecord { OnTimeStreak = 3, Defaults = 1, Blacklisted = true, LeasesEnded = 2 };
        s.Bookings.Add(new Booking("1.2:3", "The Inn", 2, 2_000, 500));
        s.PendingReturns["L1"] = 12.5;
        s.Impound["I2"] = Impound.Open("I2", "L1", "United Cities", 7, 100, [], new RentRules()) with { Free = true };
        s.Guards.Add(new GuardWindow(10, 12) { Targets = "1.2,3.4" });
        s.Guards.Add(new GuardWindow(20, null));
        s.Visit = new VisitRecord
        {
            Debt = "D1", Platoon = 42, Stage = VisitStage.Beating, StartedAt = 5, StageAt = 6, Tier = 2, Size = 4, Targets = ["c:1.2", "c:3.4"],
            Collected = 9, Outcome = VisitOutcome.CollectorsWon, FromX = 1.5f, FromZ = -2.5f,
        };
        s.Income.Sample(0, 10, 0);
        s.Income.Sample(200, 500, 0);
        s.NextId = 7;
        s.LastHour = 199;

        var bytes = LedgerCodec.Write(s);
        var copy = LedgerCodec.Read(bytes);
        Assert.Equal(s.Leases["L1"], copy.Leases["L1"]);
        Assert.Equal(s.Debts["D1"], copy.Debts["D1"]);
        Assert.Equal(s.Records["United Cities"], copy.Records["United Cities"]);
        Assert.Equal(s.Bookings, copy.Bookings);
        Assert.Equal(s.Guards, copy.Guards);
        Assert.Equal(12.5, copy.PendingReturns["L1"]);
        Assert.True(copy.Impound["I2"].Free);
        Assert.Equal("Katana", copy.Impound["I1"].Items[0].Name);
        Assert.Equal(70.5f, copy.Impound["I1"].Items[0].Quality);
        Assert.Equal(s.Impound["I1"].ExpiresAt, copy.Impound["I1"].ExpiresAt);
        Assert.Equal(["c:1.2", "c:3.4"], copy.Visit!.Targets);
        Assert.Equal(VisitStage.Beating, copy.Visit.Stage);
        Assert.Equal(VisitOutcome.CollectorsWon, copy.Visit.Outcome);
        Assert.Equal(-2.5f, copy.Visit.FromZ);
        Assert.Equal(s.Income.Weeks, copy.Income.Weeks);
        Assert.Equal(s.Income.WeeklyMedian(), copy.Income.WeeklyMedian());
        Assert.Equal(7, copy.NextId);
        Assert.Equal(199, copy.LastHour);
        Assert.Equal(bytes, LedgerCodec.Write(copy));
    }

    [Fact]
    public void AnEmptyLedgerRoundTrips()
    {
        var copy = LedgerCodec.Read(LedgerCodec.Write(new LedgerState()));
        Assert.Empty(copy.Leases);
        Assert.Null(copy.Visit);
        Assert.Null(copy.Income.WeeklyMedian());
    }

    [Fact]
    public void ANewerFormatIsRefused() =>
        Assert.Throws<NotSupportedException>(() => LedgerCodec.Read(new[] { (byte)(LedgerCodec.Format + 1) }));

    [Fact]
    public void CutOffDataThrowsForTheGlueToCatch() =>
        Assert.ThrowsAny<Exception>(() => LedgerCodec.Read(LedgerCodec.Write(new LedgerState())[..5]));
}

public class HitCapTests
{
    [Fact]
    public void ASmallHitIsLeftAlone() => Assert.Equal((10f, 2f, false), HitCap.Cap(health: 50, maxHp: 50, blunt: 10, extra: 2));

    [Fact]
    public void AHitThatWouldDestroyThePartIsScaledToLeaveItAboveTheDestroyedPoint()
    {
        var (blunt, extra, capped) = HitCap.Cap(health: 10, maxHp: 50, blunt: 100, extra: 0);
        Assert.True(capped);
        Assert.True(10 - blunt > -50);                 // the part stays above -MaxHp
        Assert.Equal(0, extra);
    }

    [Fact]
    public void APartAlreadyAtTheEdgeTakesNothing() => Assert.Equal(0f, HitCap.Cap(health: -49, maxHp: 50, blunt: 30, extra: 5).Blunt);
}
