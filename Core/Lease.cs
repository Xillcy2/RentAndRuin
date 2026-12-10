namespace RentAndRuin.Core;

/// <summary>Where a lease stands (report 6.2). Owned: rent-to-own paid the house off. Void: the creditor's town fell to a faction hostile to you.</summary>
public enum LeaseState { Current, Overdue, Late, Extended, Notice, Evicted, Ended, Owned, Void }

/// <summary>What is leased: a town house, or a storage chest (a locker: report 4, M5 task 5.3).</summary>
public enum LeaseKind { House, Locker }

/// <summary>One lease (report 3, 6.2). Immutable; LeaseMachine returns changed copies.</summary>
public sealed record Lease
{
    public required string Id { get; init; }
    public LeaseKind Kind { get; init; } = LeaseKind.House;
    /// <summary>TownBuilding.Key "x.y:instance" (a locker: the container fixture's key).</summary>
    public required string Building { get; init; }
    /// <summary>The town site index.</summary>
    public required int Site { get; init; }
    /// <summary>The owner faction's string id at signing (it becomes the debt holder).</summary>
    public required string Creditor { get; init; }
    /// <summary>The town's faction (string id) at signing, or since the last regime change: a change of it is the town changing hands.</summary>
    public string TownFaction { get; init; } = "";
    /// <summary>The tenant: the character the collectors come for (CharacterId as text).</summary>
    public required string Tenant { get; init; }
    public string TenantName { get; init; } = "";
    public string HouseName { get; init; } = "";
    public string TownName { get; init; } = "";
    public required long Rent { get; init; }
    public required long Deposit { get; init; }
    public required double PeriodHours { get; init; }
    /// <summary>Absolute game hours of the next due date.</summary>
    public required double DueAt { get; init; }
    public double SignedAt { get; init; }
    /// <summary>The house's sale price at signing (rent-to-own's target).</summary>
    public long HousePrice { get; init; }
    public LeaseState State { get; init; } = LeaseState.Current;
    /// <summary>The end of the current state's timer: grace / decision / extension / notice. MaxValue when none runs.</summary>
    public double StateUntil { get; init; } = double.MaxValue;
    public long Arrears { get; init; }
    public int ExtensionsUsed { get; init; }
    public int CleanPeriods { get; init; }
    /// <summary>The DueAt already warned about.</summary>
    public double WarnedFor { get; init; } = -1;
    public long TotalPaid { get; init; }
    /// <summary>Rent-to-own equity built so far.</summary>
    public long Equity { get; init; }
    /// <summary>Due dates before this hour are skipped (a rent holiday after a raid on the town: report 10 #10).</summary>
    public double HolidayUntil { get; init; } = double.MinValue;
    /// <summary>Periods paid on time since the last record update (read by the glue into the tenant record).</summary>
    public int PaidOnTimeSinceRecord { get; init; }

    public bool Active => State is not (LeaseState.Evicted or LeaseState.Ended or LeaseState.Owned or LeaseState.Void);
    public bool Behind => State is LeaseState.Overdue or LeaseState.Late or LeaseState.Extended or LeaseState.Notice;
}
