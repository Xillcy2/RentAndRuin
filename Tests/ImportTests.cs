using RentAndRuin.Core;
using static RentAndRuin.Tests.LeaseMachinePayingTests;

namespace RentAndRuin.Tests;

/// <summary>What an imported save needs (0.2.1): the ledger read back from the save's own mod file, leases whose houses stayed behind ended, and
/// tenants found again by name.</summary>
public class ImportTests
{
    static readonly RentRules R = new();

    // ---------------------------------------------------------------- the save's mod file

    [Fact]
    public void TheLedgerComesBackOutOfTheModFile()
    {
        var s = new LedgerState();
        var lease = NewLease();
        s.Leases[lease.Id] = lease;
        s.Impound["I2"] = Impound.Open("I2", lease.Id, "United Cities", 7, 100, [new ImpoundedItem("item-1", 3, 0.8f, 120)], R);
        var file = ModSidecar.Write([("other system", [1, 2, 3]), ("rentandruin", LedgerCodec.Write(s))]);

        var back = LedgerCodec.Read(ModSidecar.Entry(file, "rentandruin")!);
        Assert.Equal(lease, back.Leases[lease.Id]);
        Assert.Equal("item-1", back.Impound["I2"].Items.Single().RecordId);
        Assert.Equal(3, back.Impound["I2"].Items.Single().Quantity);
    }

    [Fact]
    public void AFileWithoutTheEntryGivesNothing() =>
        Assert.Null(ModSidecar.Entry(ModSidecar.Write([("other system", [9])]), "rentandruin"));

    [Fact]
    public void AnEmptyFileOfEntriesGivesNothing() => Assert.Null(ModSidecar.Entry(ModSidecar.Write([]), "rentandruin"));

    [Fact]
    public void JunkIsRefused()
    {
        Assert.Throws<InvalidDataException>(() => ModSidecar.Entry([1, 2, 3, 4, 5, 6, 7, 8], "rentandruin"));
        Assert.Throws<InvalidDataException>(() => ModSidecar.Entry([], "rentandruin"));
    }

    [Fact]
    public void ACutFileIsRefused()
    {
        var file = ModSidecar.Write([("rentandruin", new byte[100])]);
        Assert.Throws<InvalidDataException>(() => ModSidecar.Entry(file[..^10], "rentandruin"));
    }

    [Fact]
    public void AnotherFormatIsRefused()
    {
        var file = ModSidecar.Write([("rentandruin", [1])]);
        file[4] = 2;   // the format int32 after the magic
        Assert.Throws<InvalidDataException>(() => ModSidecar.Entry(file, "rentandruin"));
    }

    [Fact]
    public void TheFileMatchesTheGamesLayout()
    {
        // magic "MTMD", format 1, one entry: name "ab" (7-bit length 2), length 1, data 0x2A (Meitou docs/formats/save.md "Mod data")
        byte[] expected = [0x4D, 0x54, 0x4D, 0x44, 1, 0, 0, 0, 1, 0, 0, 0, 2, (byte)'a', (byte)'b', 1, 0, 0, 0, 0x2A];
        Assert.Equal(expected, ModSidecar.Write([("ab", [0x2A])]));
    }

    // ---------------------------------------------------------------- a house the import left behind

    [Fact]
    public void ALeaseInGoodStandingEndsAndTheDepositComesBack()
    {
        var (l, a) = LeaseMachine.LeftBehind(NewLease());
        Assert.Equal(LeaseState.Ended, l.State);
        Assert.Contains(new Refund(923), a);
        Assert.Contains(new Notify(NoticeKind.LeftBehind, 923), a);
        Assert.DoesNotContain(a, x => x is ReturnHouse or OpenDebt or Charge);
    }

    [Fact]
    public void ALateLeaseIsPaidFromTheDepositAndTheRestBecomesADebt()
    {
        var late = LeaseMachine.Step(LeaseMachine.Step(NewLease(), 168, 0, R).Item1, 180, 0, R).Item1;
        Assert.True(late.Arrears > late.Deposit);
        var (l, a) = LeaseMachine.LeftBehind(late);
        Assert.Equal(LeaseState.Ended, l.State);
        Assert.Equal(0, l.Arrears);
        Assert.Contains(new OpenDebt(late.Arrears - late.Deposit), a);
        Assert.Contains(new Notify(NoticeKind.LeftBehind, 0), a);
        Assert.DoesNotContain(a, x => x is Refund or ReturnHouse);
    }

    [Fact]
    public void AnEndedLeaseStaysAsItIs()
    {
        var ended = LeaseMachine.MoveOut(NewLease(), 10).Item1;
        var (l, a) = LeaseMachine.LeftBehind(ended);
        Assert.Equal(ended, l);
        Assert.Empty(a);
    }

    // ---------------------------------------------------------------- tenants

    [Fact]
    public void TheSavedIdStaysWhenItStillNamesTheTenant() =>
        Assert.Equal("4.1", TenantMatch.Pick("4.1", "Beep", [("0.1", "Ruka"), ("4.1", "Beep")]));

    [Fact]
    public void ANewIdIsFoundByName() =>
        Assert.Equal("2.1", TenantMatch.Pick("57.3", "Beep", [("0.1", "Ruka"), ("2.1", "Beep")]));

    [Fact]
    public void AnIdThatNowNamesSomeoneElseIsCorrected() =>
        Assert.Equal("2.1", TenantMatch.Pick("0.1", "Beep", [("0.1", "Ruka"), ("2.1", "Beep")]));

    [Fact]
    public void NobodyOfThatNameKeepsTheSavedId() =>
        Assert.Equal("57.3", TenantMatch.Pick("57.3", "Beep", [("0.1", "Ruka")]));

    [Fact]
    public void NoNameKeepsTheSavedId() => Assert.Equal("57.3", TenantMatch.Pick("57.3", "", [("0.1", "Ruka")]));

    [Fact]
    public void OfTwoWithTheNameTheSavedOneWinsElseTheFirst()
    {
        Assert.Equal("5.1", TenantMatch.Pick("5.1", "Beep", [("2.1", "Beep"), ("5.1", "Beep")]));
        Assert.Equal("2.1", TenantMatch.Pick("9.9", "Beep", [("2.1", "Beep"), ("5.1", "Beep")]));
    }
}
