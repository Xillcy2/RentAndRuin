namespace RentAndRuin.Core;

/// <summary>The debt rules (report 8, 9.3): interest with a cap, installments, payments, visits, escalation and write-off; loans and garnishment.</summary>
public static class DebtBook
{
    const double Week = 168;

    public static Debt Open(string id, string creditor, string tenant, long amount, double now, RentRules r, DebtKind kind = DebtKind.Rent,
        string lease = "") => new()
    {
        Id = id, Kind = kind, Creditor = creditor, Tenant = tenant, Lease = lease, Principal = amount, Balance = amount, OpenedAt = now,
        NextInterestAt = now + Week, NextVisitAt = now + r.VisitEveryDays * 24,
    };

    /// <summary>The most the balance may reach through interest and fees: a multiple of the principal.</summary>
    public static long Cap(Debt d, RentRules r) => Math.Max(d.Principal, Round(d.Principal * r.InterestCapMultiple));

    /// <summary>Weekly interest up to now, each week once, never above the cap.</summary>
    public static Debt Accrue(Debt d, double now, RentRules r)
    {
        for (int i = 0; i < 520 && d.Open && now >= d.NextInterestAt; i++)
            d = d with
            {
                Balance = Math.Min(Cap(d, r), d.Balance + Round(d.Balance * r.InterestPerWeek)), NextInterestAt = d.NextInterestAt + Week,
            };
        return d;
    }

    /// <summary>The week's installment: a share of the balance, at least one cat, never more than the balance.</summary>
    public static long Installment(Debt d, RentRules r) => Math.Min(Math.Max(1, d.Balance), Math.Max(1, Round(d.Balance * r.InstallmentShare)));

    public static (Debt, long Paid) Pay(Debt d, long amount)
    {
        long paid = Math.Clamp(amount, 0, Math.Max(0, d.Balance));
        return (d with { Balance = d.Balance - paid, PaidSinceVisit = d.PaidSinceVisit + paid, TotalPaid = d.TotalPaid + paid }, paid);
    }

    /// <summary>Whether this week's visit is spared because the installment was already paid since the last one (from the ledger).</summary>
    public static bool PaidAhead(Debt d, RentRules r) => r.InstallmentSparesBeating && d.PaidSinceVisit >= Installment(d with { Balance = d.Balance + d.PaidSinceVisit }, r);

    public static Debt AfterVisit(Debt d, VisitOutcome o, double now, RentRules r)
    {
        var next = d with { NextVisitAt = now + r.VisitEveryDays * 24, PaidSinceVisit = 0, Visits = d.Visits + (o == VisitOutcome.Skipped ? 0 : 1) };
        return o switch
        {
            VisitOutcome.CollectorsBeaten => next with
            {
                Balance = Math.Min(Cap(d, r), d.Balance + Round(d.Balance * r.CollectionFeeRate)),
                Tier = Math.Min(3, d.Tier + 1), FailedVisits = d.FailedVisits + 1,
            },
            VisitOutcome.TenantAbsent => next with { FailedVisits = d.FailedVisits + 1 },
            _ => next,
        };
    }

    /// <summary>A visit that could not happen (the crew could not reach the tenant, or the game was loaded mid-visit): tomorrow instead.</summary>
    public static Debt Retry(Debt d, double now) => d with { NextVisitAt = now + 24 };

    public static bool ShouldEscalate(Debt d, RentRules r) =>
        r.Escalation != Escalation.Off && r.EscalateAfterVisits > 0 && d.FailedVisits >= r.EscalateAfterVisits && !d.Escalated && d.Open;

    public static Debt Escalate(Debt d) => d with { Escalated = true };

    /// <summary>Written off after WriteOffWeeks of collection (0 = never): nothing more is owed, the creditor blacklists the player.</summary>
    public static bool ShouldWriteOff(Debt d, double now, RentRules r) => r.WriteOffWeeks > 0 && d.Open && now - d.OpenedAt >= r.WriteOffWeeks * Week;

    public static Debt WriteOff(Debt d) => d with { WrittenOff = true };

    /// <summary>The tenant died or left: the debt follows the next character the collectors can come for.</summary>
    public static Debt NewTenant(Debt d, string tenant, string name) => d with { Tenant = tenant, TenantName = name };

    /// <summary>Garnishment (report 10 #7): the creditor's share of a sale of <paramref name="sale"/> cats, never more than the balance.</summary>
    public static long Garnish(Debt d, long sale, RentRules r) =>
        r.GarnishShare <= 0 || !d.Open || sale <= 0 ? 0 : Math.Min(d.Balance, Round(sale * r.GarnishShare));

    static long Round(double x) => (long)Math.Round(x, MidpointRounding.AwayFromZero);
}

/// <summary>Loans from the Traders Guild (report 10 #2, M5 task 5.2): the same debt book and collectors.</summary>
public static class Loans
{
    /// <summary>The largest loan: weeks of median income, between MinLoan and MaxLoan; MinLoan with no income history. 0 when loans are off.</summary>
    public static long Offer(double? weeklyIncome, long openDebts, RentRules r)
    {
        if (!r.Loans) return 0;
        double basis = weeklyIncome is { } w && w > 0 ? w * r.LoanWeeksOfIncome : r.MinLoan;
        long offer = Math.Clamp((long)Math.Round(basis, MidpointRounding.AwayFromZero), r.MinLoan, r.MaxLoan) - Math.Max(0, openDebts);
        return Math.Max(0, offer);
    }

    /// <summary>A loan of <paramref name="amount"/>: the player gets the amount, the debt is the amount plus the fee.</summary>
    public static Debt Take(string id, string creditor, string tenant, long amount, double now, RentRules r) =>
        DebtBook.Open(id, creditor, tenant, amount + (long)Math.Round(amount * r.LoanFeeRate, MidpointRounding.AwayFromZero), now, r, DebtKind.Loan);
}
