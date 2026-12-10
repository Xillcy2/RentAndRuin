namespace RentAndRuin.Core;

/// <summary>
/// The lease rules (report 6.2): due dates, auto-pay, grace, the late fee, extensions, the eviction notice, eviction, paying arrears, moving out,
/// rent holidays and rent-to-own. Pure functions of (lease, now, purse, rules) returning a new lease and the actions for the game.
/// </summary>
/// <remarks>
/// <see cref="Step"/> handles events in time order, at most 64 per call (a long fast-forward bills each period once), and collapses repeated
/// notices of one kind into one (the Paid amounts summed).
/// </remarks>
public static class LeaseMachine
{
    const int MaxEvents = 64;

    public static Lease Sign(string id, string building, int site, string faction, string tenant, RentQuote q, double now, RentRules r) =>
        new()
        {
            Id = id, Building = building, Site = site, Creditor = faction, Tenant = tenant,
            Rent = q.PerPeriod, Deposit = q.Deposit, PeriodHours = q.PeriodHours, DueAt = now + q.PeriodHours, SignedAt = now,
        };

    /// <summary>The charge a new lease takes: deposit plus the first period (the glue refuses to sign when the purse is short).</summary>
    public static (Lease, IReadOnlyList<LeaseAction>) SignWithActions(Lease l) =>
        (l with { TotalPaid = l.Rent }, [new Charge(l.Deposit + l.Rent, ChargeReason.Signing)]);

    public static (Lease, IReadOnlyList<LeaseAction>) Step(Lease l, double now, long purse, RentRules r)
    {
        var actions = new List<LeaseAction>();
        for (int i = 0; i < MaxEvents; i++)
        {
            var (next, done) = Advance(l, now, ref purse, r, actions);
            l = next;
            if (done) break;
        }

        return (l, Collapse(actions));
    }

    /// <summary>One event, the earliest due at or before now; done = nothing more is due.</summary>
    static (Lease, bool) Advance(Lease l, double now, ref long purse, RentRules r, List<LeaseAction> a)
    {
        if (!l.Active) return (l, true);

        // Money arrived within the grace: auto-pay takes the arrears.
        if (l.State == LeaseState.Overdue && r.AutoPay && l.Arrears > 0 && purse >= l.Arrears)
        {
            purse -= l.Arrears;
            a.Add(new Charge(l.Arrears, ChargeReason.Arrears));
            a.Add(new Notify(NoticeKind.Cleared, l.Arrears));
            return (Equity(l with { Arrears = 0, TotalPaid = l.TotalPaid + l.Arrears, State = LeaseState.Current, StateUntil = double.MaxValue },
                l.Arrears, r, a), false);
        }

        // A timer of the current state ends before the next due date.
        if (l.State != LeaseState.Current && l.StateUntil <= now && l.StateUntil <= l.DueAt) return (TimerEnds(l, r, a), false);

        bool holiday = l.DueAt < l.HolidayUntil;
        double warn = r.WarnHours(l.PeriodHours);
        if (l.State == LeaseState.Current && !holiday && l.WarnedFor != l.DueAt && now >= l.DueAt - warn && now < l.DueAt)
        {
            a.Add(new Notify(NoticeKind.DueSoon, l.Rent, l.DueAt - now));
            return (l with { WarnedFor = l.DueAt }, false);
        }

        if (now < l.DueAt) return (l, true);

        // A due date passed inside a rent holiday: nothing is owed for that period.
        if (holiday)
        {
            a.Add(new Notify(NoticeKind.Holiday, l.Rent));
            return (l with { DueAt = l.DueAt + l.PeriodHours }, false);
        }

        // A due date passed.
        if (l.State == LeaseState.Current && r.AutoPay && purse >= l.Rent)
        {
            purse -= l.Rent;
            a.Add(new Charge(l.Rent, ChargeReason.Rent));
            a.Add(new Notify(NoticeKind.Paid, l.Rent));
            a.Add(new RecordChange(OnTime: true, Defaulted: false));
            int clean = l.CleanPeriods + 1;
            var paid = l with
            {
                DueAt = l.DueAt + l.PeriodHours, TotalPaid = l.TotalPaid + l.Rent, CleanPeriods = clean,
                ExtensionsUsed = clean >= r.CleanPeriodsToResetExtensions ? 0 : l.ExtensionsUsed,
            };
            return (Equity(paid, l.Rent, r, a), false);
        }

        // Unpaid: the period's rent joins the arrears; a current lease becomes overdue with its grace.
        var unpaid = l with { Arrears = l.Arrears + l.Rent, DueAt = l.DueAt + l.PeriodHours, CleanPeriods = 0 };
        if (l.State != LeaseState.Current) return (unpaid, false);

        a.Add(new Notify(NoticeKind.Overdue, l.Rent, r.GraceHours));
        a.Add(new RecordChange(OnTime: false, Defaulted: false));
        return (unpaid with { State = LeaseState.Overdue, StateUntil = l.DueAt + r.GraceHours }, false);
    }

    static Lease TimerEnds(Lease l, RentRules r, List<LeaseAction> a)
    {
        double t = l.StateUntil;
        switch (l.State)
        {
            case LeaseState.Overdue:
                long fee = Round(l.Arrears * r.LateFeeRate);
                a.Add(new Notify(NoticeKind.Late, l.Arrears + fee, r.DecideHours));
                return l with { State = LeaseState.Late, Arrears = l.Arrears + fee, StateUntil = t + r.DecideHours };
            case LeaseState.Late:
                return GiveNotice(l, t, r, a);
            case LeaseState.Extended:
                if (l.ExtensionsUsed >= r.ExtensionsPerMiss) return GiveNotice(l, t, r, a);
                a.Add(new Notify(NoticeKind.Late, l.Arrears, r.DecideHours));
                return l with { State = LeaseState.Late, StateUntil = t + r.DecideHours };
            case LeaseState.Notice:
                a.Add(new ReturnHouse(Evicted: true));
                a.Add(new ImpoundContents());
                long rest = Math.Max(0, l.Arrears - l.Deposit);
                if (rest > 0) a.Add(new OpenDebt(rest));
                a.Add(new RecordChange(OnTime: false, Defaulted: true));
                a.Add(new Notify(NoticeKind.Evicted, rest));
                return l with { State = LeaseState.Evicted, Arrears = 0, StateUntil = double.MaxValue };
            default:
                return l with { StateUntil = double.MaxValue };
        }
    }

    static Lease GiveNotice(Lease l, double t, RentRules r, List<LeaseAction> a)
    {
        a.Add(new Notify(NoticeKind.NoticeGiven, l.Arrears, r.NoticeHours));
        return l with { State = LeaseState.Notice, StateUntil = t + r.NoticeHours };
    }

    /// <summary>Rent-to-own: a share of what was paid builds equity; at the house's price the house is the player's and the lease ends.</summary>
    static Lease Equity(Lease l, long paid, RentRules r, List<LeaseAction> a)
    {
        if (r.EquityShare <= 0 || l.Kind != LeaseKind.House || l.HousePrice <= 0 || paid <= 0) return l;
        var next = l with { Equity = l.Equity + Round(paid * r.EquityShare) };
        if (next.Equity < l.HousePrice) return next;
        a.Add(new KeepHouse());
        a.Add(new Notify(NoticeKind.Owned, l.HousePrice));
        return next with { State = LeaseState.Owned, StateUntil = double.MaxValue, Arrears = 0 };
    }

    /// <summary>The player pays up to <paramref name="amount"/> of the arrears (never more than the purse). Paying them all makes the lease current.</summary>
    public static (Lease, IReadOnlyList<LeaseAction>) Pay(Lease l, long amount, long purse, RentRules? r = null)
    {
        if (!l.Active) return (l, []);
        long paid = Math.Min(Math.Min(amount, purse), l.Arrears);
        if (paid <= 0) return (l, []);
        var a = new List<LeaseAction> { new Charge(paid, ChargeReason.Arrears) };
        var next = l with { Arrears = l.Arrears - paid, TotalPaid = l.TotalPaid + paid };
        if (next.Arrears == 0)
        {
            a.Add(new Notify(NoticeKind.Cleared));
            next = next with { State = LeaseState.Current, StateUntil = double.MaxValue };
        }

        if (r is not null) next = Equity(next, paid, r, a);
        return (next, a);
    }

    /// <summary>Null when no extension may be granted now (wrong state or none left).</summary>
    public static (Lease, IReadOnlyList<LeaseAction>)? ExtendOrNull(Lease l, double now, RentRules r)
    {
        if (l.State is not (LeaseState.Overdue or LeaseState.Late) || l.ExtensionsUsed >= r.ExtensionsPerMiss) return null;
        long fee = Round(l.Arrears * r.ExtensionFeeRate);
        var next = l with
        {
            State = LeaseState.Extended, StateUntil = now + r.ExtensionHours, Arrears = l.Arrears + fee, ExtensionsUsed = l.ExtensionsUsed + 1,
        };
        return (next, [new Notify(NoticeKind.Extended, next.Arrears, r.ExtensionHours)]);
    }

    public static (Lease, IReadOnlyList<LeaseAction>) Extend(Lease l, double now, RentRules r) =>
        ExtendOrNull(l, now, r) ?? throw new InvalidOperationException("no extension allowed");

    /// <summary>Extensions still allowed for this miss.</summary>
    public static int ExtensionsLeft(Lease l, RentRules r) => Math.Max(0, r.ExtensionsPerMiss - l.ExtensionsUsed);

    /// <summary>Moving out: the deposit pays the arrears; what is left is refunded, what it does not cover becomes a debt.</summary>
    public static (Lease, IReadOnlyList<LeaseAction>) MoveOut(Lease l, double now)
    {
        if (!l.Active) return (l, []);
        var a = new List<LeaseAction> { new ReturnHouse(Evicted: false) };
        long left = l.Deposit - l.Arrears;
        if (left > 0) a.Add(new Refund(left));
        if (left < 0) a.Add(new OpenDebt(-left));
        a.Add(new Notify(NoticeKind.MovedOut, Math.Max(0, left)));
        return (l with { State = LeaseState.Ended, Arrears = 0, StateUntil = double.MaxValue }, a);
    }

    /// <summary>
    /// The house did not come along when the save was imported into a new world (the import's "Import Buildings" unticked: the house is its town's
    /// again, and the player's things in it stayed in the old save). The lease ends as a move-out whose house is already gone: the deposit pays
    /// what is owed and the rest comes back; what it does not cover becomes a debt.
    /// </summary>
    public static (Lease, IReadOnlyList<LeaseAction>) LeftBehind(Lease l)
    {
        if (!l.Active) return (l, []);
        var a = new List<LeaseAction>();
        long left = l.Deposit - l.Arrears;
        if (left > 0) a.Add(new Refund(left));
        if (left < 0) a.Add(new OpenDebt(-left));
        a.Add(new Notify(NoticeKind.LeftBehind, Math.Max(0, left)));
        return (l with { State = LeaseState.Ended, Arrears = 0, StateUntil = double.MaxValue }, a);
    }

    /// <summary>A rent holiday (a raid on the town): due dates until <paramref name="until"/> are skipped.</summary>
    public static Lease Holiday(Lease l, double until) => l.Active ? l with { HolidayUntil = Math.Max(l.HolidayUntil, until) } : l;

    /// <summary>
    /// The town changed hands (report 9.3, M4 task 4.3): a new owner hostile to the player voids the lease (the house stays as it is in the
    /// world; nothing more is owed); otherwise the lease moves to the new owner faction on the same terms.
    /// </summary>
    public static (Lease, IReadOnlyList<LeaseAction>) RegimeChange(Lease l, string newTownFaction, bool hostile)
    {
        if (!l.Active || newTownFaction == l.TownFaction) return (l, []);
        if (hostile)
            return (l with { State = LeaseState.Void, Arrears = 0, StateUntil = double.MaxValue, TownFaction = newTownFaction }, [new Notify(NoticeKind.Voided)]);
        return (l with { Creditor = newTownFaction, TownFaction = newTownFaction }, [new Notify(NoticeKind.Moved)]);
    }

    static IReadOnlyList<LeaseAction> Collapse(List<LeaseAction> a)
    {
        // Keep every non-notice action in order; keep only the LAST Notify of each kind, summing Paid and Holiday amounts.
        var notes = a.OfType<Notify>().GroupBy(n => n.Kind)
            .Select(g => g.Key is NoticeKind.Paid or NoticeKind.Holiday ? g.Last() with { Amount = g.Sum(n => n.Amount) } : g.Last());
        return [.. a.Where(x => x is not Notify), .. notes];
    }

    static long Round(double x) => (long)Math.Round(x, MidpointRounding.AwayFromZero);
}
