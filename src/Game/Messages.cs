using System.Globalization;
using RentAndRuin.Core;

namespace RentAndRuin.Game;

/// <summary>Every text the player reads, in one place, in plain words (no dashes, Kenshi's fonts draw plain ASCII).</summary>
internal static class Messages
{
    internal static string Cats(long n) => n.ToString("N0", CultureInfo.InvariantCulture) + " cats";

    internal static string Number(long n) => n.ToString("N0", CultureInfo.InvariantCulture);

    /// <summary>Game hours as "2 days 4 hours", "5 hours", "less than an hour".</summary>
    internal static string Span(double hours)
    {
        if (!double.IsFinite(hours) || hours < 1) return "less than an hour";
        long h = (long)Math.Round(hours);
        long d = h / 24, r = h % 24;
        if (d == 0) return r == 1 ? "1 hour" : $"{r} hours";
        string days = d == 1 ? "1 day" : $"{d} days";
        return r == 0 ? days : $"{days} {r} hour{(r == 1 ? "" : "s")}";
    }

    /// <summary>Short form for the money line: "2d 4h", "5h".</summary>
    internal static string Short(double hours)
    {
        if (!double.IsFinite(hours) || hours < 1) return "<1h";
        long h = (long)Math.Floor(hours);
        return h >= 24 ? $"{h / 24}d {h % 24}h" : $"{h}h";
    }

    static string House(Lease l) => $"the {(l.HouseName.Length > 0 ? l.HouseName : "house")}{(l.TownName.Length > 0 ? " in " + l.TownName : "")}";

    /// <summary>The lease notices worth a line in the Recap chronicle (Chronicle.cs): caption and weight, or null.</summary>
    internal static (string Caption, int Weight)? Moment(Lease l, Notify n) => n.Kind switch
    {
        NoticeKind.Evicted => ($"Evicted from {House(l)}.", 60),
        NoticeKind.Owned => ($"{Cap(House(l))} is paid off: it is yours for good.", 70),
        NoticeKind.Voided => ($"The lease on {House(l)} ended when the town changed hands.", 45),
        NoticeKind.MovedOut => ($"Moved out of {House(l)}.", 30),
        _ => null,
    };

    static string Cap(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];

    /// <summary>A new lease, for the Recap chronicle.</summary>
    internal static string RentedMoment(Lease l) => $"{(l.TenantName.Length > 0 ? l.TenantName : "Your squad")} rented {House(l)}.";

    internal static string For(Lease l, Notify n, string ledgerKey) => n.Kind switch
    {
        NoticeKind.DueSoon => $"Rent for {House(l)} is due in {Span(n.Hours)}: {Cats(n.Amount)}.",
        NoticeKind.Paid => $"Paid {Cats(n.Amount)} rent for {House(l)}.",
        NoticeKind.Overdue => $"Your rent for {House(l)} is overdue: {Cats(l.Arrears)}. You have {Span(n.Hours)} before a late fee.",
        NoticeKind.Late => $"Your rent for {House(l)} is late: {Cats(n.Amount)} owed, a late fee was added. Pay, ask for more time, or move out "
            + $"(ledger: {ledgerKey}). {Span(n.Hours)} to decide.",
        NoticeKind.Extended => $"The landlord gave you {Span(n.Hours)} more for {House(l)}. You now owe {Cats(n.Amount)}.",
        NoticeKind.NoticeGiven => $"Eviction notice: pay {Cats(n.Amount)} within {Span(n.Hours)} or lose {House(l)}.",
        NoticeKind.Evicted => n.Amount > 0
            ? $"You were evicted from {House(l)}. Your things went to the impound. The deposit did not cover what you owed: you owe {Cats(n.Amount)}, and collectors will come."
            : $"You were evicted from {House(l)}. Your things went to the impound. The deposit covered what you owed.",
        NoticeKind.MovedOut => n.Amount > 0 ? $"You moved out of {House(l)}. {Cats(n.Amount)} of your deposit came back." : $"You moved out of {House(l)}.",
        NoticeKind.Cleared => $"Your rent for {House(l)} is paid up.",
        NoticeKind.Holiday => $"No rent for {House(l)} while the town is in trouble ({Cats(n.Amount)} not charged).",
        NoticeKind.Owned => $"You paid {House(l)} off: it is yours now, no more rent.",
        NoticeKind.Voided => $"The town changed hands to people who will not deal with you: your lease of {House(l)} is void.",
        NoticeKind.Moved => $"{House(l)} has a new landlord now; your lease goes on as it was.",
        NoticeKind.LeftBehind => n.Amount > 0
            ? $"{Cap(House(l))} did not come with your imported game, so its lease is over. {Cats(n.Amount)} of your deposit came back."
            : $"{Cap(House(l))} did not come with your imported game, so its lease is over.",
        _ => "",
    };

    internal static string ImportedLeases(int kept, string ledgerKey) =>
        $"Your {(kept == 1 ? "lease" : $"{kept} leases")} came along with the import: rent is due as before (ledger: {ledgerKey}).";

    internal static string Signed(Lease l, long paid) =>
        $"You rent {House(l)} now: {Cats(l.Rent)} a {(l.PeriodHours >= 168 ? "week" : "day")}, first due in {Span(l.PeriodHours)}. Paid {Cats(paid)} (deposit and the first {(l.PeriodHours >= 168 ? "week" : "day")}).";

    internal static string CantAfford(long need) => $"You can't afford that: renting it takes {Cats(need)} (deposit and the first period).";

    internal static string NotForRent(string why) => $"Not for rent: {why}.";

    internal static string DebtOpened(Debt d, string faction, double days) =>
        $"You owe the {faction} {Cats(d.Balance)}. Collectors will come in {Span(days * 24)} unless you pay.";

    internal static string DebtPaid(string faction, long paid, long left) =>
        left > 0 ? $"Paid {Cats(paid)} to the {faction}. Still owed: {Cats(left)}." : $"Paid {Cats(paid)} to the {faction}. Your debt is cleared.";

    internal static string VisitSpared(string faction) => $"The {faction}'s collectors stay away this week: you paid this week's share.";

    internal static string CollectorsComing(string faction, string tenant) => $"Debt collectors of the {faction} are coming for {tenant}.";

    internal static string TenantAbsent(string faction) => $"The {faction}'s collectors could not find you this week. Interest still runs.";

    internal static string CollectedBark(long cats) => cats > 0 ? $"That's {Cats(cats)} off what you owe. Same time next week." : "Same time next week.";

    internal static string Collected(string faction, long money, int goods, long credited, long left) =>
        $"The collectors took {Cats(money)}{(goods > 0 ? $" and {goods} of your things" : "")} ({Cats(credited)} off the debt). Still owed to the {faction}: {Cats(left)}.";

    internal static string CollectorsBeaten(string faction, long balance) =>
        $"You beat the {faction}'s collectors. A collection fee was added: you owe {Cats(balance)}. Next week they bring more people.";

    internal static string PatchedUp => "The collectors patched up the people they beat. Dead people don't pay.";

    internal static string Escalated(string faction, long bounty) =>
        $"The {faction} gave up on collecting: there is a bounty of {Cats(bounty)} on you now. Pay it to the law or serve the time.";

    internal static string Blacklisted(string faction) => $"The {faction} gave up on collecting: they will never rent to you again.";

    internal static string SettledByLaw(string faction) => $"The {faction} law settled your debt: it is cleared.";

    internal static string WrittenOff(string faction) => $"The {faction} wrote off your debt. They will never rent to you again.";

    internal static string Impounded(string town, int stacks, long fee, double days) =>
        $"{stacks} of your things are in the {town} impound. Get them back for {Cats(fee)} within {Span(days * 24)}, in the town.";

    internal static string ImpoundSold(string town, long proceeds) => $"The {town} landlord sold your impounded things for {Cats(proceeds)}, off your debt.";

    internal static string ImpoundBack(int stacks) => $"You got {stacks} of your things back from the impound.";

    internal static string LoanTaken(long amount, long owed) => $"The Traders Guild lent you {Cats(amount)}. You owe {Cats(owed)}; pay it back in the ledger or to their collectors.";

    internal static string Garnished(string faction, long cats) => $"The {faction} took {Cats(cats)} of your earnings against your debt.";

    internal static string Booked(string inn, int beds, long paid, double hours) =>
        $"Booked {beds} bed{(beds == 1 ? "" : "s")} at {inn} for {Span(hours)}: {Cats(paid)}.";

    internal static string DebtMovedTo(string name) => $"Your tenant is gone: the collectors will come for {name} now.";
}
