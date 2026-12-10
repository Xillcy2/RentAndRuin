namespace RentAndRuin.Core;

/// <summary>How often rent falls due.</summary>
public enum Cadence { Daily, Weekly }

/// <summary>What the rent reads besides the house price (report 5.2).</summary>
public enum Adaptation { Off, ModList, ModListAndIncome }

/// <summary>What happens after too many failed collector visits (report 9.3).</summary>
public enum Escalation { Off, Bounty, Blacklist }

/// <summary>
/// Every number the rules read. Defaults = the recommendations of report section 14 (the owner has not answered yet; plan 0.1 lists them).
/// The settings page builds one of these; <see cref="Presets"/> builds the four named sets.
/// </summary>
public sealed record RentRules
{
    // ---- price (report 5) ----
    public Cadence Cadence { get; init; } = Cadence.Weekly;
    /// <summary>Weeks of rent that add up to the house's price.</summary>
    public double PaybackWeeks { get; init; } = 26;
    /// <summary>Daily rent costs this much more than a seventh of the weekly.</summary>
    public double DailyPremium { get; init; } = 0.15;
    public Adaptation Adaptation { get; init; } = Adaptation.ModListAndIncome;
    /// <summary>0 = keep the mod list's house prices as they are; 1 = renting feels as in vanilla relative to income.</summary>
    public double Blend { get; init; } = 0.5;
    /// <summary>The income signal lowers a rent above this share of a week's income...</summary>
    public double AffordShare { get; init; } = 0.25;
    /// <summary>...but never below this share of the static rent.</summary>
    public double FloorShare { get; init; } = 0.25;
    public double VillageFactor { get; init; } = 0.85;
    public double OutpostFactor { get; init; } = 0.75;
    /// <summary>Rent at the best relation is (1 - this); at the worst (1 + this).</summary>
    public double RelationSpread { get; init; } = 0.15;
    /// <summary>Periods paid on time in a row with a faction (and its allies) that earn the long-streak discount.</summary>
    public int StreakPeriods { get; init; } = 8;
    public double StreakDiscount { get; init; } = 0.10;
    /// <summary>Each past eviction or unpaid debt with the faction raises the deposit by this much (capped at double).</summary>
    public double DefaultDepositRaise { get; init; } = 0.25;

    // ---- paying (report 6) ----
    public bool AutoPay { get; init; } = true;
    public double WarnHoursBefore { get; init; } = 24;
    public double GraceHours { get; init; } = 12;
    public double LateFeeRate { get; init; } = 0.10;
    /// <summary>Hours to decide (pay, ask for more time, move out) once rent is late.</summary>
    public double DecideHours { get; init; } = 24;
    public int ExtensionsPerMiss { get; init; } = 2;
    public double WeeklyExtensionHours { get; init; } = 72;
    public double DailyExtensionHours { get; init; } = 24;
    public double ExtensionFeeRate { get; init; } = 0.15;
    /// <summary>Periods paid in full in a row that give the extensions back.</summary>
    public int CleanPeriodsToResetExtensions { get; init; } = 2;
    public double NoticeHours { get; init; } = 24;

    // ---- eviction and the impound (report 7) ----
    public double ImpoundDays { get; init; } = 14;
    public double ImpoundFeeRate { get; init; } = 0.10;

    // ---- the debt (report 8) ----
    public double InterestPerWeek { get; init; } = 0.05;
    public double InterestCapMultiple { get; init; } = 2.0;
    public double InstallmentShare { get; init; } = 0.20;
    public bool InstallmentSparesBeating { get; init; } = true;
    /// <summary>After this many weeks of collection a debt is written off (0 = never), leaving a blacklist.</summary>
    public double WriteOffWeeks { get; init; } = 0;

    // ---- the collectors (report 9) ----
    public bool Collectors { get; init; } = true;
    public double VisitEveryDays { get; init; } = 7;
    public Escalation Escalation { get; init; } = Escalation.Bounty;
    public int EscalateAfterVisits { get; init; } = 5;
    public double CollectionFeeRate { get; init; } = 0.25;
    public double GuardHoursAfterVisit { get; init; } = 6;
    public bool CollectorsMayKill { get; init; } = false;
    /// <summary>Collectors may take worn gear too, not only what is carried.</summary>
    public bool StripWornGear { get; init; } = false;
    /// <summary>Only the tenant and whoever steps in (true), or anyone of the player's near the tenant (false).</summary>
    public bool OnlyTenantAndHelpers { get; init; } = true;

    // ---- extras (report 10; M4-M5) ----
    public bool RentHolidayAfterRaid { get; init; } = true;
    public double HolidayHours { get; init; } = 168;
    /// <summary>Rent-to-own: this share of every rent payment builds equity; 0 = off. At the house's price the house is yours.</summary>
    public double EquityShare { get; init; } = 0;
    public bool Loans { get; init; } = true;
    /// <summary>The largest loan, in weeks of the player's median income (at least <see cref="MinLoan"/>).</summary>
    public double LoanWeeksOfIncome { get; init; } = 4;
    public long MinLoan { get; init; } = 1_000;
    public long MaxLoan { get; init; } = 50_000;
    /// <summary>A loan's fee, added to the debt when taken.</summary>
    public double LoanFeeRate { get; init; } = 0.10;
    /// <summary>Share of every sale to a shop that goes to a creditor while a debt is open (0 = off).</summary>
    public double GarnishShare { get; init; } = 0;
    /// <summary>A week's lodging in an inn costs this many nights (and gives seven).</summary>
    public double LodgingPaidNights { get; init; } = 5;
    /// <summary>A bounty from escalation is the debt times this.</summary>
    public double BountyMultiple { get; init; } = 1.0;

    public double PeriodHours => Cadence == Cadence.Weekly ? 168 : 24;
    public double ExtensionHours => Cadence == Cadence.Weekly ? WeeklyExtensionHours : DailyExtensionHours;
    /// <summary>The "due soon" warning, never more than a quarter of the period (a daily lease would otherwise warn all day).</summary>
    public double WarnHours(double periodHours) => Math.Min(WarnHoursBefore, periodHours / 4);
}
