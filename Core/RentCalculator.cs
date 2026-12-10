namespace RentAndRuin.Core;

/// <summary>The kind of placed town a house stands in (the engine's TownType for the three kinds that sell houses).</summary>
public enum TownKind { Town, Village, Outpost }

/// <summary>Multipliers on the static rent (report 5.1). 1 = no change.</summary>
public sealed record RentFactors(double Town = 1, double Standing = 1, double Economy = 1, double DepositMultiple = 1)
{
    public static readonly RentFactors None = new();
}

/// <summary>A price quoted for one lease: per period, the deposit, the period length, and the static weekly rent it came from.</summary>
public sealed record RentQuote(long PerPeriod, long Deposit, double PeriodHours, long StaticWeekly)
{
    /// <summary>What signing takes from the purse: the deposit and the first period.</summary>
    public long ToSign => Deposit + PerPeriod;
}

public static class RentCalculator
{
    public const double MinEconomy = 0.25, MaxEconomy = 4;

    /// <summary>
    /// Rent for a house the engine prices at <paramref name="housePrice"/> (FixtureRegistry.SalePrice). <paramref name="weeklyIncome"/> is the player's
    /// median weekly income (IncomeTracker), null when unknown; it only lowers the rent, never below FloorShare of the static rent.
    /// </summary>
    public static RentQuote Quote(long housePrice, RentFactors f, RentRules r, double? weeklyIncome = null)
    {
        double staticWeekly = Math.Max(0, housePrice) / r.PaybackWeeks;
        double economy = r.Adaptation == Adaptation.Off ? 1 : Math.Clamp(f.Economy, MinEconomy, MaxEconomy);
        double weekly = staticWeekly * f.Town * f.Standing * economy;
        if (r.Adaptation == Adaptation.ModListAndIncome && weeklyIncome is { } income && income >= 0)
            weekly = Math.Max(Math.Min(weekly, r.AffordShare * income), r.FloorShare * staticWeekly);

        double perPeriod = r.Cadence == Cadence.Weekly ? weekly : weekly / 7 * (1 + r.DailyPremium);
        long rent = Math.Max(1, Round(perPeriod));
        long deposit = Math.Max(1, Round(rent * Math.Clamp(f.DepositMultiple, 1, 2)));
        return new RentQuote(rent, deposit, r.PeriodHours, Round(staticWeekly));
    }

    /// <summary>
    /// Town factor (report 5.3): the town's kind, times how dear the town's market is (the engine's market factor, 1 = average; clamped 0.7-1.3).
    /// </summary>
    public static double TownFactor(TownKind kind, double market, RentRules r)
    {
        double k = kind switch { TownKind.Village => r.VillageFactor, TownKind.Outpost => r.OutpostFactor, _ => 1 };
        double m = double.IsFinite(market) && market > 0 ? Math.Clamp(market, 0.7, 1.3) : 1;
        return k * m;
    }

    /// <summary>
    /// Standing factor (report 5.3): the relation with the owner faction (-100 to 100; 60 and above gives the full discount, -60 and below the full
    /// mark-up), and the long-streak discount from the tenant record.
    /// </summary>
    public static double StandingFactor(double relation, TenantRecord record, RentRules r)
    {
        double rel = double.IsFinite(relation) ? Math.Clamp(relation / 60, -1, 1) : 0;
        double f = 1 - r.RelationSpread * rel;
        if (r.StreakPeriods > 0 && record.OnTimeStreak >= r.StreakPeriods) f *= 1 - r.StreakDiscount;
        return f;
    }

    /// <summary>The deposit multiple from past defaults with the faction: +DefaultDepositRaise each, at most double.</summary>
    public static double DepositMultiple(TenantRecord record, RentRules r) => Math.Min(2, 1 + r.DefaultDepositRaise * record.Defaults);

    internal static long Round(double x) => (long)Math.Round(x, MidpointRounding.AwayFromZero);
}
