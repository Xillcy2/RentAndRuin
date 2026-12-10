using RentAndRuin.Core;
using static RentAndRuin.Tests.LeaseMachinePayingTests;

namespace RentAndRuin.Tests;

public class LeaseMachinePayingTests
{
    internal static Lease NewLease(double start = 0) => LeaseMachine.Sign("L1", "12.3:4", site: 7, faction: "United Cities",
        tenant: "c:1.2", new RentQuote(923, 923, 168, 923), now: start, new RentRules());

    [Fact]
    public void SigningChargesDepositAndFirstPeriod()
    {
        var (lease, actions) = LeaseMachine.SignWithActions(NewLease());
        Assert.Contains(new Charge(1_846, ChargeReason.Signing), actions);
        Assert.Equal(168, lease.DueAt);
        Assert.Equal(LeaseState.Current, lease.State);
        Assert.Equal(double.MaxValue, lease.StateUntil);
    }

    [Fact]
    public void WarnsOnceADayBefore()
    {
        var l = NewLease();
        var (l2, a) = LeaseMachine.Step(l, now: 145, purse: 0, new RentRules());
        Assert.Contains(a, x => x is Notify { Kind: NoticeKind.DueSoon });
        var (_, a2) = LeaseMachine.Step(l2, now: 146, purse: 0, new RentRules());
        Assert.DoesNotContain(a2, x => x is Notify { Kind: NoticeKind.DueSoon });
    }

    [Fact]
    public void ADailyLeaseWarnsSixHoursBeforeNotAllDay()
    {
        var l = LeaseMachine.Sign("L1", "b", 1, "f", "t", new RentQuote(100, 100, 24, 600), 0, new RentRules { Cadence = Cadence.Daily });
        var r = new RentRules { Cadence = Cadence.Daily };
        Assert.DoesNotContain(LeaseMachine.Step(l, 10, 0, r).Item2, x => x is Notify { Kind: NoticeKind.DueSoon });
        Assert.Contains(LeaseMachine.Step(l, 18, 0, r).Item2, x => x is Notify { Kind: NoticeKind.DueSoon });
    }

    [Fact]
    public void AutoPaysOnTheDueHour()
    {
        var (l, a) = LeaseMachine.Step(NewLease(), now: 168, purse: 5_000, new RentRules());
        Assert.Contains(new Charge(923, ChargeReason.Rent), a);
        Assert.Equal(336, l.DueAt);
        Assert.Equal(LeaseState.Current, l.State);
        Assert.Contains(new RecordChange(OnTime: true, Defaulted: false), a);
    }

    [Fact]
    public void CatchUpPaysEachPeriodOnceAndNotifiesOnce()
    {
        var (l, a) = LeaseMachine.Step(NewLease(), now: 168 * 3 + 1, purse: 10_000, new RentRules());
        Assert.Equal(3, a.Count(x => x is Charge { Reason: ChargeReason.Rent }));
        Assert.Single(a, x => x is Notify { Kind: NoticeKind.Paid });
        Assert.Equal(923 * 3, a.OfType<Notify>().Single(n => n.Kind == NoticeKind.Paid).Amount);
        Assert.Equal(168 * 4, l.DueAt);
    }

    [Fact]
    public void CatchUpStopsWhenThePurseRunsOut()
    {
        var (l, a) = LeaseMachine.Step(NewLease(), now: 168 * 3 + 1, purse: 2_000, new RentRules());
        Assert.Equal(2, a.Count(x => x is Charge { Reason: ChargeReason.Rent }));
        Assert.Equal(LeaseState.Overdue, l.State);
        Assert.Equal(923, l.Arrears);
    }

    [Fact]
    public void NoAutoPayLeavesItOverdue()
    {
        var (l, a) = LeaseMachine.Step(NewLease(), 168, 5_000, new RentRules { AutoPay = false });
        Assert.Equal(LeaseState.Overdue, l.State);
        Assert.Equal(923, l.Arrears);
        Assert.DoesNotContain(a, x => x is Charge);
    }

    [Fact]
    public void MoneyArrivingInTheGraceIsTakenByAutoPay()
    {
        var overdue = LeaseMachine.Step(NewLease(), 168, purse: 0, new RentRules()).Item1;
        var (l, a) = LeaseMachine.Step(overdue, 170, purse: 1_000, new RentRules());
        Assert.Equal(LeaseState.Current, l.State);
        Assert.Contains(new Charge(923, ChargeReason.Arrears), a);
    }
}

public class LeaseMachineLateTests
{
    static readonly RentRules R = new();

    static Lease Overdue() => LeaseMachine.Step(NewLease(), 168, purse: 0, R).Item1;

    [Fact]
    public void GraceEndsWithALateFeeAndADecisionWindow()
    {
        var (l, a) = LeaseMachine.Step(Overdue(), 180, 0, R);
        Assert.Equal(LeaseState.Late, l.State);
        Assert.Equal(923 + 92, l.Arrears);
        Assert.Equal(204, l.StateUntil);
        Assert.Contains(a, x => x is Notify { Kind: NoticeKind.Late });
    }

    [Fact]
    public void PayingArrearsMakesItCurrent()
    {
        var late = LeaseMachine.Step(Overdue(), 180, 0, R).Item1;
        var (l, a) = LeaseMachine.Pay(late, amount: 2_000, purse: 2_000);
        Assert.Equal(LeaseState.Current, l.State);
        Assert.Equal(0, l.Arrears);
        Assert.Contains(new Charge(1_015, ChargeReason.Arrears), a);
        Assert.Equal(336, l.DueAt);
    }

    [Fact]
    public void PartialPaymentLowersArrearsOnly()
    {
        var late = LeaseMachine.Step(Overdue(), 180, 0, R).Item1;
        var (l, _) = LeaseMachine.Pay(late, amount: 500, purse: 500);
        Assert.Equal(LeaseState.Late, l.State);
        Assert.Equal(515, l.Arrears);
    }

    [Fact]
    public void TwoExtensionsThenNoMore()
    {
        var l = LeaseMachine.Step(Overdue(), 180, 0, R).Item1;
        var (e1, a1) = LeaseMachine.Extend(l, now: 181, R);
        Assert.Equal(LeaseState.Extended, e1.State);
        Assert.Equal(181 + 72, e1.StateUntil);
        Assert.Equal(1_015 + 152, e1.Arrears);
        Assert.Contains(a1, x => x is Notify { Kind: NoticeKind.Extended });

        var back = LeaseMachine.Step(e1, 253, 0, R).Item1;
        Assert.Equal(LeaseState.Late, back.State);
        var e2 = LeaseMachine.Extend(back, 254, R).Item1;
        Assert.Equal(2, e2.ExtensionsUsed);
        Assert.Equal(0, LeaseMachine.ExtensionsLeft(e2, R));
        Assert.Null(LeaseMachine.ExtendOrNull(LeaseMachine.Step(e2, 254 + 72, 0, R).Item1, 330, R));
    }

    [Fact]
    public void SecondExtensionLapsingGivesTheNoticeDirectly()
    {
        var l = LeaseMachine.Step(Overdue(), 180, 0, R).Item1;
        l = LeaseMachine.Extend(l, 181, R).Item1;
        l = LeaseMachine.Step(l, 253, 0, R).Item1;
        l = LeaseMachine.Extend(l, 254, R).Item1;
        var (n, a) = LeaseMachine.Step(l, 326, 0, R);
        Assert.Equal(LeaseState.Notice, n.State);
        Assert.Equal(326 + 24, n.StateUntil);
        Assert.Contains(a, x => x is Notify { Kind: NoticeKind.NoticeGiven });
    }

    [Fact]
    public void DecisionWindowLapsingGivesTheNotice()
    {
        var late = LeaseMachine.Step(Overdue(), 180, 0, R).Item1;
        Assert.Equal(LeaseState.Notice, LeaseMachine.Step(late, 204, 0, R).Item1.State);
    }

    [Fact]
    public void EvictionKeepsTheDepositAndOpensADebtForTheRest()
    {
        var late = LeaseMachine.Step(Overdue(), 180, 0, R).Item1;
        var notice = LeaseMachine.Step(late, 204, 0, R).Item1;
        var (ev, a) = LeaseMachine.Step(notice, 228, 0, R);
        Assert.Equal(LeaseState.Evicted, ev.State);
        Assert.Contains(new ReturnHouse(Evicted: true), a);
        Assert.Contains(a, x => x is ImpoundContents);
        Assert.Contains(new OpenDebt(1_015 - 923), a);
        Assert.Contains(new RecordChange(OnTime: false, Defaulted: true), a);
    }

    [Fact]
    public void TheWholeSlideHappensInOneLongStep()
    {
        // A fast-forward from the first missed due date straight past the eviction, with no money.
        var (ev, a) = LeaseMachine.Step(NewLease(), 1_000, 0, R);
        Assert.Equal(LeaseState.Evicted, ev.State);
        Assert.Contains(a, x => x is ReturnHouse { Evicted: true });
        Assert.Single(a, x => x is OpenDebt);
    }

    [Fact]
    public void RentKeepsAccruingWhileLate()
    {
        var l = LeaseMachine.Step(Overdue(), 180, 0, R).Item1;
        l = LeaseMachine.Extend(l, 181, R).Item1;
        l = LeaseMachine.Step(l, 253, 0, R).Item1;
        l = LeaseMachine.Extend(l, 254, R).Item1;
        Assert.Equal(923 + 92 + 152 + 175, l.Arrears);
        l = LeaseMachine.Step(l, 326, 0, R).Item1;
        l = LeaseMachine.Step(l, 340, 0, R).Item1;
        Assert.Equal(923 + 92 + 152 + 175 + 923, l.Arrears);
    }

    [Fact]
    public void MovingOutWithADepositThatCoversItCreatesNoDebt()
    {
        var (l, a) = LeaseMachine.MoveOut(Overdue(), now: 170);
        Assert.Equal(LeaseState.Ended, l.State);
        Assert.Contains(new ReturnHouse(Evicted: false), a);
        Assert.DoesNotContain(a, x => x is OpenDebt);
        Assert.DoesNotContain(a, x => x is Refund);
    }

    [Fact]
    public void MovingOutWhenCurrentRefundsTheDeposit()
    {
        var (_, a) = LeaseMachine.MoveOut(NewLease(), now: 10);
        Assert.Contains(new Refund(923), a);
    }

    [Fact]
    public void MovingOutDeepInArrearsOpensADebt()
    {
        var late = LeaseMachine.Step(Overdue(), 180, 0, R).Item1;
        var (_, a) = LeaseMachine.MoveOut(late, 190);
        Assert.Contains(new OpenDebt(1_015 - 923), a);
    }

    [Fact]
    public void EndedLeasesDoNothing()
    {
        var ended = LeaseMachine.MoveOut(NewLease(), 10).Item1;
        Assert.Empty(LeaseMachine.Step(ended, 10_000, 0, R).Item2);
        Assert.Empty(LeaseMachine.Pay(ended, 100, 100).Item2);
        Assert.Null(LeaseMachine.ExtendOrNull(ended, 20, R));
    }
}

public class LeaseExtrasTests
{
    static readonly RentRules R = new();

    [Fact]
    public void ARentHolidaySkipsDueDatesWithoutDebt()
    {
        var l = LeaseMachine.Holiday(NewLease(), until: 400);
        var (h, a) = LeaseMachine.Step(l, 400, purse: 0, R);
        Assert.Equal(LeaseState.Current, h.State);
        Assert.Equal(0, h.Arrears);
        Assert.Equal(504, h.DueAt);
        Assert.Contains(a, x => x is Notify { Kind: NoticeKind.Holiday, Amount: 923 * 2 });
        Assert.DoesNotContain(a, x => x is Charge);
    }

    [Fact]
    public void RentToOwnEndsTheLeaseWhenEquityReachesThePrice()
    {
        var r = R with { EquityShare = 0.5 };
        var l = NewLease() with { HousePrice = 900 };   // two half-payments of 923 = 924 >= 900
        var (paid, a) = LeaseMachine.Step(l, 168, purse: 100_000, r);
        Assert.Equal(462, paid.Equity);                         // half of 923
        Assert.DoesNotContain(a, x => x is KeepHouse);
        var (owned, a2) = LeaseMachine.Step(paid, 336, purse: 100_000, r);
        Assert.Equal(LeaseState.Owned, owned.State);
        Assert.Contains(a2, x => x is KeepHouse);
        Assert.Contains(a2, x => x is Notify { Kind: NoticeKind.Owned });
    }

    [Fact]
    public void RentToOwnIsOffByDefault() =>
        Assert.Equal(0, LeaseMachine.Step(NewLease() with { HousePrice = 1_000 }, 168, 100_000, R).Item1.Equity);

    [Fact]
    public void AHostileNewOwnerVoidsTheLeaseAFriendlyOneTakesItOver()
    {
        var lease = NewLease() with { TownFaction = "United Cities" };
        var (v, a) = LeaseMachine.RegimeChange(lease, "Shek Kingdom", hostile: true);
        Assert.Equal(LeaseState.Void, v.State);
        Assert.Contains(a, x => x is Notify { Kind: NoticeKind.Voided });
        var (m, _) = LeaseMachine.RegimeChange(lease, "Traders Guild", hostile: false);
        Assert.Equal("Traders Guild", m.Creditor);
        Assert.Equal("Traders Guild", m.TownFaction);
        Assert.Equal(LeaseState.Current, m.State);
    }

    [Fact]
    public void AHouseOwnedByAnotherFactionThanItsTownStaysWithItsOwner()
    {
        // The house belongs to a minor faction inside a United Cities town: nothing changed hands, so the landlord stays.
        var lease = NewLease() with { Creditor = "Minor Faction", TownFaction = "United Cities" };
        var (same, a) = LeaseMachine.RegimeChange(lease, "United Cities", hostile: false);
        Assert.Same(lease, same);
        Assert.Empty(a);
    }
}
