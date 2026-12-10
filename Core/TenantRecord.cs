namespace RentAndRuin.Core;

/// <summary>
/// The player's record as a tenant with one faction (report 5.3, M4 task 4.2): periods paid on time in a row, past evictions and unpaid debts,
/// and whether the faction refuses to rent to them. Allied factions read each other's records (<see cref="Combined"/>).
/// </summary>
public sealed record TenantRecord
{
    public static readonly TenantRecord Clean = new();

    public int OnTimeStreak { get; init; }
    public int Defaults { get; init; }
    public bool Blacklisted { get; init; }
    public int LeasesEnded { get; init; }

    public TenantRecord PaidOnTime() => this with { OnTimeStreak = OnTimeStreak + 1 };
    public TenantRecord PaidLate() => this with { OnTimeStreak = 0 };
    public TenantRecord Defaulted() => this with { OnTimeStreak = 0, Defaults = Defaults + 1 };
    public TenantRecord Blacklist() => this with { Blacklisted = true, OnTimeStreak = 0 };
    public TenantRecord Ended() => this with { LeasesEnded = LeasesEnded + 1 };

    /// <summary>
    /// What a faction knows about the player: its own record joined with its allies' (the worst defaults, the best streak, blacklisted by any).
    /// </summary>
    public static TenantRecord Combined(TenantRecord own, IEnumerable<TenantRecord> allies)
    {
        var r = own;
        foreach (var a in allies)
            r = r with
            {
                Defaults = Math.Max(r.Defaults, a.Defaults),
                Blacklisted = r.Blacklisted || a.Blacklisted,
                OnTimeStreak = Math.Max(r.OnTimeStreak, a.OnTimeStreak),
            };
        return r;
    }
}
