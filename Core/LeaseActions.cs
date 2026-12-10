namespace RentAndRuin.Core;

public enum ChargeReason { Signing, Rent, Arrears, Extension, Debt, Impound, Lodging, Loan }

public enum NoticeKind
{
    DueSoon, Paid, Overdue, Late, Extended, NoticeGiven, Evicted, MovedOut, Cleared, Holiday, Owned, Voided, Moved,
    /// <summary>The house did not come with an imported save (<see cref="LeaseMachine.LeftBehind"/>).</summary>
    LeftBehind,
}

/// <summary>What the lease rules ask the game to do. The glue carries them out in a serial step, in order.</summary>
public abstract record LeaseAction;

/// <summary>Take this many cats from the purse (the rules already checked the purse covers it).</summary>
public sealed record Charge(long Amount, ChargeReason Reason) : LeaseAction;

/// <summary>Give cats back (deposit refund).</summary>
public sealed record Refund(long Amount) : LeaseAction;

/// <summary>Tell the player. Amount and Hours fill the message's numbers.</summary>
public sealed record Notify(NoticeKind Kind, long Amount = 0, double Hours = 0) : LeaseAction;

/// <summary>The house goes back to its town (eviction or moving out).</summary>
public sealed record ReturnHouse(bool Evicted) : LeaseAction;

/// <summary>Move the player's things out of the house into the impound.</summary>
public sealed record ImpoundContents : LeaseAction;

/// <summary>Open a debt with the lease's creditor.</summary>
public sealed record OpenDebt(long Amount) : LeaseAction;

/// <summary>Rent-to-own finished: the house stays the player's for good.</summary>
public sealed record KeepHouse : LeaseAction;

/// <summary>A tenant record change for the lease's creditor.</summary>
public sealed record RecordChange(bool OnTime, bool Defaulted) : LeaseAction;
