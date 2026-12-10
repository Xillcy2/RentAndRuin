namespace RentAndRuin.Core;

/// <summary>One impounded stack: the item record, how many, its quality, and its value at the town's selling price when impounded.</summary>
public sealed record ImpoundedItem(string RecordId, int Quantity, float Quality, long Value)
{
    public string Name { get; init; } = "";
}

/// <summary>The player's things taken from an evicted house (report 7.1), held by the creditor's town until bought back or sold.</summary>
public sealed record ImpoundLot
{
    public required string Id { get; init; }
    public required string Lease { get; init; }
    public required string Creditor { get; init; }
    public required int Town { get; init; }
    public string TownName { get; init; } = "";
    public required double OpenedAt { get; init; }
    public required double ExpiresAt { get; init; }
    public required IReadOnlyList<ImpoundedItem> Items { get; init; }
    /// <summary>Bought back or sold: nothing left to claim.</summary>
    public bool Closed { get; init; }
    /// <summary>Left behind when moving out: stored free, never sold.</summary>
    public bool Free { get; init; }

    public long Value => Items.Sum(i => i.Value);
}

public static class Impound
{
    public static ImpoundLot Open(string id, string lease, string creditor, int town, double now, IReadOnlyList<ImpoundedItem> items, RentRules r) =>
        new() { Id = id, Lease = lease, Creditor = creditor, Town = town, OpenedAt = now, ExpiresAt = now + r.ImpoundDays * 24, Items = items };

    /// <summary>The fee to get everything back: a share of its value (at least one cat when there is anything).</summary>
    public static long BuyBackPrice(ImpoundLot lot, RentRules r) =>
        lot.Items.Count == 0 || lot.Free ? 0 : Math.Max(1, (long)Math.Round(lot.Value * r.ImpoundFeeRate, MidpointRounding.AwayFromZero));

    public static bool Expired(ImpoundLot lot, double now) => !lot.Closed && !lot.Free && now >= lot.ExpiresAt;

    /// <summary>What selling the lot brings at the town's buying price (the glue passes the price per stack; the mod list's loot fractions apply).</summary>
    public static long SaleProceeds(ImpoundLot lot, Func<ImpoundedItem, long> buyingPrice) => lot.Items.Sum(i => Math.Max(0, buyingPrice(i)));
}

/// <summary>Inn beds by the week (report 4, M4 task 4.1): a week for the price of LodgingPaidNights nights, per bed.</summary>
public static class Lodging
{
    public const double WeekHours = 168;

    public static long WeekPrice(long nightlyPerBed, int beds, RentRules r) =>
        nightlyPerBed <= 0 || beds <= 0 ? 0 : (long)Math.Round(nightlyPerBed * r.LodgingPaidNights * beds, MidpointRounding.AwayFromZero);
}

/// <summary>An inn booking: the inn's building key, the beds held, and until when.</summary>
public sealed record Booking(string Building, string InnName, int Beds, long Paid, double Until);

/// <summary>Named sets of rules (report 10 #15, M4 task 4.4). Custom = whatever the settings say.</summary>
public enum Preset { Custom, Relaxed, Standard, Harsh, Hardcore }

public static class Presets
{
    /// <summary>The rules of a preset, or <paramref name="custom"/> for Custom.</summary>
    public static RentRules Apply(Preset p, RentRules custom) => p switch
    {
        Preset.Relaxed => custom with
        {
            AutoPay = true, ExtensionsPerMiss = 3, GraceHours = 24, LateFeeRate = 0.05, InterestPerWeek = 0.02, Collectors = false,
            Escalation = Escalation.Off, CollectorsMayKill = false,
        },
        Preset.Standard => new RentRules() with
        {
            PaybackWeeks = custom.PaybackWeeks, Adaptation = custom.Adaptation, Blend = custom.Blend, EquityShare = custom.EquityShare,
            Loans = custom.Loans, GarnishShare = custom.GarnishShare,
        },
        Preset.Harsh => custom with
        {
            Cadence = Cadence.Daily, ExtensionsPerMiss = 1, GraceHours = 6, LateFeeRate = 0.15, InstallmentSparesBeating = false, Collectors = true,
            InterestPerWeek = 0.08, Escalation = Escalation.Bounty, EscalateAfterVisits = 3, CollectorsMayKill = false,
        },
        Preset.Hardcore => custom with
        {
            Cadence = Cadence.Daily, AutoPay = false, ExtensionsPerMiss = 0, GraceHours = 6, LateFeeRate = 0.20, InstallmentSparesBeating = false,
            Collectors = true, InterestPerWeek = 0.10, InterestCapMultiple = 3, Escalation = Escalation.Bounty, EscalateAfterVisits = 2,
            CollectorsMayKill = true, StripWornGear = true,
        },
        _ => custom,
    };
}
