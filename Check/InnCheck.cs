using Meitou.Data.Save;
using Meitou.Simulation;
using Meitou.Simulation.Locks;
using RentAndRuin;
using RentAndRuin.Game;

/// <summary>
/// The "inn" check (0.2.5, Meitou 0.29.0): Meitou 0.29.0 keeps a paid bed per paying faction (BedSystem._paid keyed by (bed, faction)) and
/// BedSystem.Pay looks the payment up under the sleeper's own player faction. On a COPY of a save folder, with the mod's world system in the
/// world (as ImportCheck builds it): book a week at the inn nearest the player's people with the mod's own command, then let the game's
/// BedSystem.Pay charge a player character for one booked bed. It must be free (the booking found) and leave the money alone. Control: a bed
/// marked paid with the two-argument SetRentPaid (what 0.2.4 did) is charged again. Reads only the copy; the scratch folder is deleted.
/// </summary>
static class InnCheck
{
    internal static void Run(Action<bool, string> check, string saveFolder)
    {
        if (!File.Exists(Path.Combine(saveFolder, SaveFolder.QuickSaveName)))
        {
            check(false, $"inn: no save in {saveFolder}");
            return;
        }

        string work = Path.Combine(Path.GetTempPath(), $"rentandruin-inn-check-{Environment.ProcessId}");
        string copy = Path.Combine(work, "source");
        try
        {
            ImportCheck.CopyFolderTo(saveFolder, copy);
            var setup = ImportCheck.LoadSetupForChecks();
            var save = SaveGame.Load(SaveFolder.Open(copy));
            using var world = ImportCheck.OpenForChecks(setup, save, out var sys);
            world.TellReady(new WorldStart(WorldStartKind.Load, copy));
            if (world.Systems.OfType<BedSystem>().FirstOrDefault() is not { } beds)
            {
                check(false, "inn: the world has no BedSystem");
                return;
            }

            string? inn = null;
            for (int i = 0; i < 600 && inn is null; i++)
            {
                world.RunTick();
                if (i % 20 == 19) inn = NearestInn(world, sys, beds);
            }

            // The towns loaded around the player may have no paid beds (own, allied or bandit beds are free): look at the other towns, nearest
            // first, by moving the camera there (the game registers the fixtures of the towns near the camera).
            if (inn is null && WorldInfo.PlayerCharacters(world) is { Count: > 0 } ppl)
            {
                var from = ppl[0].At;
                var towns = Enumerable.Range(0, sys.Data.Sites.Count)
                    .Where(s => !world.Fixtures.IsRegistered(s) && sys.Data.Sites[s].Town.Type == Meitou.Data.Gameplay.TownType.Town
                        && sys.Data.Sites[s].Buildings.Count > 0)
                    .OrderBy(s => WorldInfo.Flat(sys.Data.Sites[s].Buildings[0].Position, from)).Take(12).ToList();
                foreach (int s in towns)
                {
                    world.Commands.Enqueue(new FocusCommand(sys.Data.Sites[s].Buildings[0].Position) { Tick = world.Tick });
                    for (int i = 0; i < 300 && !world.Fixtures.IsRegistered(s); i++) world.RunTick();
                    for (int i = 0; i < 20; i++) world.RunTick();
                    if ((inn = NearestInn(world, sys, beds)) is not null)
                    {
                        Console.WriteLine($"inn: found in {sys.Data.Sites[s].Town.Name} after moving the camera there");
                        break;
                    }
                }
            }

            if (inn is null)
            {
                int sites = 0, bedCount = 0, free = 0, refused = 0, paidBeds = 0, oneBed = 0;
                int me = world.Player.Faction;
                for (int s = 0; s < sys.Data.Sites.Count; s++)
                {
                    if (!world.Fixtures.IsRegistered(s)) continue;
                    sites++;
                    foreach (var bld in sys.Data.Sites[s].Buildings)
                    {
                        int n = 0;
                        foreach (var f in world.Fixtures.OfBuilding(bld.Key).Where(f => f.Kind == FixtureKind.Bed))
                        {
                            bedCount++;
                            int c = beds.Cost(world, f, me);
                            if (c == 0) free++; else if (c < 0) refused++; else { paidBeds++; n++; }
                        }
                        if (n == 1) oneBed++;
                    }
                }
                check(false, $"inn: no inn with rentable beds near the player's people in this save ({sites} registered sites, {bedCount} beds: {free} free, {refused} refused, {paidBeds} paid; {oneBed} buildings with one paid bed; player faction {me})");
                return;
            }

            int player = world.Player.Faction;
            var rentable = world.Fixtures.OfBuilding(inn).Where(f => f.Kind == FixtureKind.Bed)
                .Select(f => (Bed: f, Cost: beds.Cost(world, f, player))).Where(b => b.Cost > 0).OrderBy(b => b.Cost).ToList();
            var people = WorldInfo.PlayerCharacters(world);
            check(rentable.Count >= 2 && people.Count > 0, $"inn: {inn} has {rentable.Count} rentable beds (player faction {player}, {people.Count} people)");
            if (rentable.Count < 2 || people.Count == 0) return;

            world.Player.Money = 1_000_000;
            long before = world.Player.Money;
            sys.ApplyNow(world, new BookLodging(inn) { Tick = world.Tick });
            long paidForWeek = before - world.Player.Money;
            var booking = sys.State.Bookings.LastOrDefault(b => b.Building == inn);
            check(booking is { Beds: > 0 } && paidForWeek == booking.Paid && paidForWeek > 0,
                $"inn: booked a week for {booking?.Beds ?? 0} beds, {paidForWeek} cats taken (booking says {booking?.Paid ?? 0})");
            if (booking is null) return;

            var paid = beds.RentPaidByFaction.ToList();
            var booked = rentable.Take(booking.Beds).ToList();
            check(booked.All(b => paid.Any(p => p.Key.Bed == b.Bed.Id && p.Key.Faction == player)),
                $"inn: every booked bed is paid under the player's faction {player} ({paid.Count(p => p.Key.Faction == player)} entries; under faction 0: {paid.Count(p => p.Key.Faction == 0)})");

            int slot = people[0].Slot;
            long money = world.Player.Money;
            bool ok = beds.Pay(world, slot, booked[0].Bed, booked[0].Cost);
            check(ok && world.Player.Money == money,
                $"inn: the game's own bed payment for a booked bed is free (allowed {ok}, money {money} -> {world.Player.Money})");

            // Control: what 0.2.4 did (SetRentPaid without the faction) is not seen by 0.29.0's Pay, so the night is charged.
            var other = rentable.Skip(booking.Beds).FirstOrDefault();
            if (other.Bed is null)
            {
                Console.WriteLine("inn: control skipped (every rentable bed was booked)");
            }
            else
            {
                beds.SetRentPaid(other.Bed.Id, world.GameHours);
                money = world.Player.Money;
                ok = beds.Pay(world, slot, other.Bed, other.Cost);
                check(ok && world.Player.Money == money - other.Cost,
                    $"inn: control: a bed marked paid the 0.2.4 way (faction 0) is charged again ({money} -> {world.Player.Money}, cost {other.Cost})");
            }
        }
        catch (Exception e)
        {
            check(false, $"inn: {e.GetType().Name}: {e.Message} at {e.StackTrace?.Split('\n').FirstOrDefault()?.Trim()}");
        }
        finally
        {
            try { if (Directory.Exists(work)) Directory.Delete(work, recursive: true); }
            catch (Exception e) { Console.WriteLine($"inn: scratch folder {work} not removed: {e.Message}"); }
        }
    }

    /// <summary>The building nearest the player's people with at least two beds the player would pay for, in a registered town, or null.</summary>
    static string? NearestInn(World world, RentSystem sys, BedSystem beds)
    {
        var people = WorldInfo.PlayerCharacters(world);
        if (people.Count == 0) return null;
        var at = people[0].At;
        int player = world.Player.Faction;
        string? best = null;
        float bestD = float.MaxValue;
        for (int s = 0; s < sys.Data.Sites.Count; s++)
        {
            if (!world.Fixtures.IsRegistered(s)) continue;
            foreach (var b in sys.Data.Sites[s].Buildings)
            {
                float d = WorldInfo.Flat(b.Position, at);
                if (d >= bestD) continue;
                int n = world.Fixtures.OfBuilding(b.Key).Count(f => f.Kind == FixtureKind.Bed && beds.Cost(world, f, player) > 0);
                if (n >= 2) (best, bestD) = (b.Key, d);
            }
        }

        return best;
    }
}
