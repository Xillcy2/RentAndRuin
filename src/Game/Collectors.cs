using System.Numerics;
using System.Reflection;
using Meitou.Data.Gameplay;
using Meitou.Data.World;
using Meitou.Simulation;
using Meitou.Simulation.Ai;
using Meitou.Simulation.Combat;
using Meitou.Simulation.Dialogue;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Items;
using Meitou.Simulation.Population;
using Meitou.Simulation.Trading;
using RentAndRuin.Core;

namespace RentAndRuin.Game;

/// <summary>
/// One collector visit at a time (report 9.2), driven from RentSystem.SlowWorld:
/// <list type="number">
/// <item>Coming: a platoon of the crew's squad template is put out of sight in the loaded area (the engine loads it into people within half a
/// second, as Guild &amp; Quests' caravans); its people walk to the tenant on move orders (the order queue holds them while they walk: Meitou 0.23
/// has no Engaged flag, and the collectors' AI package has no goals of its own to pull them away between orders).</item>
/// <item>Talking: in reach, the boss says the call line, whose "talk to leader" effect walks him up and opens the demand conversation; the answer
/// comes back through the mod's dialogue effects.</item>
/// <item>Beating: the bounty hunters' hunt rule (ArrestSystem.StepHunt): every second, attack orders on the people being beaten while they are up and
/// near; whoever hits a collector joins them. It ends when they are all down, the crew is down, or the tenant got away.</item>
/// <item>Collecting: money first, then carried goods, up to the debt; the downed are patched up.</item>
/// <item>Leaving: they walk back and are removed once no one of yours is within 300 m (or after three hours).</item>
/// </list>
/// A save holds the visit record and the crew's platoon; a load ends the visit (the crew is removed, the visit is tomorrow instead).
/// </summary>
internal sealed class Collectors(RentSystem sys)
{
    // The demand conversation's fallback (the boss's walk-up can end beside the tenant with no conversation open: seen on Meitou 0.20, and still on
    // 0.23.1 headless on one of two saves): when the boss has stood within OpenReach of the tenant for OpenAfterHours of the talk with nothing
    // open, the mod opens it with the engine's own Start (the pending interrupt makes it the demand). Once per visit; it does nothing when a
    // conversation is already open.
    const float OpenReach = 4 * WorldInfo.Metre;
    const double OpenAfterHours = 0.05;
    const float Reach = 25 * WorldInfo.Metre, Leash = 300 * WorldInfo.Metre, Unseen = 300 * WorldInfo.Metre;
    const int OrderEvery = 30, TicksAwayToGiveUp = 1800;

    TalkChoice? _answer;
    long _nextOrder;
    long _awayTicks;
    bool _homed, _killedOne, _announced, _opened;

    /// <summary>
    /// The game's own private <c>PopulationSystem.Despawn(World, Platoon p, bool killed = false, bool release = true, PlatoonGone why = Despawned,
    /// int by = -1)</c> (Meitou 0.23.1). Kept over the public <c>DespawnPlatoon</c>, which refuses a platoon whose people are still being made, and
    /// any platoon while off-screen fights are being settled: the crew must always go.
    /// </summary>
    static readonly MethodInfo? Despawn = typeof(PopulationSystem).GetMethod("Despawn", BindingFlags.Instance | BindingFlags.NonPublic, null,
        [typeof(World), typeof(Platoon), typeof(bool), typeof(bool), typeof(PlatoonGone), typeof(int)], null);

    internal static string? Missing() =>
        Despawn is null ? "PopulationSystem.Despawn(World, Platoon, bool, bool, PlatoonGone, int) (removal falls back to by hand)" : null;

    VisitRecord? V => sys.State.Visit;

    /// <summary>The self-test spawns the crew this close (metres) to reach the talk sooner; null in play.</summary>
    internal static float? TestSpawnMetres;

    /// <summary>Starts a visit for the debt (serial). Null when the crew is on its way, else why not.</summary>
    internal string? Start(World world, Debt d, int tenant)
    {
        var data = sys.Data;
        int faction = data.FactionIndex(Ids.FactionCollectors);
        if (faction < 0) return "the debt collectors' faction is not in the data (is RentAndRuin.mod enabled?)";
        if (sys.Pop is not { } pop) return "no population system";
        var tenantAt = WorldInfo.Position(world, tenant);
        var plan = CrewPlanner.Plan(Side(world, tenantAt), d.Tier);
        if (data.Db.Find(Ids.Squad(plan.Tier, plan.Size)) is not { } rec) return $"squad {Ids.Squad(plan.Tier, plan.Size)} is not in the data";

        // A spot in the loaded area, as far out as the loaded area allows (it can be only ~260 m ahead of the camera), with nobody of yours within 40 m.
        ulong h = Rng.Hash(world.Seed, Rng.StableHash(d.Id), sys.Purpose, (ulong)d.Visits);
        double a0 = h % 3600 / 3600.0 * Math.PI * 2;
        var active = pop.ActiveZones as HashSet<ZoneCoordinate>;
        Vector2? spot = null;
        foreach (float m in TestSpawnMetres is { } near ? new[] { near } : new[] { 450f, 350f, 250f, 180f, 120f, 80f })
        {
            for (int k = 0; k < 16 && spot is null; k++)
            {
                double a = a0 + k * Math.PI / 8;
                float x = tenantAt.X + (float)Math.Cos(a) * m * WorldInfo.Metre, z = tenantAt.Z + (float)Math.Sin(a) * m * WorldInfo.Metre;
                if (active is not null && !ZoneActivation.InLoadedBox(x, z, active)) continue;
                if (TestSpawnMetres is null && WorldInfo.NearestPlayer(world, new Vector3(x, tenantAt.Y, z)) < 40 * WorldInfo.Metre) continue;
                spot = new Vector2(x, z);
            }

            if (spot is not null) break;
        }

        if (spot is not { } at) return "no loaded ground near the tenant";
        int origin = sys.SiteOf(d) is int s && s >= 0 && s < data.Sites.Count ? s : WorldInfo.NearestSite(data, tenantAt);
        var template = SquadTemplate.From(rec);
        ulong key = Rng.Hash(world.Seed, h, sys.Purpose, 1);
        var squadPlan = SquadFactory.Plan(data.Db, template, pop.Settings.SquadSizeMultiplier, world.Seed, key, pop.States);
        var (package, job) = PlatoonJobs.For(data.Ai, template, Ids.FactionCollectors);   // the collectors' faction's AI fallback packages join the template's
        var p = new Platoon
        {
            Id = world.Platoons.NextId(), Origin = origin, TemplateId = template.Id, Faction = faction, Key = key, Size = squadPlan.TotalMembers,
            Position = at, Package = package?.Id, Job = job, Persistent = true, WaitLeft = 1e9f, DwellLeft = -1,
        };
        world.Platoons.Add(p);

        double now = world.GameHours;
        sys.State.Visit = new VisitRecord
        {
            Debt = d.Id, Platoon = p.Id, Stage = VisitStage.Coming, StartedAt = now, StageAt = now, Tier = plan.Tier, Size = plan.Size,
            Targets = [WorldInfo.Text(world.Characters.IdOf(tenant))], FromX = at.X, FromZ = at.Y,
        };
        sys.State.Guards.Add(new GuardWindow(now, null) { Targets = WorldInfo.Text(world.Characters.IdOf(tenant)) });
        (_answer, _nextOrder, _awayTicks, _homed, _killedOne, _announced, _opened) = (null, 0, 0, false, false, false, false);
        RentMod.Log($"visit {d.Id}: crew tier {plan.Tier} size {plan.Size} at {at.X / WorldInfo.Metre:0},{at.Y / WorldInfo.Metre:0} m "
            + $"({WorldInfo.Flat(tenantAt, new Vector3(at.X, 0, at.Y)) / WorldInfo.Metre:0} m out), platoon {p.Id}");
        return null;
    }

    /// <summary>The fighting strength of the tenant's side: every player character within 100 m of the tenant.</summary>
    static List<double> Side(World world, Vector3 at)
    {
        var skills = new List<double>();
        foreach (var (slot, _, pos) in WorldInfo.PlayerCharacters(world))
            if (WorldInfo.Flat(pos, at) <= 100 * WorldInfo.Metre && !WorldInfo.Down(world, slot)) skills.Add(WorldInfo.CombatScore(world, slot));
        return skills;
    }

    /// <summary>The crew's people (living ones), the boss first.</summary>
    static List<CharacterId> Crew(World world, Platoon p, out CharacterId boss)
    {
        boss = CharacterId.None;
        var list = new List<CharacterId>();
        if (p.State != PlatoonState.Loaded || world.Squads.Find(p.SquadId) is not { } squad) return list;
        boss = squad.Leader;
        foreach (var m in squad.Members)
            if (world.Characters.TryResolveNext(m, out int s) && world.Characters.Next[s].Alive) list.Add(m);
        return list;
    }

    static int SlotOf(World world, CharacterId id) => world.Characters.TryResolveNext(id, out int s) && world.Characters.Next[s].Alive ? s : -1;

    /// <summary>One step of the running visit (serial, every tick).</summary>
    internal void Step(World world)
    {
        if (V is not { } v) return;
        double now = world.GameHours;
        if (!sys.State.Debts.TryGetValue(v.Debt, out var debt))
        {
            Remove(world, v);
            return;
        }

        var platoon = world.Platoons.Find((int)v.Platoon);
        if (platoon is null)
        {
            // The crew left the world (removed by the population, or killed and despawned).
            if (v.Stage is VisitStage.Coming or VisitStage.Talking) Retry(world, debt, "the collectors never arrived");
            else End(world, v);
            return;
        }

        var crew = Crew(world, platoon, out var boss);
        var tenantId = WorldInfo.ParseId(v.Targets.FirstOrDefault() ?? "");
        int tenant = tenantId is { } tid ? WorldInfo.LivingPlayer(world, tid) : -1;

        switch (v.Stage)
        {
            case VisitStage.Coming:
                if (platoon.State != PlatoonState.Loaded)
                {
                    if (now - v.StageAt > 1.0) Retry(world, debt, "the collectors could not reach you");
                    return;
                }

                if (!_homed)
                {
                    if (world.Squads.Find(platoon.SquadId) is { } sq) (sq.HomeCentre, sq.HomeRadius) = (new Vector2(v.FromX, v.FromZ), 60);
                    _homed = true;
                }

                if (tenant < 0)
                {
                    Retry(world, debt, "the tenant is gone");
                    return;
                }

                if (!_announced)
                {
                    world.Post(Messages.CollectorsComing(sys.CreditorName(debt.Creditor), world.Characters.Cold(tenant)?.Name ?? "your tenant"));
                    _announced = true;
                }

                var tAt = WorldInfo.Position(world, tenant);
                int bossSlot = SlotOf(world, boss);
                if (bossSlot >= 0 && WorldInfo.Flat(WorldInfo.Position(world, bossSlot), tAt) <= Reach)
                {
                    Stop(world, crew);
                    world.Defer(new DialogueEvent(boss, world.Characters.IdOf(tenant), 1, Ids.DialogueCall) { Tick = world.Tick + 1 });
                    world.Bark(boss, $"You owe the {sys.CreditorName(debt.Creditor)} {Messages.Cats(debt.Balance)}.");
                    sys.State.Visit = v with { Stage = VisitStage.Talking, StageAt = now };
                    _answer = null;
                    return;
                }

                if (world.Tick >= _nextOrder)
                {
                    _nextOrder = world.Tick + OrderEvery;
                    if (crew.Count > 0) world.Defer(new MoveOrder(crew, tAt) { Tick = world.Tick + 1 });
                }

                if (now - v.StageAt > 2.0) Retry(world, debt, "the collectors could not reach you");
                return;

            case VisitStage.Talking:
                if (_answer is { } choice)
                {
                    Resolve(world, v, debt, choice, boss);
                    return;
                }

                if (tenant < 0)
                {
                    Retry(world, debt, "the tenant is gone");
                    return;
                }

                if (!_opened && now - v.StageAt > OpenAfterHours && SlotOf(world, boss) is int bs and >= 0
                    && WorldInfo.Flat(WorldInfo.Position(world, bs), WorldInfo.Position(world, tenant)) <= OpenReach)
                    _opened = OpenTalk(world, boss, world.Characters.IdOf(tenant));

                if (now - v.StageAt > 0.75)
                {
                    if (SlotOf(world, boss) >= 0) world.Bark(boss, "No answer? Then we'll take it out of your hide.");
                    Resolve(world, v, debt, TalkChoice.Refuse, boss);
                }

                return;

            case VisitStage.Beating:
                StepBeating(world, v, debt, crew, now);
                return;

            case VisitStage.Collecting:
                Collect(world, v, debt, crew, boss, tenant);
                return;

            case VisitStage.Leaving:
                bool far = platoon.State != PlatoonState.Loaded
                    || crew.All(m => SlotOf(world, m) is int s && (s < 0 || WorldInfo.NearestPlayer(world, WorldInfo.Position(world, s)) > Unseen));
                if (far || now - v.StageAt > 3.0)
                {
                    Remove(world, v);
                    return;
                }

                if (world.Tick >= _nextOrder)
                {
                    _nextOrder = world.Tick + OrderEvery * 4;
                    var up = crew.Where(m => SlotOf(world, m) is int s && s >= 0 && !WorldInfo.Down(world, s)).ToList();
                    if (up.Count > 0) world.Defer(new MoveOrder(up, new Vector3(v.FromX, 0, v.FromZ)) { Tick = world.Tick + 1 });
                }

                return;
        }
    }

    void StepBeating(World world, VisitRecord v, Debt debt, List<CharacterId> crew, double now)
    {
        if (world.Tick < _nextOrder) return;
        _nextOrder = world.Tick + OrderEvery;

        // Killed collectors (once per visit): the creditor remembers.
        if (!_killedOne && world.Platoons.Find((int)v.Platoon) is { } p && world.Squads.Find(p.SquadId) is { } sq
            && sq.Members.Any(m => world.Characters.TryResolveNext(m, out int s) && WorldInfo.Dead(world, s)))
        {
            _killedOne = true;
            sys.Relation(world, debt.Creditor, -15, "debt collectors killed (Rent & Ruin)");
        }

        var up = crew.Where(m => SlotOf(world, m) is int s && s >= 0 && !WorldInfo.Down(world, s) && world.Characters.Cold(s) is { CarriedBy.IsNone: true }).ToList();
        if (up.Count == 0)
        {
            Finish(world, v, debt, VisitOutcome.CollectorsBeaten);
            return;
        }

        var targets = v.Targets.Select(t => WorldInfo.ParseId(t)).OfType<CharacterId>()
            .Select(id => (Id: id, Slot: WorldInfo.LivingPlayer(world, id))).Where(t => t.Slot >= 0).ToList();
        var standing = targets.Where(t => !WorldInfo.Down(world, t.Slot) && world.Characters.Cold(t.Slot) is { IsImprisoned: false, CarriedBy.IsNone: true }).ToList();
        if (targets.Count == 0)
        {
            Finish(world, v, debt, VisitOutcome.TenantAbsent);
            return;
        }

        if (standing.Count == 0)
        {
            Stop(world, crew);
            sys.State.Visit = v with { Stage = VisitStage.Collecting, StageAt = now };
            return;
        }

        // The tenant got away: beyond 300 m of every collector for a minute (game ticks at 30 a second).
        var tenantAt = WorldInfo.Position(world, targets[0].Slot);
        float nearest = up.Min(m => WorldInfo.Flat(WorldInfo.Position(world, SlotOf(world, m)), tenantAt));
        _awayTicks = nearest > Leash ? _awayTicks + OrderEvery : 0;
        if (_awayTicks >= TicksAwayToGiveUp || now - v.StageAt > 2.0)
        {
            Stop(world, crew);
            Finish(world, v, debt, VisitOutcome.TenantAbsent);
            return;
        }

        // Each standing collector on the nearest standing target (the tenant first when equally near): the hunt's attack, re-sent while they stand.
        var groups = new Dictionary<CharacterId, List<CharacterId>>();
        foreach (var m in up)
        {
            var mAt = WorldInfo.Position(world, SlotOf(world, m));
            var best = standing.OrderBy(t => WorldInfo.Flat(WorldInfo.Position(world, t.Slot), mAt)).First();
            if (!groups.TryGetValue(best.Id, out var g)) groups[best.Id] = g = [];
            g.Add(m);
        }

        foreach (var (target, fighters) in groups)
            world.Defer(new AttackOrder(fighters, target) { Tick = world.Tick + 1, Source = TaskSource.Npc });
    }

    void Resolve(World world, VisitRecord v, Debt debt, TalkChoice choice, CharacterId boss)
    {
        var r = sys.Rules;
        var t = Visit.Talk(debt, world.Player.Money, choice, r);
        if (t.Paid > 0)
        {
            long paid = sys.Charge(world, Math.Min(t.Paid, world.Player.Money));
            debt = DebtBook.Pay(debt, paid).Item1;
            sys.State.Debts[debt.Id] = debt;
            world.Post(Messages.DebtPaid(sys.CreditorName(debt.Creditor), paid, debt.Balance));
        }

        _answer = null;
        if (!t.Beating || debt.Cleared)
        {
            if (SlotOf(world, boss) >= 0) world.Bark(boss, debt.Cleared ? "Pleasure doing business." : "That will do, for now. Same time next week.");
            Finish(world, v, debt, VisitOutcome.Paid);
            return;
        }

        if (SlotOf(world, boss) >= 0) world.Bark(boss, "Then we'll take it out of your hide.");
        sys.State.Visit = v with { Stage = VisitStage.Beating, StageAt = world.GameHours };
        _nextOrder = 0;
        _awayTicks = 0;
    }

    void Collect(World world, VisitRecord v, Debt debt, List<CharacterId> crew, CharacterId boss, int tenant)
    {
        var data = sys.Data;
        long money = 0, credited = 0;
        int goods = 0;
        int bossSlot = SlotOf(world, boss);
        if (tenant >= 0 && debt.Open && world.Characters.Cold(tenant) is { Inventory: { } inv })
        {
            int site = sys.SiteOf(debt) is int s && s >= 0 ? s : WorldInfo.NearestSite(data, WorldInfo.Position(world, tenant));
            var market = sys.Trade?.Market(world);
            var terms = new Trader(site, sys.FactionIndex(debt.Creditor));
            var owned = new List<(ItemInstance Item, Inventory Owner, string Key)>();
            void Gather(Inventory from, bool worn)
            {
                foreach (var item in from.Items)
                {
                    bool carried = item.Section is "main" or "backpack_content";
                    if (carried || worn && sys.Rules.StripWornGear && item.Section != "backpack_attach") owned.Add((item, from, $"{owned.Count}"));
                }
            }

            Gather(inv, worn: true);
            if (inv.Backpack?.Contents is { } bag) Gather(bag, worn: false);
            var priced = owned.Select(o =>
            {
                long value = 0;
                try { value = market?.StackPrice(o.Item, true, terms, world.Player.Faction) ?? 0; }
                catch { value = 0; }
                return new Good(o.Key, value);
            }).ToList();
            var take = Collection.Take(debt.Balance, world.Player.Money, priced);
            money = sys.Charge(world, take.Money);
            Inventory? into = bossSlot >= 0 ? world.Characters.Cold(bossSlot)?.Inventory : null;
            foreach (var g in take.Goods)
            {
                var o = owned[int.Parse(g.Key)];
                if (into is not null) InventoryCommands.MoveUnits(o.Owner, o.Item, o.Item.Quantity, into);
                else o.Owner.Remove(o.Item);
                goods++;
            }

            credited = take.Credited;
            debt = DebtBook.Pay(debt, credited).Item1;
            sys.State.Debts[debt.Id] = debt;
        }

        // Dead people don't pay: the downed are patched up (every open wound closed).
        bool patched = false;
        var constants = data.Bodies.Constants;
        foreach (string t in v.Targets)
        {
            if (WorldInfo.ParseId(t) is not { } id || WorldInfo.LivingPlayer(world, id) is not (int s and >= 0)) continue;
            if (world.Characters.Cold(s)?.Medical is not { } med) continue;
            for (int i = 0; i < 64 && med.CloseWound(1000, 100, 100, constants); i++) patched = true;
        }

        if (bossSlot >= 0) world.Bark(boss, Messages.CollectedBark(credited));
        if (patched) world.Post(Messages.PatchedUp);
        world.Post(Messages.Collected(sys.CreditorName(debt.Creditor), money, goods, credited, debt.Balance));
        Finish(world, v, debt, VisitOutcome.CollectorsWon);
    }

    /// <summary>The visit's outcome is booked on the debt; the crew turns to leave.</summary>
    void Finish(World world, VisitRecord v, Debt debt, VisitOutcome outcome)
    {
        double now = world.GameHours;
        debt = DebtBook.AfterVisit(debt, outcome, now, sys.Rules);
        sys.State.Debts[debt.Id] = debt;
        string creditor = sys.CreditorName(debt.Creditor);
        switch (outcome)
        {
            case VisitOutcome.CollectorsBeaten:
                sys.Relation(world, debt.Creditor, -5, "debt collectors beaten (Rent & Ruin)");
                world.Post(Messages.CollectorsBeaten(creditor, debt.Balance));
                Chronicle.Add($"{Who(debt)} beat off the debt collectors sent for {creditor}.", null, 65, true, "CollectorsBeaten");
                break;
            case VisitOutcome.CollectorsWon:
                Chronicle.Add($"Debt collectors for {creditor} beat {Who(debt)} down and took what was owed.", null, 60, true, "CollectorsWon");
                break;
            case VisitOutcome.TenantAbsent:
                world.Post(Messages.TenantAbsent(creditor));
                break;
        }

        if (debt.Cleared) sys.DebtCleared(world, debt);
        sys.State.Visit = v with { Stage = VisitStage.Leaving, StageAt = now, Outcome = outcome };
        CloseGuard(now);
        _nextOrder = 0;
    }

    const BindingFlags DialogueFlags = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    static readonly MethodInfo? SystemOf = typeof(World).GetMethod("SystemOf", DialogueFlags)?.MakeGenericMethod(typeof(DialogueSystem));
    /// <summary>Internal <c>DialogueSystem.Start(World, CharacterId npc, CharacterId player, int ev, bool quiet = false, bool playerStarted = false,
    /// int seat = -1)</c> (Meitou 0.28: the seat whose window shows it; -1 the seat whose camera is nearest the player character).</summary>
    static readonly MethodInfo? StartTalk = typeof(DialogueSystem).GetMethod("Start", DialogueFlags, null,
        [typeof(World), typeof(CharacterId), typeof(CharacterId), typeof(int), typeof(bool), typeof(bool), typeof(int)], null);
    /// <summary>Private <c>DialogueSystem.InOpenTalk(CharacterId)</c> (Meitou 0.28, which keeps a conversation per player seat): whether someone is in an
    /// open conversation. It replaced the single-conversation <c>InConversation</c>.</summary>
    static readonly MethodInfo? InOpenTalk = typeof(DialogueSystem).GetMethod("InOpenTalk", DialogueFlags, null, [typeof(CharacterId)], null);
    /// <summary>Private <c>DialogueSystem._opens</c> (Meitou 0.28): the open conversation of each seat's window. <c>Start</c> replaces the one a window
    /// shows, so the demand talk opens only while no window shows one (what the old <c>InConversation</c> said).</summary>
    static readonly FieldInfo? Opens = typeof(DialogueSystem).GetField("_opens", BindingFlags.Instance | BindingFlags.NonPublic) is { } f
        && typeof(System.Collections.ICollection).IsAssignableFrom(f.FieldType) ? f : null;

    /// <summary>The first member the demand conversation's fallback needs that this game lacks, or null (for the check program).</summary>
    internal static string? TalkMissing() =>
        SystemOf is null ? "World.SystemOf<T>()"
        : StartTalk is null ? "DialogueSystem.Start(World, CharacterId, CharacterId, int, bool, bool, int)"
        : InOpenTalk is null ? "DialogueSystem.InOpenTalk(CharacterId)"
        : Opens is null ? "DialogueSystem._opens" : null;

    /// <summary>Opens the demand conversation (the fallback above). True when a conversation is open afterwards (or was already).</summary>
    static bool OpenTalk(World world, CharacterId boss, CharacterId tenant)
    {
        try
        {
            if (SystemOf?.Invoke(world, null) is not DialogueSystem ds || StartTalk is null || InOpenTalk is null || Opens is null) return true;   // cannot: leave it to the timeout
            if (Opens.GetValue(ds) is System.Collections.ICollection { Count: > 0 }) return true;   // a window already shows a conversation
            StartTalk.Invoke(ds, [world, boss, tenant, 1, true, false, -1]);   // event 1, quiet, not started by the player, the seat nearest the tenant
            bool open = InOpenTalk.Invoke(ds, [boss]) is true;
            RentMod.Log($"visit: the boss stood by the tenant with no conversation open; the mod opened it: {(open ? "open" : "the game refused")}");
            return true;
        }
        catch (Exception e)
        {
            RentMod.Log($"visit: opening the conversation failed: {e.GetBaseException().Message}");
            return true;
        }
    }

    static string Who(Debt d) => d.TenantName.Length > 0 ? d.TenantName : "the tenant";

    void CloseGuard(double now)
    {
        for (int i = sys.State.Guards.Count - 1; i >= 0; i--)
            if (sys.State.Guards[i].End is null) sys.State.Guards[i] = sys.State.Guards[i] with { End = now };
    }

    /// <summary>The visit could not happen: the crew goes, the visit is tomorrow (no failed visit is counted).</summary>
    internal void Retry(World world, Debt debt, string why)
    {
        RentMod.Log($"visit {debt.Id} put off: {why}");
        sys.State.Debts[debt.Id] = DebtBook.Retry(debt, world.GameHours);
        if (V is { } v) Remove(world, v);
    }

    void End(World world, VisitRecord v)
    {
        CloseGuard(world.GameHours);
        sys.State.Visit = null;
    }

    /// <summary>Takes the crew out of the world (the game's own Despawn; by hand if that is missing or throws) and ends the visit. SlowWorld only.</summary>
    internal void Remove(World world, VisitRecord v)
    {
        // Only ever the crew: after an import the saved platoon id can name another faction's platoon of the new world (the import leaves the crew
        // behind and the new world numbers its platoons afresh).
        if (world.Platoons.Find((int)v.Platoon) is { } p && p.Faction == sys.Data.FactionIndex(Ids.FactionCollectors))
        {
            bool done = false;
            if (sys.Pop is { } pop && Despawn is not null)
            {
                try
                {
                    Despawn.Invoke(pop, [world, p, false, true, PlatoonGone.Despawned, -1]);   // not killed, uniques released: the engine's defaults
                    done = true;
                }
                catch (Exception e)
                {
                    RentMod.LogError($"despawn by the game failed, removing by hand: {e.GetBaseException().Message}");
                }
            }

            if (!done)
            {
                if (world.Squads.Find(p.SquadId) is { } squad)
                {
                    foreach (var m in squad.Members.ToList())
                    {
                        world.Uniques.Left(m);
                        world.Characters.Remove(m);
                    }

                    world.Squads.Remove(squad.Id);
                }

                world.Platoons.Remove(p.Id);
            }
        }

        End(world, v);
    }

    static void Stop(World world, List<CharacterId> crew)
    {
        if (crew.Count > 0) world.Defer(new StopCommand(crew) { Tick = world.Tick + 1 });
    }

    /// <summary>The debt was paid off while the crew was on its way or at work: they stop and leave.</summary>
    internal void CallOff(World world)
    {
        if (V is not { } v) return;
        if (world.Platoons.Find((int)v.Platoon) is { } p) Stop(world, Crew(world, p, out var boss));
        sys.State.Visit = v with { Stage = VisitStage.Leaving, StageAt = world.GameHours, Outcome = VisitOutcome.Paid };
        CloseGuard(world.GameHours);
        _nextOrder = 0;
    }

    /// <summary>The answer from the conversation (a dialogue effect, serial; the game is paused while the window is open).</summary>
    internal void Answer(TalkChoice choice)
    {
        RentMod.Log($"visit: the tenant answered {choice}{(V is { Stage: VisitStage.Talking } ? "" : $" (ignored: stage {V?.Stage})")}");
        if (V is { Stage: VisitStage.Talking }) _answer = choice;
    }

    /// <summary>Whoever of yours hits a collector steps in: they are beaten down too (report 9.2 step 4); hitting them during the talk starts it.</summary>
    internal void Hit(World world, in CombatHit hit)
    {
        if (V is not { } v || v.Stage is not (VisitStage.Talking or VisitStage.Beating or VisitStage.Coming)) return;
        if (world.Platoons.Find((int)v.Platoon) is not { } p || world.Squads.Find(p.SquadId) is not { } squad || !squad.Members.Contains(hit.Victim)) return;
        if (!world.Characters.TryResolveNext(hit.Attacker, out int a) || world.Characters.Cold(a) is not { IsPlayer: true }) return;
        string who = WorldInfo.Text(hit.Attacker);
        var next = v.Targets.Contains(who) ? v : v with { Targets = [.. v.Targets, who] };
        if (v.Stage != VisitStage.Beating) next = next with { Stage = VisitStage.Beating, StageAt = world.GameHours };
        if (!ReferenceEquals(next, v))
        {
            sys.State.Visit = next;
            for (int i = sys.State.Guards.Count - 1; i >= 0; i--)
                if (sys.State.Guards[i].End is null && !sys.State.Guards[i].Targets.Split(',').Contains(who))
                    sys.State.Guards[i] = sys.State.Guards[i] with { Targets = sys.State.Guards[i].Targets + "," + who };
        }
    }

    /// <summary>The people the fight guard protects now: blunted while the fight runs, shielded from death through every open guard window.</summary>
    internal (List<CharacterId> Blunted, List<CharacterId> Shielded) Guarded(World world)
    {
        var r = sys.Rules;
        double now = world.GameHours;
        sys.State.Guards.RemoveAll(g => g.End is { } end && now > end + r.GuardHoursAfterVisit);
        var shielded = sys.State.Guards.Where(g => g.Protects(now, r)).SelectMany(g => g.Targets.Split(',', StringSplitOptions.RemoveEmptyEntries))
            .Select(t => WorldInfo.ParseId(t)).OfType<CharacterId>().Distinct().ToList();
        var blunted = !r.CollectorsMayKill && V is { Stage: VisitStage.Beating or VisitStage.Collecting } v
            ? v.Targets.Select(t => WorldInfo.ParseId(t)).OfType<CharacterId>().ToList() : [];
        return (blunted, shielded);
    }

    /// <summary>After a load: a visit that was running is ended (its crew removed), and the debt is visited tomorrow instead.</summary>
    internal void CancelAfterLoad(World world)
    {
        if (V is not { } v) return;
        if (sys.State.Debts.TryGetValue(v.Debt, out var debt))
        {
            sys.State.Debts[debt.Id] = DebtBook.Retry(debt, world.GameHours);
            world.Post("The debt collectors left while you were away. They will be back tomorrow.");
        }

        Remove(world, v);
    }
}
