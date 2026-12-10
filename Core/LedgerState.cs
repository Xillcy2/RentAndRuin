namespace RentAndRuin.Core;

/// <summary>Where a collector visit is (report 9.2). Saved, so a load mid-visit can clean up (plan Task 3.8).</summary>
public enum VisitStage { Coming, Talking, Beating, Collecting, Leaving, Done }

/// <summary>The collector visit running now (one at a time).</summary>
public sealed record VisitRecord
{
    public required string Debt { get; init; }
    /// <summary>The crew's platoon id in the world (the engine saves the platoon; the mod removes it).</summary>
    public required long Platoon { get; init; }
    public required VisitStage Stage { get; init; }
    public required double StartedAt { get; init; }
    public double StageAt { get; init; }
    public int Tier { get; init; }
    public int Size { get; init; }
    /// <summary>Characters the crew fights (the tenant, and anyone who stepped in), CharacterId as text.</summary>
    public IReadOnlyList<string> Targets { get; init; } = [];
    public long Collected { get; init; }
    public VisitOutcome? Outcome { get; init; }
    /// <summary>Where the crew came from (world X, Z), to walk back.</summary>
    public float FromX { get; init; }
    public float FromZ { get; init; }
}

/// <summary>Everything Rent & Ruin saves in a save game (meitou-mods/RentAndRuin.dat).</summary>
public sealed class LedgerState
{
    public Dictionary<string, Lease> Leases { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, Debt> Debts { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, ImpoundLot> Impound { get; } = new(StringComparer.Ordinal);
    /// <summary>Tenant records by faction string id.</summary>
    public Dictionary<string, TenantRecord> Records { get; } = new(StringComparer.Ordinal);
    public List<Booking> Bookings { get; } = [];
    /// <summary>Houses to give back once nobody of yours is inside: lease id -> the hour it was asked (eviction or moving out).</summary>
    public Dictionary<string, double> PendingReturns { get; } = new(StringComparer.Ordinal);
    /// <summary>Death-guard windows of recent visits (kept until they stop protecting).</summary>
    public List<GuardWindow> Guards { get; } = [];
    public IncomeTracker Income { get; } = new();
    public VisitRecord? Visit { get; set; }
    public long NextId { get; set; } = 1;
    /// <summary>Cats the mod took from the purse this game hour (added back by the income tracker).</summary>
    public long PaidByModThisHour { get; set; }
    /// <summary>The last whole game hour the hourly rules ran.</summary>
    public long LastHour { get; set; } = -1;

    public string NewId(char kind) => $"{kind}{NextId++}";

    public TenantRecord RecordOf(string faction) => Records.GetValueOrDefault(faction) ?? TenantRecord.Clean;

    public long OpenDebtTotal => Debts.Values.Where(d => d.Open).Sum(d => d.Balance);

    /// <summary>Whether any visit's guard protects player characters at <paramref name="now"/>.</summary>
    public bool Guarded(double now, RentRules r) => Guards.Any(g => g.Protects(now, r));
}
