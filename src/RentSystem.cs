using System.Collections.Concurrent;
using Meitou.Data.Gameplay;
using Meitou.Modding;
using Meitou.Simulation;
using Meitou.Simulation.Combat;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Locks;
using Meitou.Simulation.Population;
using Meitou.Simulation.Trading;
using RentAndRuin.Core;
using RentAndRuin.Game;

namespace RentAndRuin;

/// <summary>
/// Rent &amp; Ruin's state for one world: the ledger (leases, debts, impound, records, the income tracker), fed with world facts and carrying out what
/// the Core rules return. Serial steps only: Inputs takes this tick's settings and commands, SlowWorld runs the rules, the visit and publishes the
/// snapshot the window thread reads. Saved through <see cref="LedgerCodec"/>; hashed for the determinism check. When a save is imported (Meitou's
/// "Import game", which leaves every mod's save data behind) <see cref="Ready"/> reads the ledger back from the imported save's folder.
/// </summary>
internal sealed class RentSystem : IPausedCommandHandler, IModSaveData, IStateHashed, ICombatHitObserver, IWorldReady
{
    internal static volatile RentSystem? Current;

    internal LedgerState State { get; private set; } = new();
    internal PopulationData Data { get; }
    internal PopulationSystem? Pop { get; }
    internal TradeSystem? Trade { get; }
    internal RngPurpose Purpose { get; }
    internal RentRules Rules => _options.Rules;

    internal volatile Snapshot Published = Snapshot.Empty;

    readonly Collectors _collectors;
    readonly ConcurrentQueue<RentCommand> _pending = new();
    Options _options = Options.Current;
    bool _loaded, _started;
    long _lastMinute = long.MinValue, _publishAt;
    double? _pausedSince;

    public RentSystem(PopulationData data, PopulationSystem? pop, TradeSystem? trade, RngPurpose purpose)
    {
        Data = data;
        Pop = pop;
        Trade = trade;
        Purpose = purpose;
        _collectors = new Collectors(this);
        SelfTest.Reset();
        FightGuard.Clear();
        Current = this;
    }

    // ---------------------------------------------------------------- steps

    public void Inputs(World world, IReadOnlyList<SimCommand> commands)
    {
        _options = Options.Current;
        foreach (var c in commands)
            if (c is RentCommand rc) _pending.Enqueue(rc);

        // The engine applies inspection while paused, when SlowWorld never runs.
        if (commands.Any(c => c is InspectBuildingCommand) && Published.Selected?.Key != world.Player.InspectedBuilding)
            Publish(world, force: true);
    }

    public void SlowWorld(World world)
    {
        double now = world.GameHours;
        if (!_started)
        {
            _started = true;
            if (_loaded) _collectors.CancelAfterLoad(world);
            if (State.LastHour < 0) State.LastHour = (long)Math.Floor(now);
        }

        if (!_options.Enabled)
        {
            _pausedSince ??= now;
            Publish(world, force: false);
            return;
        }

        if (_pausedSince is { } since)
        {
            ShiftTimers(now - since);
            _pausedSince = null;
        }

        while (_pending.TryDequeue(out var cmd))
        {
            try
            {
                Apply(world, cmd);
            }
            catch (Exception e)
            {
                RentMod.LogError($"command {cmd.GetType().Name}: {e.GetType().Name}: {e.Message}");
            }
        }

        if (SelfTest.Active) SelfTest.Step(world, this);

        long minute = (long)Math.Floor(now * 60);
        if (minute != _lastMinute)
        {
            _lastMinute = minute;
            StepLeases(world, now);
            StepReturns(world, now);
        }

        long hour = (long)Math.Floor(now);
        if (hour > State.LastHour)
        {
            State.LastHour = hour;
            Hourly(world, now);
        }

        try
        {
            _collectors.Step(world);
        }
        catch (Exception e)
        {
            RentMod.LogError($"visit: {e.GetType().Name}: {e.Message}");
        }

        var (blunted, shielded) = _collectors.Guarded(world);
        if (blunted.Count > 0 || shielded.Count > 0 || FightGuard.Blunted.Count > 0 || FightGuard.Shielded.Count > 0) FightGuard.Set(world, blunted, shielded);
        Publish(world, force: false);
    }

    public void HitResolved(World world, in CombatHit hit) => _collectors.Hit(world, hit);

    /// <summary>Game hours the mod was switched off are not billed: every timer moves on by that much.</summary>
    void ShiftTimers(double hours)
    {
        if (hours <= 0) return;
        foreach (var (id, l) in State.Leases.ToList())
            if (l.Active)
                State.Leases[id] = l with
                {
                    DueAt = l.DueAt + hours, StateUntil = l.StateUntil == double.MaxValue ? l.StateUntil : l.StateUntil + hours,
                    WarnedFor = l.WarnedFor < 0 ? l.WarnedFor : l.WarnedFor + hours,
                };
        foreach (var (id, d) in State.Debts.ToList())
            if (d.Open) State.Debts[id] = d with { NextInterestAt = d.NextInterestAt + hours, NextVisitAt = d.NextVisitAt + hours };
        foreach (var (id, lot) in State.Impound.ToList()) State.Impound[id] = lot with { ExpiresAt = lot.ExpiresAt + hours };
    }

    // ---------------------------------------------------------------- leases

    void StepLeases(World world, double now)
    {
        foreach (var id in State.Leases.Keys.ToList())
        {
            var l = State.Leases[id];
            if (!l.Active) continue;
            var (next, actions) = LeaseMachine.Step(l, now, world.Player.Money, Rules);
            State.Leases[id] = next;
            Carry(world, next, actions);
        }
    }

    /// <summary>Carries out what the lease rules returned, in order.</summary>
    void Carry(World world, Lease l, IReadOnlyList<LeaseAction> actions)
    {
        string key = _options.LedgerKey is { } k ? "Ctrl+" + k : "F10";
        foreach (var a in actions)
        {
            switch (a)
            {
                case Charge c:
                    Charge(world, c.Amount);
                    break;
                case Refund r:
                    world.Player.Money += r.Amount;
                    State.PaidByModThisHour -= r.Amount;
                    break;
                case Notify n:
                    string text = Messages.For(l, n, key);
                    if (text.Length > 0) world.Post(text);
                    if (Messages.Moment(l, n) is { } m) Chronicle.Add(m.Caption, l.TownName, m.Weight, false, n.Kind.ToString());
                    break;
                case ReturnHouse:
                    State.PendingReturns[l.Id] = world.GameHours;
                    break;
                case OpenDebt o:
                    var d = DebtBook.Open(State.NewId('D'), l.Creditor, l.Tenant, o.Amount, world.GameHours, Rules, DebtKind.Rent, l.Id)
                        with { TenantName = l.TenantName };
                    State.Debts[d.Id] = d;
                    world.Post(Messages.DebtOpened(d, CreditorName(d.Creditor), Rules.VisitEveryDays));
                    break;
                case RecordChange rc:
                    var rec = State.RecordOf(l.Creditor);
                    rec = rc.Defaulted ? rec.Defaulted() : rc.OnTime ? rec.PaidOnTime() : rec.PaidLate();
                    State.Records[l.Creditor] = rec;
                    break;
            }
        }
    }

    /// <summary>Takes cats from the purse (never below 0); returns what was taken.</summary>
    internal long Charge(World world, long amount)
    {
        long take = Math.Clamp(amount, 0, Math.Max(0, world.Player.Money));
        world.Player.Money -= take;
        State.PaidByModThisHour += take;
        return take;
    }

    /// <summary>Houses waiting to go back to their town: your people are walked out first, then the house is returned and your things impounded.</summary>
    void StepReturns(World world, double now)
    {
        foreach (var (leaseId, since) in State.PendingReturns.ToList())
        {
            if (!State.Leases.TryGetValue(leaseId, out var l))
            {
                State.PendingReturns.Remove(leaseId);
                continue;
            }

            // The engine registers a town's buildings only when its people first spawn, and a load or an import starts with none registered: a house
            // in a town not back in the world yet waits (giving it back needs its fixtures, and the player's things in it load with the town). The
            // two hours to walk out start when it is back.
            if (l.Site >= 0 && l.Site < Data.Sites.Count && !world.Fixtures.IsRegistered(l.Site))
            {
                State.PendingReturns[leaseId] = now;
                continue;
            }

            var inside = Houses.PlayersInside(world, l.Building);
            if (inside.Count > 0 && now - since < 2.0)
            {
                // Once every ten game minutes: walk them out of the door.
                if ((long)Math.Floor(now * 6) != (long)Math.Floor((now - 1.0 / 60) * 6) || now - since < 1.0 / 60)
                {
                    var at = Houses.Outside(world, Data, l.Building, WorldInfo.Position(world, inside[0].Slot));
                    world.Defer(new MoveOrder(inside.Select(i => i.Id).ToList(), at) { Tick = world.Tick + 1 });
                }

                continue;
            }

            State.PendingReturns.Remove(leaseId);
            int townFaction = l.Site >= 0 && l.Site < Data.SiteFactions.Count ? Data.SiteFactions[l.Site] : FactionIndex(l.Creditor);
            var items = ImpoundStore.Take(world, Data, Trade, l.Building, l.Site, townFaction);
            string? why = Houses.Return(world, l.Building);
            if (why is not null)
            {
                RentMod.LogError($"lease {l.Id}: could not give {l.Building} back ({why}); it stays yours");
                world.Post($"Rent & Ruin could not give the {l.HouseName} back to its town ({why}). It stays yours; the lease is over.");
            }

            if (items.Count > 0)
            {
                var lot = Impound.Open(State.NewId('I'), l.Id, l.Creditor, l.Site, now, items, Rules) with
                {
                    TownName = l.TownName, Free = l.State != LeaseState.Evicted,
                };
                State.Impound[lot.Id] = lot;
                world.Post(lot.Free
                    ? $"{items.Count} of your things you left in the {l.HouseName} are kept for you in {l.TownName}: collect them in the town (ledger), free."
                    : Messages.Impounded(l.TownName, items.Count, Impound.BuyBackPrice(lot, Rules), Rules.ImpoundDays));
            }

            State.Records[l.Creditor] = State.RecordOf(l.Creditor).Ended();
            RentMod.Log($"lease {l.Id}: {l.Building} returned to its town ({items.Count} stacks impounded{(why is null ? "" : $"; return failed: {why}")})");
        }
    }

    // ---------------------------------------------------------------- hourly

    void Hourly(World world, double now)
    {
        var r = Rules;
        long purse = world.Player.Money;

        // Garnishment: a share of the money that came in this hour goes to the first open debt.
        if (r.GarnishShare > 0 && State.Income.LastPurse is { } last && State.Debts.Values.FirstOrDefault(d => d.Open && !d.Escalated) is { } gd)
        {
            long gain = purse - last + State.PaidByModThisHour;
            long take = Math.Min(DebtBook.Garnish(gd, gain, r), purse);
            if (take > 0)
            {
                take = Charge(world, take);
                State.Debts[gd.Id] = DebtBook.Pay(gd, take).Item1;
                world.Post(Messages.Garnished(CreditorName(gd.Creditor), take));
                if (State.Debts[gd.Id].Cleared) DebtCleared(world, State.Debts[gd.Id]);
            }
        }

        State.Income.Sample(now, world.Player.Money, State.PaidByModThisHour);
        State.PaidByModThisHour = 0;

        StepDebts(world, now);
        StepImpound(world, now);
        State.Bookings.RemoveAll(b => b.Until <= now);
        StepTowns(world, now);
    }

    void StepDebts(World world, double now)
    {
        var r = Rules;
        foreach (var id in State.Debts.Keys.ToList())
        {
            var d = State.Debts[id];
            if (!d.Open) continue;
            d = DebtBook.Accrue(d, now, r);

            // The tenant died or left: the debt follows the first of your people.
            if ((WorldInfo.ParseId(d.Tenant) is not { } tid || WorldInfo.LivingPlayer(world, tid) < 0) && WorldInfo.PlayerCharacters(world) is { Count: > 0 } players)
            {
                string name = world.Characters.Cold(players[0].Slot)?.Name ?? "";
                d = DebtBook.NewTenant(d, WorldInfo.Text(players[0].Id), name);
                world.Post(Messages.DebtMovedTo(name));
            }

            if (d.Escalated)
            {
                // The law holds it now: once the bounty is paid or served, the debt is settled.
                if (WorldInfo.ParseId(d.Tenant) is { } t && WorldInfo.LivingPlayer(world, t) is int s and >= 0
                    && world.Characters.Cold(s) is { } c && (c.Bounties?.AmountFor(Bounty(d)) ?? 0) <= 0)
                {
                    d = d with { Balance = 0 };
                    world.Post(Messages.SettledByLaw(CreditorName(d.Creditor)));
                    State.Debts[id] = d;
                    DebtCleared(world, d);
                    continue;
                }
            }
            else if (DebtBook.ShouldWriteOff(d, now, r))
            {
                d = DebtBook.WriteOff(d);
                State.Records[d.Creditor] = State.RecordOf(d.Creditor).Blacklist();
                world.Post(Messages.WrittenOff(CreditorName(d.Creditor)));
            }
            else if (DebtBook.ShouldEscalate(d, r))
            {
                d = Escalate(world, d);
            }
            else if (r.Collectors && State.Visit is null && now >= d.NextVisitAt)
            {
                d = BeginVisit(world, d, now);
            }

            State.Debts[id] = d;
        }
    }

    Debt BeginVisit(World world, Debt d, double now)
    {
        var r = Rules;
        if (DebtBook.PaidAhead(d, r))
        {
            world.Post(Messages.VisitSpared(CreditorName(d.Creditor)));
            return DebtBook.AfterVisit(d, VisitOutcome.Skipped, now, r);
        }

        if (WorldInfo.ParseId(d.Tenant) is not { } tid || WorldInfo.LivingPlayer(world, tid) is not (int tenant and >= 0))
            return DebtBook.Retry(d, now);

        // In a town of a faction at war with the creditor, the collectors cannot follow.
        var at = WorldInfo.Position(world, tenant);
        int town = Data.TownAt(at);
        int creditor = FactionIndex(d.Creditor);
        if (town >= 0 && town < Data.SiteFactions.Count && creditor >= 0 && Data.SiteFactions[town] is int tf and >= 0
            && Data.Relations.Contains(tf) && Data.Relations.Contains(creditor) && Data.Relations.IsHostile(tf, creditor))
        {
            world.Post(Messages.TenantAbsent(CreditorName(d.Creditor)));
            return DebtBook.AfterVisit(d, VisitOutcome.TenantAbsent, now, r);
        }

        State.Debts[d.Id] = d;
        if (_collectors.Start(world, d, tenant) is { } why)
        {
            RentMod.Log($"visit {d.Id} put off: {why}");
            return DebtBook.Retry(d, now);
        }

        return State.Debts[d.Id];
    }

    /// <summary>Escalation (report 9.3): a bounty with the creditor's law, or a blacklist.</summary>
    Debt Escalate(World world, Debt d)
    {
        var r = Rules;
        string name = CreditorName(d.Creditor);
        if (r.Escalation == Escalation.Blacklist)
        {
            State.Records[d.Creditor] = State.RecordOf(d.Creditor).Blacklist();
            world.Post(Messages.Blacklisted(name));
            return DebtBook.WriteOff(DebtBook.Escalate(d));
        }

        int key = Bounty(d);
        if (key < 0 || WorldInfo.ParseId(d.Tenant) is not { } tid || WorldInfo.LivingPlayer(world, tid) is not (int s and >= 0)
            || world.Characters.Cold(s) is not { } c)
            return d;
        long bounty = (long)Math.Round(d.Balance * r.BountyMultiple, MidpointRounding.AwayFromZero);
        var entry = (c.Bounties ??= new Meitou.Simulation.Crime.BountyLedger()).Get(key, Data.Factions[key].Name);
        entry.Amount += (int)Math.Clamp(bounty, 1, int.MaxValue / 2);
        State.Records[d.Creditor] = State.RecordOf(d.Creditor).Defaulted();
        world.Post(Messages.Escalated(name, bounty));
        return DebtBook.Escalate(d);
    }

    /// <summary>The bounty booking faction of the creditor (its law), or -1.</summary>
    int Bounty(Debt d)
    {
        int f = FactionIndex(d.Creditor);
        return f < 0 || !Data.Relations.Contains(f) ? -1 : Meitou.Simulation.Crime.CrimeFactions.BookingKey(Data.Relations, f);
    }

    /// <summary>A debt was paid off: a crew on its way for it turns round.</summary>
    internal void DebtCleared(World world, Debt d)
    {
        Chronicle.Add($"Paid off the debt to {CreditorName(d.Creditor)}.", null, 50, false, "DebtCleared");
        if (State.Visit is { Stage: VisitStage.Coming or VisitStage.Talking or VisitStage.Beating } v && v.Debt == d.Id) _collectors.CallOff(world);
    }

    void StepImpound(World world, double now)
    {
        foreach (var id in State.Impound.Keys.ToList())
        {
            var lot = State.Impound[id];
            if (!Impound.Expired(lot, now)) continue;
            int townFaction = lot.Town >= 0 && lot.Town < Data.SiteFactions.Count ? Data.SiteFactions[lot.Town] : FactionIndex(lot.Creditor);
            long proceeds = ImpoundStore.SaleProceeds(world, Data, Trade, lot, townFaction);
            if (State.Debts.Values.FirstOrDefault(d => d.Open && d.Creditor == lot.Creditor) is { } debt)
            {
                var paid = DebtBook.Pay(debt, proceeds).Item1;
                State.Debts[debt.Id] = paid;
                if (paid.Cleared) DebtCleared(world, paid);
            }

            State.Impound[id] = lot with { Closed = true };
            world.Post(Messages.ImpoundSold(lot.TownName, proceeds));
        }
    }

    /// <summary>A lease's town changed hands (regime change) or is ruined or occupied (rent holiday): report 9.3, 10 #10.</summary>
    void StepTowns(World world, double now)
    {
        string key = _options.LedgerKey is { } k ? "Ctrl+" + k : "F10";
        foreach (var id in State.Leases.Keys.ToList())
        {
            var l = State.Leases[id];
            if (!l.Active || l.Site < 0 || l.Site >= Data.Sites.Count) continue;
            int f = l.Site < Data.SiteFactions.Count ? Data.SiteFactions[l.Site] : -1;
            string holder = TownFactionId(l.Site);
            if (l.TownFaction.Length == 0) State.Leases[id] = l = l with { TownFaction = holder };
            else if (holder.Length > 0 && holder != l.TownFaction && f != world.Player.Faction)
            {
                bool hostile = Data.Relations.Contains(f) && Data.Relations.Contains(world.Player.Faction) && Data.Relations.IsHostile(f, world.Player.Faction);
                var (moved, acts) = LeaseMachine.RegimeChange(l, holder, hostile);
                State.Leases[id] = moved;
                foreach (var n in acts.OfType<Notify>()) world.Post(Messages.For(moved, n, key));
                l = moved;
            }

            if (Rules.RentHolidayAfterRaid && l.Active && Data.Sites[l.Site].Town.Type is not (TownType.Town or TownType.Village or TownType.Outpost))
                State.Leases[id] = LeaseMachine.Holiday(l, now + Rules.HolidayHours);
        }
    }

    // ---------------------------------------------------------------- commands

    /// <summary>For the self-test: a command applied at once (serial).</summary>
    internal void ApplyNow(World world, RentCommand cmd) => Apply(world, cmd);

    void Apply(World world, RentCommand cmd)
    {
        switch (cmd)
        {
            case RentHouse rh:
                Rent(world, rh.Building, rh.Tenant);
                break;
            case PayLease pl when State.Leases.TryGetValue(pl.Lease, out var l):
            {
                var (next, acts) = LeaseMachine.Pay(l, pl.Amount, world.Player.Money, Rules);
                State.Leases[l.Id] = next;
                Carry(world, next, acts);
                if (acts.OfType<Charge>().FirstOrDefault() is { } c) world.Post($"Paid {Messages.Cats(c.Amount)} toward the rent of the {l.HouseName}.");
                break;
            }

            case ExtendLease el when State.Leases.TryGetValue(el.Lease, out var l):
            {
                if (LeaseMachine.ExtendOrNull(l, world.GameHours, Rules) is { } ext)
                {
                    State.Leases[l.Id] = ext.Item1;
                    Carry(world, ext.Item1, ext.Item2);
                }
                else world.Post("No more extensions for this rent: pay, or move out.");
                break;
            }

            case MoveOutLease mo when State.Leases.TryGetValue(mo.Lease, out var l):
            {
                var (next, acts) = LeaseMachine.MoveOut(l, world.GameHours);
                State.Leases[l.Id] = next;
                Carry(world, next, acts);
                break;
            }

            case PayDebt pd when State.Debts.TryGetValue(pd.Debt, out var d) && d.Open:
            {
                long paid = Charge(world, Math.Min(pd.Amount, d.Balance));
                d = DebtBook.Pay(d, paid).Item1;
                State.Debts[d.Id] = d;
                world.Post(Messages.DebtPaid(CreditorName(d.Creditor), paid, d.Balance));
                if (d.Cleared) DebtCleared(world, d);
                break;
            }

            case TakeLoan tl:
                Loan(world, tl.Amount);
                break;
            case BuyBack bb when State.Impound.TryGetValue(bb.Lot, out var lot) && !lot.Closed:
            {
                int slot = ImpoundStore.InTown(world, Data, lot.Town);
                if (slot < 0)
                {
                    world.Post($"Your impounded things are in {lot.TownName}: one of your people has to be there.");
                    break;
                }

                long fee = Impound.BuyBackPrice(lot, Rules);
                if (world.Player.Money < fee)
                {
                    world.Post($"Getting your things back costs {Messages.Cats(fee)}.");
                    break;
                }

                Charge(world, fee);
                int given = ImpoundStore.Give(world, Data, lot, slot);
                State.Impound[lot.Id] = lot with { Closed = true };
                world.Post(Messages.ImpoundBack(given));
                break;
            }

            case BookLodging bl:
                Book(world, bl.Building);
                break;
            case DebugRent dr:
                Debug(world, dr.Verb, dr.Argument);
                break;
        }

        Publish(world, force: true);
    }

    void Rent(World world, string key, string tenantText)
    {
        var q = QuoteFor(world, key);
        if (q.Why is { } why)
        {
            world.Post(Messages.NotForRent(why));
            return;
        }

        if (world.Player.Money < q.ToSign)
        {
            world.Post(Messages.CantAfford(q.ToSign));
            return;
        }

        if (Tenant(world, tenantText) is not { } who)
        {
            world.Post("Renting needs one of your people as the tenant.");
            return;
        }

        if (!Houses.Rent(world, key, q.SalePrice, q.ToSign))
        {
            world.Post(Messages.NotForRent("the landlord would not let it (the game refused the deal)"));
            return;
        }

        State.PaidByModThisHour += q.ToSign;
        int slot = WorldInfo.LivingPlayer(world, who);
        var lease = LeaseMachine.Sign(State.NewId('L'), key, q.Site, q.OwnerId, WorldInfo.Text(who),
            new RentQuote(q.Rent, q.Deposit, q.PeriodHours, q.StaticWeekly), world.GameHours, Rules) with
        {
            TownFaction = TownFactionId(q.Site),
            HouseName = q.House, TownName = q.Town, TenantName = slot >= 0 ? world.Characters.Cold(slot)?.Name ?? "" : "", HousePrice = q.SalePrice,
            TotalPaid = q.Rent,
        };
        State.Leases[lease.Id] = lease;
        world.Post(Messages.Signed(lease, q.ToSign));
        Chronicle.Add(Messages.RentedMoment(lease), lease.TownName, 40, false, "Rented");
        RentMod.Log($"lease {lease.Id}: {key} ({q.House}, {q.Town}) for {q.Rent} per {q.PeriodHours} h, deposit {q.Deposit}, price {q.SalePrice}, "
            + $"factors town {q.TownFactor:0.##} standing {q.StandingFactor:0.##} economy {q.EconomyFactor:0.##}, income {q.Income?.ToString("0") ?? "unknown"}");
    }

    /// <summary>The tenant: the character named, else the first selected one of yours, else the first of yours; null with none alive.</summary>
    static CharacterId? Tenant(World world, string text)
    {
        if (WorldInfo.ParseId(text) is { } named && WorldInfo.LivingPlayer(world, named) >= 0) return named;
        foreach (var id in world.Player.Selection)
            if (WorldInfo.LivingPlayer(world, id) >= 0) return id;
        var all = WorldInfo.PlayerCharacters(world);
        return all.Count > 0 ? all[0].Id : null;
    }

    void Loan(World world, long amount)
    {
        var r = Rules;
        long offer = Loans.Offer(State.Income.WeeklyMedian(), State.OpenDebtTotal, r);
        if (offer <= 0 || amount <= 0)
        {
            world.Post("The Traders Guild will not lend you anything right now.");
            return;
        }

        amount = Math.Min(amount, offer);
        string creditor = Data.Factions.FirstOrDefault(f => f.Name == "Traders Guild")?.Id ?? State.Leases.Values.FirstOrDefault()?.Creditor ?? "";
        if (creditor.Length == 0 || Tenant(world, "") is not { } tenant)
        {
            world.Post("The Traders Guild will not lend you anything right now.");
            return;
        }

        var d = Loans.Take(State.NewId('D'), creditor, WorldInfo.Text(tenant), amount, world.GameHours, r) with
        {
            TenantName = WorldInfo.LivingPlayer(world, tenant) is int s and >= 0 ? world.Characters.Cold(s)?.Name ?? "" : "",
        };
        State.Debts[d.Id] = d;
        world.Player.Money += amount;
        State.PaidByModThisHour -= amount;
        world.Post(Messages.LoanTaken(amount, d.Balance));
    }

    void Book(World world, string key)
    {
        if (world.Systems.OfType<BedSystem>().FirstOrDefault() is not { } beds)
        {
            world.Post("Inn beds cannot be booked in this game version.");
            return;
        }

        int player = world.Player.Faction;
        var free = world.Fixtures.OfBuilding(key).Where(f => f.Kind == FixtureKind.Bed).Select(f => (Bed: f, Cost: beds.Cost(world, f, player)))
            .Where(b => b.Cost > 0).OrderBy(b => b.Cost).ToList();
        if (free.Count == 0)
        {
            world.Post("There are no beds to rent here.");
            return;
        }

        int leadSlot = Tenant(world, "") is { } lead ? WorldInfo.LivingPlayer(world, lead) : -1;
        int squad = leadSlot >= 0 ? world.Characters.Cold(leadSlot)?.SquadId ?? -1 : -1;
        int people = Math.Max(1, WorldInfo.PlayerCharacters(world).Count(p => squad < 0 || world.Characters.Cold(p.Slot)?.SquadId == squad));
        var chosen = free.Take(people).ToList();
        long price = chosen.Sum(b => Lodging.WeekPrice(b.Cost, 1, Rules));
        if (world.Player.Money < price)
        {
            world.Post($"A week here for {chosen.Count} costs {Messages.Cats(price)}.");
            return;
        }

        Charge(world, price);
        double now = world.GameHours;
        // Meitou 0.29.0 keeps a paid bed per paying faction and looks it up by the player's own faction (BedSystem.Pay); the two-argument
        // SetRentPaid files it under faction 0, which never matches, so the week would be charged again every night.
        foreach (var b in chosen) beds.SetRentPaid(b.Bed.Id, player, now + Lodging.WeekHours - 24);
        string inn = Houses.Info(world, Data, key)?.Name ?? "the inn";
        State.Bookings.Add(new Booking(key, inn, chosen.Count, price, now + Lodging.WeekHours));
        world.Post(Messages.Booked(inn, chosen.Count, price, Lodging.WeekHours));
    }

    void Debug(World world, string verb, string arg)
    {
        double now = world.GameHours;
        switch (verb)
        {
            case "due":
                foreach (var l in State.Leases.Values.Where(l => l.Active && (arg.Length == 0 || l.Id == arg)).ToList())
                    State.Leases[l.Id] = l with { DueAt = now, WarnedFor = now };
                StepLeases(world, now);
                break;
            case "lapse":
                foreach (var l in State.Leases.Values.Where(l => l.Active && l.Behind && (arg.Length == 0 || l.Id == arg)).ToList())
                    State.Leases[l.Id] = l with { StateUntil = now };
                StepLeases(world, now);
                break;
            case "debt":
                long amount = long.TryParse(arg, out long a) && a > 0 ? a : 1_000;
                string creditor = world.Player.InspectedBuilding is { } b && Houses.Info(world, Data, b) is { OwnerId.Length: > 0 } h ? h.OwnerId
                    : Data.Factions.FirstOrDefault(f => f.Name == "Traders Guild")?.Id ?? Data.Factions[0].Id;
                if (Tenant(world, "") is not { } tenant) break;
                var d = DebtBook.Open(State.NewId('D'), creditor, WorldInfo.Text(tenant), amount, now, Rules);
                State.Debts[d.Id] = d;
                world.Post(Messages.DebtOpened(d, CreditorName(creditor), Rules.VisitEveryDays));
                break;
            case "collectors":
                if (State.Visit is not null) _collectors.Remove(world, State.Visit);
                foreach (var dd in State.Debts.Values.Where(x => x.Open && !x.Escalated && (arg.Length == 0 || x.Id == arg)).Take(1).ToList())
                {
                    State.Debts[dd.Id] = dd with { NextVisitAt = now, PaidSinceVisit = 0 };
                    State.Debts[dd.Id] = BeginVisit(world, State.Debts[dd.Id], now);
                }

                break;
            case "endvisit":
                if (State.Visit is { } v) _collectors.Remove(world, v);
                break;
        }
    }

    // ---------------------------------------------------------------- quotes and names

    internal sealed record Quote(string Key, string House, string Town, int Site, string OwnerId, long SalePrice, long Rent, long Deposit, long ToSign,
        double PeriodHours, long StaticWeekly, string? Why, double TownFactor, double StandingFactor, double EconomyFactor, double? Income);

    /// <summary>The rent for a building now, or why it cannot be rented (serial).</summary>
    internal Quote QuoteFor(World world, string key)
    {
        Quote No(string why, HouseInfo? h = null) => new(key, h?.Name ?? "", h?.Town ?? "", h?.Site ?? -1, h?.OwnerId ?? "", 0, 0, 0, 0, 0, 0, why, 1, 1, 1, null);
        if (Houses.Info(world, Data, key) is not { } h) return No("this is not a house anyone rents out");
        if (State.Leases.Values.Any(l => l.Active && l.Building == key)) return No("you rent it already", h);
        if (h.Ours) return No("it is yours", h);
        if (h.Ruin) return No("it is a ruin", h);
        if (h.SalePrice is not { } price || price <= 0) return No("its owners do not let it", h);
        var r = Rules;
        var record = TenantRecord.Combined(State.RecordOf(h.OwnerId), State.Records.Where(x => x.Key != h.OwnerId && IsAlly(h.Owner, x.Key)).Select(x => x.Value));
        if (record.Blacklisted) return No($"the {WorldInfo.FactionName(Data, h.Owner)} will not rent to you", h);
        var kind = h.TownType switch { TownType.Village => TownKind.Village, TownType.Outpost => TownKind.Outpost, _ => TownKind.Town };
        double town = RentCalculator.TownFactor(kind, 1, r);
        double relation = Data.Relations.Contains(h.Owner) && Data.Relations.Contains(world.Player.Faction) ? Data.Relations.Get(h.Owner, world.Player.Faction) : 0;
        double standing = RentCalculator.StandingFactor(relation, record, r);
        double economy = r.Adaptation == Adaptation.Off ? 1 : RentMod.Economy?.Factor(h.OwnerId, r.Blend) ?? 1;
        double? income = r.Adaptation == Adaptation.ModListAndIncome ? State.Income.WeeklyMedian() : null;
        var q = RentCalculator.Quote(price, new RentFactors(town, standing, economy, RentCalculator.DepositMultiple(record, r)), r, income);
        return new Quote(key, h.Name, h.Town, h.Site, h.OwnerId, price, q.PerPeriod, q.Deposit, q.ToSign, q.PeriodHours, q.StaticWeekly, null, town,
            standing, economy, income);
    }

    bool IsAlly(int faction, string otherId)
    {
        int o = FactionIndex(otherId);
        return o >= 0 && faction >= 0 && Data.Relations.Contains(faction) && Data.Relations.Contains(o) && Data.Relations.IsAlly(faction, o);
    }

    internal int FactionIndex(string id) => id.Length == 0 ? -1 : Data.FactionIndex(id);

    /// <summary>The town site's faction now (string id), "" when none.</summary>
    string TownFactionId(int site) =>
        site >= 0 && site < Data.SiteFactions.Count && Data.SiteFactions[site] is int f && f >= 0 && f < Data.Factions.Count ? Data.Factions[f].Id : "";

    internal string CreditorName(string id) => WorldInfo.FactionName(Data, id);

    internal int? SiteOf(Debt d) => d.Lease.Length > 0 && State.Leases.TryGetValue(d.Lease, out var l) ? l.Site : null;

    /// <summary>
    /// The creditor's relation to the player moves by <paramref name="delta"/> (the game's own change, with its threshold message); <paramref name="why"/>
    /// goes into the game's relation log. The game's causes have none for a mod's own rule: a creditor turning on a debtor who beat or killed its
    /// collectors is passed as <c>Crime</c> (the nearest: an act against the faction's people).
    /// </summary>
    internal void Relation(World world, string factionId, float delta, string why)
    {
        int f = FactionIndex(factionId);
        if (f >= 0 && Data.Relations.Contains(f))
            PlayerRelations.Add(world, Data.Relations, f, world.Player.Faction, delta, new RelationCause(RelationCauseType.Crime), why);
    }

    /// <summary>A dialogue effect's answer (serial, in the dialogue step).</summary>
    internal void Answer(World world, TalkChoice choice, CharacterId speaker, CharacterId target) => _collectors.Answer(choice);

    // ---------------------------------------------------------------- the snapshot (window thread)

    void Publish(World world, bool force)
    {
        if (!force && world.Tick < _publishAt) return;
        _publishAt = world.Tick + 10;
        double now = world.GameHours;
        var r = Rules;
        var leases = State.Leases.Values.OrderBy(l => l.SignedAt).Select(l => new LeaseRow(l.Id, l.HouseName, l.TownName, l.Rent,
            l.PeriodHours >= 168 ? "week" : "day", l.State, l.DueAt - now, l.StateUntil == double.MaxValue ? double.NaN : l.StateUntil - now, l.Arrears,
            LeaseMachine.ExtensionsLeft(l, r), l.Deposit, l.Equity, l.HousePrice, l.TenantName, State.PendingReturns.ContainsKey(l.Id))).ToList();
        var debts = State.Debts.Values.Where(d => d.Open).Select(d => new DebtRow(d.Id, CreditorName(d.Creditor), d.Balance, DebtBook.Installment(d, r),
            d.NextVisitAt - now, d.Kind, d.Escalated, d.TenantName, d.PaidSinceVisit)).ToList();
        var lots = State.Impound.Values.Where(l => !l.Closed).Select(l => new LotRow(l.Id, l.TownName, l.Items.Count, Impound.BuyBackPrice(l, r),
            l.Free ? double.NaN : l.ExpiresAt - now, ImpoundStore.InTown(world, Data, l.Town) >= 0, l.Free)).ToList();

        QuoteRow? selected = null;
        if (world.Player.InspectedBuilding is { Length: > 0 } key)
        {
            var q = QuoteFor(world, key);
            var lease = State.Leases.Values.FirstOrDefault(l => l.Active && l.Building == key);
            long innPrice = 0;
            int innBeds = 0;
            if (world.Systems.OfType<BedSystem>().FirstOrDefault() is { } beds)
            {
                var costs = world.Fixtures.OfBuilding(key).Where(f => f.Kind == FixtureKind.Bed).Select(f => beds.Cost(world, f, world.Player.Faction))
                    .Where(c => c > 0).OrderBy(c => c).ToList();
                innBeds = costs.Count;
                if (innBeds > 0) innPrice = Lodging.WeekPrice(costs[0], 1, r);
            }

            selected = new QuoteRow(key, q.House, q.Town, q.SalePrice, q.Rent, q.Deposit, q.ToSign, q.PeriodHours >= 168 ? "week" : "day", q.Why,
                lease?.Id, innBeds, innPrice);
        }

        TalkView? visit = State.Visit is { } v && State.Debts.TryGetValue(v.Debt, out var vd)
            ? new TalkView(vd.Id, vd.Balance, DebtBook.Installment(vd, r), v.Stage, CreditorName(vd.Creditor)) : null;
        long offer = Loans.Offer(State.Income.WeeklyMedian(), State.OpenDebtTotal, r);

        // The money line: the worst news first.
        string line = "";
        bool bad = false;
        if (leases.FirstOrDefault(l => l.State is LeaseState.Notice) is { } n) (line, bad) = ($"Eviction in {Messages.Short(n.StateLeft)}: {Messages.Number(n.Arrears)}", true);
        else if (leases.FirstOrDefault(l => l.State is LeaseState.Overdue or LeaseState.Late or LeaseState.Extended) is { } late)
            (line, bad) = ($"Rent late: {Messages.Number(late.Arrears)}", true);
        else if (debts.Count > 0) (line, bad) = ($"Debt: {Messages.Number(debts.Sum(d => d.Balance))}", true);
        else if (leases.Where(l => l.State == LeaseState.Current).OrderBy(l => l.DueIn).FirstOrDefault() is { } next)
            line = $"Rent due in {Messages.Short(next.DueIn)}";

        Published = new Snapshot(world.Tick, now, world.Player.Money, _options.Enabled, leases, debts, lots, selected, visit, offer, line, bad,
            Status(leases, debts, lots));
    }

    string Status(List<LeaseRow> leases, List<DebtRow> debts, List<LotRow> lots) =>
        $"Rent & Ruin {(_options.Enabled ? "on" : "OFF")}: {leases.Count(l => l.State is not (LeaseState.Evicted or LeaseState.Ended or LeaseState.Owned or LeaseState.Void))} "
        + $"leases ({leases.Count(l => l.State is LeaseState.Overdue or LeaseState.Late or LeaseState.Extended or LeaseState.Notice)} behind), "
        + $"{debts.Count} debts ({Messages.Number(debts.Sum(d => d.Balance))} cats), {lots.Count} impound lots, visit {State.Visit?.Stage.ToString() ?? "none"}, "
        + $"income {State.Income.WeeklyMedian()?.ToString("0") ?? "unknown"}/week; {FightGuard.Describe()}";

    // ---------------------------------------------------------------- save and hash

    public void Write(Stream stream)
    {
        var bytes = LedgerCodec.Write(State);
        stream.Write(bytes, 0, bytes.Length);
    }

    public void Read(Stream stream)
    {
        using var m = new MemoryStream();
        stream.CopyTo(m);
        Restore(m.ToArray(), "loaded");
    }

    /// <summary>The ledger from saved bytes; an unreadable one starts fresh with a log line.</summary>
    void Restore(byte[] bytes, string how)
    {
        try
        {
            State = LedgerCodec.Read(bytes);
            _loaded = true;
            RentMod.Log($"{how}: {State.Leases.Count} leases, {State.Debts.Count} debts, {State.Impound.Count} impound lots"
                + (State.Visit is { } v ? $", a visit ({v.Stage}) that will be called off" : ""));
        }
        catch (Exception e)
        {
            State = new LedgerState();
            RentMod.LogError($"save data unreadable ({e.GetType().Name}: {e.Message}): starting fresh");
        }
    }

    // ---------------------------------------------------------------- after a load or an import

    /// <summary>
    /// The world is ready (between ticks, before the first). After an import the ledger is read from the imported save's folder (the game's import
    /// leaves every mod's save data behind) and checked against what the import brought. After any save, each tenant is found again by name: the
    /// game gives characters new ids in every world.
    /// </summary>
    public void Ready(World world, bool fromSave)
    {
        if (!fromSave) return;
        try
        {
            if (world.Start.Kind == WorldStartKind.Import)
            {
                if (!_loaded) ReadImported(world.Start.SaveFolder);
                if (_loaded) AfterImport(world);
            }

            if (_loaded) RematchTenants(world);
        }
        catch (Exception e)
        {
            RentMod.LogError($"after the load: {e.GetType().Name}: {e.Message}");
        }
    }

    /// <summary>The ledger from the imported save's own Rent &amp; Ruin file (meitou-mods/RentAndRuin.dat); nothing when it has none.</summary>
    void ReadImported(string? folder)
    {
        if (string.IsNullOrEmpty(folder)) return;
        string file = Path.Combine(folder, "meitou-mods", RentMod.Id + ".dat");
        if (!File.Exists(file))
        {
            RentMod.Log("imported a save that holds no Rent & Ruin data: starting fresh");
            return;
        }

        byte[]? entry;
        try
        {
            entry = ModSidecar.Entry(File.ReadAllBytes(file), RentMod.SystemName);
        }
        catch (Exception e)
        {
            RentMod.LogError($"the imported save's Rent & Ruin file is unreadable ({e.GetType().Name}: {e.Message}): starting fresh");
            return;
        }

        if (entry is null) RentMod.Log("imported a save whose Rent & Ruin file has no ledger: starting fresh");
        else Restore(entry, $"imported from {Path.GetFileName(Path.TrimEndingDirectorySeparator(folder))}");
    }

    /// <summary>
    /// Checks the ledger against an imported world. The import keeps the player's squads, money and clock, and with "Import Buildings" the player's
    /// buildings, a leased house among them (it is the engine's own purchase): that lease goes on. A house the import left behind is its town's again,
    /// and the player's things in it stayed in the old save: that lease ends as a move-out, the deposit paying what is owed, with nothing to walk out
    /// or impound. Debts, the impound and the tenant records carry on as they were; inn bookings need nothing (the game keeps the beds' paid hours
    /// with the save). A collectors' visit is called off on the first step, as after any load.
    /// </summary>
    void AfterImport(World world)
    {
        int kept = 0, ended = 0;
        foreach (var id in State.Leases.Keys.Order(StringComparer.Ordinal).ToList())
        {
            var l = State.Leases[id];
            bool leaving = State.PendingReturns.ContainsKey(id);
            if (!l.Active && !leaving) continue;

            var (ours, site) = Houses.Owned(world, Data, l.Building, l.Site);
            if (ours)
            {
                if (site != l.Site) State.Leases[id] = l with { Site = site };
                if (l.Active) kept++;
                continue;
            }

            State.PendingReturns.Remove(id);
            State.Records[l.Creditor] = State.RecordOf(l.Creditor).Ended();
            if (l.Active)
            {
                var (next, acts) = LeaseMachine.LeftBehind(l);
                State.Leases[id] = next;
                Carry(world, next, acts);
            }

            ended++;
            RentMod.Log($"lease {l.Id}: {l.Building} did not come with the import: ended");
        }

        string key = _options.LedgerKey is { } k ? "Ctrl+" + k : "F10";
        if (kept > 0) world.Post(Messages.ImportedLeases(kept, key));
        RentMod.Log($"import: {kept} leases go on, {ended} ended (their houses did not come along), {State.Debts.Values.Count(d => d.Open)} open debts, "
            + $"{State.Impound.Values.Count(x => !x.Closed)} impound lots");
    }

    /// <summary>Each lease's and open debt's tenant found again by name among the player's living people (<see cref="TenantMatch"/>).</summary>
    void RematchTenants(World world)
    {
        var players = WorldInfo.PlayerCharacters(world).Select(p => (WorldInfo.Text(p.Id), world.Characters.Cold(p.Slot)?.Name ?? "")).ToList();
        int moved = 0;
        foreach (var id in State.Leases.Keys.ToList())
        {
            var l = State.Leases[id];
            string t = TenantMatch.Pick(l.Tenant, l.TenantName, players);
            if (t == l.Tenant) continue;
            State.Leases[id] = l with { Tenant = t };
            moved++;
        }

        foreach (var id in State.Debts.Keys.ToList())
        {
            var d = State.Debts[id];
            if (!d.Open) continue;
            string t = TenantMatch.Pick(d.Tenant, d.TenantName, players);
            if (t == d.Tenant) continue;
            State.Debts[id] = d with { Tenant = t };
            moved++;
        }

        if (moved > 0) RentMod.Log($"tenants found again by name: {moved}");
    }

    public void Hash(ref StateHasher hasher)
    {
        hasher.Add(State.NextId);
        foreach (var l in State.Leases.Values.OrderBy(l => l.Id, StringComparer.Ordinal))
        {
            hasher.Add(Rng.StableHash(l.Id));
            hasher.Add((int)l.State);
            hasher.Add(l.Arrears);
            hasher.Add(l.DueAt);
            hasher.Add(l.StateUntil == double.MaxValue ? -1 : l.StateUntil);
        }

        foreach (var d in State.Debts.Values.OrderBy(d => d.Id, StringComparer.Ordinal))
        {
            hasher.Add(Rng.StableHash(d.Id));
            hasher.Add(d.Balance);
            hasher.Add(d.NextVisitAt);
            hasher.Add(d.FailedVisits);
        }

        hasher.Add(State.Visit is { } v ? (int)v.Stage + 1 : 0);
    }

    // ---------------------------------------------------------------- for the check program

    internal static RentSystem ForTest(PopulationData data, LedgerState state)
    {
        var s = new RentSystem(data, null, null, (RngPurpose)0x8123_4567);
        s.State = state;
        return s;
    }
}

// ---------------------------------------------------------------- the snapshot's rows

internal sealed record LeaseRow(string Id, string House, string Town, long Rent, string Period, LeaseState State, double DueIn, double StateLeft,
    long Arrears, int ExtensionsLeft, long Deposit, long Equity, long HousePrice, string Tenant, bool Leaving);

internal sealed record DebtRow(string Id, string Creditor, long Balance, long Share, double VisitIn, DebtKind Kind, bool Escalated, string Tenant, long PaidAhead);

internal sealed record LotRow(string Id, string Town, int Stacks, long Fee, double ExpiresIn, bool InTown, bool Free);

internal sealed record QuoteRow(string Key, string House, string Town, long SalePrice, long Rent, long Deposit, long ToSign, string Period, string? Why,
    string? LeaseId, int InnBeds, long InnWeek);

internal sealed record TalkView(string Debt, long Balance, long Share, VisitStage Stage, string Creditor);

internal sealed record Snapshot(long Tick, double Hours, long Purse, bool Enabled, IReadOnlyList<LeaseRow> Leases, IReadOnlyList<DebtRow> Debts,
    IReadOnlyList<LotRow> Lots, QuoteRow? Selected, TalkView? Visit, long LoanOffer, string MoneyLine, bool MoneyLineBad, string Status)
{
    internal static readonly Snapshot Empty = new(0, 0, 0, true, [], [], [], null, null, 0, "", false, "Rent & Ruin: no world yet");
}
