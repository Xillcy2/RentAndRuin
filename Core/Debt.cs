namespace RentAndRuin.Core;

/// <summary>How a collector visit ended. CollectorsWon: they beat the tenant down and collected (not a failed visit: the debt is being worked).</summary>
public enum VisitOutcome { Paid, CollectorsWon, CollectorsBeaten, TenantAbsent, Skipped }

/// <summary>Where a debt came from.</summary>
public enum DebtKind { Rent, Loan }

/// <summary>One debt with one creditor faction (report 8). Immutable; DebtBook returns changed copies.</summary>
public sealed record Debt
{
    public required string Id { get; init; }
    public DebtKind Kind { get; init; } = DebtKind.Rent;
    /// <summary>The creditor faction's string id.</summary>
    public required string Creditor { get; init; }
    /// <summary>The character the collectors come for.</summary>
    public required string Tenant { get; init; }
    public string TenantName { get; init; } = "";
    /// <summary>The lease the debt came from (empty for a loan).</summary>
    public string Lease { get; init; } = "";
    /// <summary>What it was when opened (interest is capped at a multiple of it).</summary>
    public required long Principal { get; init; }
    public required long Balance { get; init; }
    public double OpenedAt { get; init; }
    public double NextInterestAt { get; init; }
    public double NextVisitAt { get; init; }
    public int FailedVisits { get; init; }
    /// <summary>The crew tier the next visit gets at least (raised by lost visits), 0-3.</summary>
    public int Tier { get; init; }
    public int Visits { get; init; }
    /// <summary>What the player paid since the last visit (paying the installment before the visit spares it).</summary>
    public long PaidSinceVisit { get; init; }
    public long TotalPaid { get; init; }
    /// <summary>Turned into a bounty with the creditor's law (escalation).</summary>
    public bool Escalated { get; init; }
    public bool WrittenOff { get; init; }
    public bool Cleared => Balance <= 0;
    public bool Open => !Cleared && !WrittenOff;
}
