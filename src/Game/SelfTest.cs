using System.Collections;
using System.Numerics;
using Meitou.Simulation;
using Meitou.Simulation.Dialogue;
using Meitou.Simulation.Factions;
using RentAndRuin.Core;

namespace RentAndRuin.Game;

/// <summary>
/// An engine check for the headless loader (<c>meitou-tools mod-check</c>, plan spikes S1, S2, S3, S4 and S6), run ONLY when a file
/// <c>selftest.txt</c> sits in the mod's folder (never shipped). On a real save it:
/// <list type="number">
/// <item>leases the house for sale nearest your people and drops two stacks of items on its floor;</item>
/// <item>slides the lease to eviction with an empty purse, checks the house goes back to its town, for sale again at the same price with its
/// furniture back, that the items went to the impound, and buys them back into a character's bag;</item>
/// <item>opens a 5,000 cat debt, puts 300 cats in the purse, sends a crew (spawned close), waits for the call and the conversation, picks the reply
/// "I can't pay." through the engine's own DialogueChoice, and follows the beating, the collection and the patching up;</item>
/// <item>removes the crew.</item>
/// </list>
/// Every result is a log line starting "SELFTEST". Deterministic (the checker compares runs and thread counts). Reset for every new world.
/// </summary>
internal static class SelfTest
{
    internal static bool Active;

    /// <summary>selftest.txt's text: "novisit" stops after the house checks; "nochoice" sends no reply picks (the talk times out).</summary>
    internal static string Options = "";

    const string IronPlates = "42159-gamedata.base", Katana = "476-gamedata.base";

    static int s_phase;
    static long s_t0 = -1, s_waitFrom, s_nextChoice;
    static string? s_house, s_debt;
    static long s_price, s_moneyBefore, s_balanceBefore;
    static int s_pass, s_fail, s_dropped, s_choices;
    static string s_tenant = "";
    static float[]? s_relations;
    static long s_relationChanges;

    internal static void Reset()
    {
        (s_phase, s_t0, s_waitFrom, s_nextChoice, s_house, s_debt, s_price, s_moneyBefore, s_balanceBefore) = (0, -1, 0, 0, null, null, 0, 0, 0);
        (s_pass, s_fail, s_dropped, s_choices, s_tenant) = (0, 0, 0, 0, "");
        s_lastStage = (VisitStage)(-1);
        Collectors.TestSpawnMetres = null;
        Chronicle.Kept = Chronicle.Refused = 0;
        s_relations = null;
        s_relationChanges = 0;
    }

    /// <summary>The whole relation table (it lives in the game data, shared by every world mod-check runs in one process).</summary>
    static float[] Relations(RentSystem sys)
    {
        var r = sys.Data.Relations;
        var all = new float[r.Count * r.Count];
        for (int a = 0; a < r.Count; a++)
            for (int b = 0; b < r.Count; b++)
                all[a * r.Count + b] = r.Get(a, b);
        return all;
    }

    static void RelationReport(RentSystem sys)
    {
        if (s_relations is null) return;
        var r = sys.Data.Relations;
        var now = Relations(sys);
        var moved = new List<string>();
        for (int i = 0; i < now.Length && i < s_relations.Length; i++)
            if (now[i] != s_relations[i])
                moved.Add($"{r.Factions[i / r.Count].Name} -> {r.Factions[i % r.Count].Name}: {s_relations[i]:0.#} -> {now[i]:0.#}");
        Note($"relations: {moved.Count} values moved during the test (table changes {r.Changes - s_relationChanges}){(moved.Count > 0 ? ": " + string.Join("; ", moved.Take(12)) : "")}");
    }

    static void Result(bool ok, string what)
    {
        if (ok) s_pass++;
        else s_fail++;
        RentMod.Log($"SELFTEST {(ok ? "PASS" : "FAIL")} {what}");
    }

    static void Note(string what) => RentMod.Log($"SELFTEST note {what}");

    internal static void Step(World world, RentSystem sys)
    {
        if (s_t0 < 0)
        {
            s_t0 = world.Tick;
            s_relations = Relations(sys);
            s_relationChanges = sys.Data.Relations.Changes;
        }
        long t = world.Tick - s_t0;
        try
        {
            switch (s_phase)
            {
                case 0 when t >= 5:
                    Rent(world, sys);
                    return;
                case 1 when t >= 20:
                    Evict(world, sys);
                    return;
                case 2:
                    if (sys.State.PendingReturns.Count > 0 && t - s_waitFrom < 400) return;
                    Returned(world, sys);
                    return;
                case 3 when Options.Contains("novisit"):
                    Note("visit skipped (novisit)");
                    s_phase = 99;
                    return;
                case 3:
                    StartVisit(world, sys, t);
                    return;
                case 4:
                    WatchVisit(world, sys, t);
                    return;
                case 99:
                    Collectors.TestSpawnMetres = null;
                    RelationReport(sys);
                    Note($"Recap chronicle: {(Chronicle.Available ? "found" : "not loaded")}, {Chronicle.Kept} moments kept, {Chronicle.Refused} refused");
                    RentMod.Log($"SELFTEST DONE {s_pass} passed, {s_fail} failed");
                    s_phase = 100;
                    return;
            }
        }
        catch (Exception e)
        {
            Result(false, $"phase {s_phase} threw {e.GetType().Name}: {e.Message} at {e.StackTrace?.Split('\n').FirstOrDefault()?.Trim()}");
            s_phase = 99;
        }
    }

    static void Rent(World world, RentSystem sys)
    {
        s_house = Nearest(world, sys);
        if (s_house is null)
        {
            RentMod.Log("SELFTEST SKIP no house for sale near your people in this save");
            s_phase = 99;
            return;
        }

        var q = sys.QuoteFor(world, s_house);
        s_price = q.SalePrice;
        Note($"house {s_house} {q.House} in {q.Town}: sale {q.SalePrice}, rent {q.Rent}/{q.PeriodHours}h, deposit {q.Deposit}, town {q.TownFactor:0.##} "
            + $"standing {q.StandingFactor:0.##} economy {q.EconomyFactor:0.###}; furniture {Furniture(world, s_house)}");
        Note("before renting: " + SaleDiagnosis(world, s_house));
        world.Player.Money = q.ToSign + 50_000;
        long before = world.Player.Money;
        sys.ApplyNow(world, new RentHouse(s_house, "") { Tick = world.Tick });
        var lease = sys.State.Leases.Values.FirstOrDefault(l => l.Building == s_house);
        Result(lease is not null && world.Fixtures.OwnsBuilding(s_house, world.Player.Faction) && world.Fixtures.IsEmptied(s_house),
            $"rent: lease {lease?.Id}, owned {world.Fixtures.OwnsBuilding(s_house, world.Player.Faction)}, emptied {world.Fixtures.IsEmptied(s_house)}");
        Result(before - world.Player.Money == q.ToSign, $"rent: the purse fell by {before - world.Player.Money} (deposit + first period {q.ToSign})");
        Result(world.Fixtures.SalePrice(s_house, world.Player.Faction) is null, "rent: no longer for sale while leased");
        Note("after renting: " + SaleDiagnosis(world, s_house));

        // Two stacks on the house's floor: the first point of a 1 m grid round the house's origin that the sight map puts in one of its rooms.
        if (Houses.Building(sys.Data, lease?.Site ?? -1, s_house) is { } b && Inside(world, s_house, b.Position) is { } spot)
        {
            Note($"a point inside the house: {spot.X / WorldInfo.Metre:0.0},{spot.Z / WorldInfo.Metre:0.0} m");
            foreach (var (rec, n, quality) in new[] { (IronPlates, 10, 50f), (Katana, 1, 70f) })
                if (sys.Data.Items.Create(rec, n, quality) is { } item)
                {
                    world.GroundItems.Drop(item, spot, 0);
                    s_dropped++;
                }
        }
        else Note("no point inside the house was found near its origin");

        s_phase = 1;
    }

    static void Evict(World world, RentSystem sys)
    {
        world.Player.Money = 0;
        sys.ApplyNow(world, new DebugRent("due", "") { Tick = world.Tick });
        var states = new List<string>();
        for (int i = 0; i < 12; i++)
        {
            var l = sys.State.Leases.Values.First(x => x.Building == s_house);
            states.Add(l.State.ToString());
            if (!l.Active) break;
            sys.ApplyNow(world, new DebugRent("lapse", "") { Tick = world.Tick });
        }

        var ev = sys.State.Leases.Values.First(x => x.Building == s_house);
        Result(ev.State == LeaseState.Evicted, $"eviction: {string.Join(" > ", states.Distinct())}");
        Result(sys.State.PendingReturns.ContainsKey(ev.Id), "eviction: the house waits to go back");
        Result(sys.State.Debts.Values.Any(d => d.Lease == ev.Id), $"eviction: a debt opened ({sys.State.Debts.Values.FirstOrDefault(d => d.Lease == ev.Id)?.Balance} cats)");
        s_waitFrom = world.Tick - s_t0;
        s_phase = 2;
    }

    static void Returned(World world, RentSystem sys)
    {
        bool owned = world.Fixtures.OwnsBuilding(s_house!, world.Player.Faction);
        long? again = world.Fixtures.SalePrice(s_house!, world.Player.Faction);
        Result(!owned, $"return: the house is the town's again (owned by the player: {owned}; owner faction {world.Fixtures.PropertyOwner(s_house!)})");
        Result(again == s_price, $"return: for sale again at {again} (before {s_price})");
        if (again != s_price) Note("why not for sale: " + SaleDiagnosis(world, s_house!));
        Result(!world.Fixtures.IsEmptied(s_house!), $"return: its furniture is back ({Furniture(world, s_house!)})");

        var lot = sys.State.Impound.Values.FirstOrDefault(l => !l.Closed);
        if (s_dropped > 0)
        {
            Result(lot is not null && lot.Items.Count == s_dropped,
                $"impound: {lot?.Items.Count ?? 0} of {s_dropped} stacks taken ({string.Join(", ", lot?.Items.Select(i => $"{i.Name} x{i.Quantity} q{i.Quality:0} worth {i.Value}") ?? [])}), fee {(lot is null ? 0 : Impound.BuyBackPrice(lot, sys.Rules))}");
            if (lot is not null)
            {
                int inTown = ImpoundStore.InTown(world, sys.Data, lot.Town);
                Note($"a player character is {(inTown >= 0 ? "" : "NOT ")}in the impound's town");
                if (inTown >= 0)
                {
                    int Has() => world.Characters.Cold(inTown)?.Inventory?.All().Count(i => i.Record is IronPlates or Katana) ?? 0;
                    int had = Has();
                    world.Player.Money = 100_000;
                    sys.ApplyNow(world, new BuyBack(lot.Id) { Tick = world.Tick });
                    bool closed = sys.State.Impound[lot.Id].Closed;
                    int now = Has(), dropped = world.GroundItems.All.Count(g => g.Item.Record is IronPlates or Katana);
                    Result(closed && now + dropped > had, $"impound: bought back ({now - had} stacks in the bag, {dropped} at the feet), lot closed {closed}");
                }
            }
        }
        else Note("no items were dropped (the house's origin is not in its rooms): the impound was not tried");

        s_phase = 3;
    }

    static void StartVisit(World world, RentSystem sys, long t)
    {
        // A real debt to collect: 5,000 cats, with 300 in the purse (so the share is not offered and "It's all I have" is).
        sys.ApplyNow(world, new DebugRent("debt", "5000") { Tick = world.Tick });
        var debt = sys.State.Debts.Values.Where(d => d.Open && d.Principal == 5000).OrderBy(d => d.OpenedAt).Last();
        s_debt = debt.Id;
        s_tenant = debt.Tenant;
        world.Player.Money = 300;
        (s_moneyBefore, s_balanceBefore) = (300, debt.Balance);
        Collectors.TestSpawnMetres = 30;
        sys.ApplyNow(world, new DebugRent("collectors", debt.Id) { Tick = world.Tick });
        Result(sys.State.Visit is not null, $"visit: started for {debt.Id} ({sys.State.Visit?.Stage}, platoon {sys.State.Visit?.Platoon}, crew {sys.State.Visit?.Size})");
        s_waitFrom = t;
        s_phase = sys.State.Visit is null ? 99 : 4;
    }

    /// <summary>The engine's sale conditions for a building (its private property record read by reflection, names of Meitou 0.23.1).</summary>
    static string SaleDiagnosis(World world, string key)
    {
        const System.Reflection.BindingFlags F = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public;
        try
        {
            var reg = world.Fixtures;
            var props = reg.GetType().GetField("_properties", F)?.GetValue(reg) as System.Collections.IDictionary;
            if (props is null || !props.Contains(key)) return "no property record";
            var p = props[key]!;
            object? Get(string n) => p.GetType().GetProperty(n, F)?.GetValue(p) ?? p.GetType().GetField(n, F)?.GetValue(p);
            var parts = new List<string> { $"owner {Get("Owner")}", $"purchased {Get("Purchased")}", $"site {Get("Site")}" };
            if (Get("Building") is Meitou.Data.World.TownBuilding b)
            {
                string t = reg.ResidentsTemplate(b);
                var rec = t.Length == 0 ? null : RentSystem.Current?.Data.Db.Find(t);
                parts.Add($"residents template {(t.Length == 0 ? "none" : t)} (sell home {rec?.GetBool("sell home").ToString() ?? "no record"})");
                var stamps = reg.GetType().GetField("_residentStamps", F)?.GetValue(reg) as System.Collections.IDictionary;
                parts.Add($"stamped {stamps?.Contains(key)}; level template {b.ResidentsTemplate}");
            }
            parts.Add($"saved record {reg.Saved?.ContainsKey(key)}");
            return string.Join(", ", parts);
        }
        catch (Exception e)
        {
            return "diagnosis failed: " + e.Message;
        }
    }

    /// <summary>The engine's dialogue state: an open player conversation (with whom, its event), pending interrupts, bubbles.</summary>
    static string TalkState(World world)
    {
        const System.Reflection.BindingFlags F = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public;
        try
        {
            var ds = world.GetType().GetMethod("SystemOf", F)?.MakeGenericMethod(typeof(DialogueSystem)).Invoke(world, null);
            if (ds is null) return "no dialogue system";
            var t = ds.GetType();
            var open = t.GetField("_open", F)?.GetValue(ds);
            string o = open is null ? "none" : $"npc {open.GetType().GetField("Npc", F)?.GetValue(open)} event {open.GetType().GetField("Event", F)?.GetValue(open)}";
            int interrupts = (t.GetField("_interrupts", F)?.GetValue(ds) as System.Collections.ICollection)?.Count ?? -1;
            int bubbles = (t.GetField("_bubbles", F)?.GetValue(ds) as System.Collections.ICollection)?.Count ?? -1;
            var aq = t.GetField("_npcApproaches", F)?.GetValue(ds);
            var approaches = aq?.GetType().GetProperty("Count", F)?.GetValue(aq);
            var shown = (t.GetField("_shown", F)?.GetValue(ds) as System.Collections.ICollection)?.Count ?? -1;
            var pop = t.GetField("_population", F)?.GetValue(ds);
            var focus = pop?.GetType().GetProperty("Focus", F)?.GetValue(pop) as Vector3?;
            int tn = WorldInfo.ParseId(s_tenant) is { } tid ? WorldInfo.LivingPlayer(world, tid) : -1;
            string cam = focus is { } fv && tn >= 0 ? $"{Vector3.Distance(fv, world.Characters.Next[tn].Position) / WorldInfo.Metre:0} m" : $"focus {(focus is null ? "none" : "set")}";
            var sleep = typeof(DialogueSystem).GetMethod("SleepsThrough", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
            return $"tenant to camera focus {cam}; open conversation {o}; interrupts pending {interrupts}; bubble chains {bubbles}; shown {shown}; approaches {approaches}";
        }
        catch (Exception e)
        {
            return "failed: " + e.Message;
        }
    }

    static float BossDistance(World world, Meitou.Simulation.Factions.Platoon? p)
    {
        if (p is null || world.Squads.Find(p.SquadId) is not { } sq || !world.Characters.TryResolveNext(sq.Leader, out int b)) return -1;
        int t = WorldInfo.ParseId(s_tenant) is { } id ? WorldInfo.LivingPlayer(world, id) : -1;
        return t < 0 ? -1 : Vector3.Distance(world.Characters.Next[b].Position, world.Characters.Next[t].Position) / WorldInfo.Metre;
    }

    static string CrewState(World world, Meitou.Simulation.Factions.Platoon? p)
    {
        if (p is null || world.Squads.Find(p.SquadId) is not { } sq) return "gone";
        var parts = new List<string>();
        foreach (var m in sq.Members)
            if (world.Characters.TryResolveNext(m, out int sl) && world.Characters.Cold(sl) is { } c)
                parts.Add($"{(m == sq.Leader ? "leader " : "")}task {(Meitou.Simulation.Movement.CharacterTask)world.Characters.Next[sl].Task} behaviour {c.Ai?.Behaviour} in {c.InSomething}");
        return string.Join(" | ", parts);
    }

    static VisitStage s_lastStage = (VisitStage)(-1);
    static long s_talkFrom = long.MaxValue / 2;

    static void WatchVisit(World world, RentSystem sys, long t)
    {
        var v = sys.State.Visit;
        if (v is null)
        {
            Result(false, "visit: ended early");
            s_phase = 99;
            return;
        }

        if (v.Stage != s_lastStage)
        {
            if (v.Stage == VisitStage.Talking) s_talkFrom = world.Tick;
            Note($"visit stage {v.Stage} at tick {t - s_waitFrom}; {FightGuard.Describe()}");
            s_lastStage = v.Stage;
        }

        var p = world.Platoons.Find((int)v.Platoon);
        if (v.Stage == VisitStage.Talking && world.Tick - s_talkFrom < 12) Note($"talk +{world.Tick - s_talkFrom}: {TalkState(world)}");
        if (v.Stage == VisitStage.Talking && world.Tick >= s_nextChoice && s_choices % 3 == 0) Note($"talk state at tick {t - s_waitFrom}: {TalkState(world)}; crew {CrewState(world, p)}; boss-tenant {BossDistance(world, p):0.0} m");
        if (v.Stage == VisitStage.Talking && world.Tick >= s_nextChoice && s_choices < 40 && !Options.Contains("nochoice"))
        {
            // The offered replies, in order: "It's all I have." (money, not all), "I can't pay.", "Get lost." Index 1 is "I can't pay.".
            world.Defer(new DialogueChoice(1) { Tick = world.Tick + 1 });
            s_nextChoice = world.Tick + 30;
            s_choices++;
        }

        bool over = v.Stage is VisitStage.Leaving or VisitStage.Done;
        if (!over && t - s_waitFrom < 6000) return;

        var debt = sys.State.Debts[s_debt!];
        int tenant = WorldInfo.ParseId(s_tenant) is { } id ? WorldInfo.LivingPlayer(world, id) : -1;
        var med = tenant >= 0 ? world.Characters.Cold(tenant)?.Medical : null;
        Result(over, $"visit: reached {v.Stage} (outcome {v.Outcome}) after {t - s_waitFrom} ticks; {s_choices} reply picks sent");
        Result(tenant >= 0 && med is not { Dead: true }, $"visit: the tenant is alive (down {med?.Incapacitated}, blood {med?.Blood:0.#}, bleeding {med?.Bleeding:0.##})");
        Result(v.Outcome is VisitOutcome.CollectorsWon or VisitOutcome.CollectorsBeaten or VisitOutcome.Paid,
            $"visit: the debt went {s_balanceBefore} -> {debt.Balance}, the purse {s_moneyBefore} -> {world.Player.Money}, failed visits {debt.FailedVisits}, tier {debt.Tier}");
        Note(FightGuard.Describe());
        sys.ApplyNow(world, new DebugRent("endvisit", "") { Tick = world.Tick });
        Result(p is null || world.Platoons.Find(p.Id) is null, "visit: the crew was removed");
        s_phase = 99;
    }

    /// <summary>
    /// A point inside the house's room: the middle of the room's outline at its floor (the sight map's private room list, read by reflection),
    /// checked with the same test the impound uses. Null when the sight map has no room for the house (headless runs may build none).
    /// </summary>
    static Vector3? Inside(World world, string key, Vector3 origin)
    {
        const System.Reflection.BindingFlags F = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        var sight = world.Sight;
        // SightMap's private _roomOf (building key -> room) and _rooms (Meitou 0.23.1).
        var t = sight.GetType();
        var roomOf = t.GetField("_roomOf", F)?.GetValue(sight) as Dictionary<string, int>;
        var rooms = t.GetField("_rooms", F)?.GetValue(sight) as System.Collections.IList;
        Note($"sight map: {rooms?.Count ?? -1} rooms, this house {(roomOf is not null && roomOf.ContainsKey(key) ? "has" : "has no")} room");
        if (roomOf is null || rooms is null || !roomOf.TryGetValue(key, out int r) || r < 0 || r >= rooms.Count) return null;
        if (rooms[r]?.GetType().GetProperty("Volume")?.GetValue(rooms[r]) is not Meitou.Data.World.InteriorVolume v || v.Footprint.Length < 3) return null;
        var mid = Vector2.Zero;
        foreach (var p in v.Footprint) mid += p;
        mid /= v.Footprint.Length;
        foreach (float up in new[] { 5f, 15f, 30f })
        {
            var at = new Vector3(mid.X, v.YMin + up, mid.Y);
            int place = sight.PlaceAt(at);
            if (place >= 0 && sight.PlaceKey(place) == key) return at;
        }

        Note($"the room's middle {mid.X / WorldInfo.Metre:0.0},{mid.Y / WorldInfo.Metre:0.0} m is not found in it (floor {v.YMin:0}, top {v.YMax:0})");
        return null;
    }

    static string Furniture(World world, string key)
    {
        var f = world.Fixtures.OfBuilding(key);
        return $"{f.Count} fixtures: {string.Join(", ", f.GroupBy(x => x.Kind).Select(g => $"{g.Count()} {g.Key}"))}";
    }

    /// <summary>The intact house for sale nearest any of your people (registered towns only).</summary>
    static string? Nearest(World world, RentSystem sys)
    {
        if (Houses.Properties?.GetValue(world.Fixtures) is not IDictionary props) return null;
        var people = WorldInfo.PlayerCharacters(world);
        string? best = null;
        float bestD = float.MaxValue;
        foreach (string key in props.Keys.Cast<string>().OrderBy(k => k, StringComparer.Ordinal))
        {
            if (Houses.Info(world, sys.Data, key) is not { SalePrice: > 0, Ruin: false } h) continue;
            var b = Houses.Building(sys.Data, h.Site, key);
            if (b is null) continue;
            float d = people.Count == 0 ? 0 : people.Min(p => WorldInfo.Flat(p.At, b.Position));
            if (d < bestD) (best, bestD) = (key, d);
        }

        return best;
    }
}
