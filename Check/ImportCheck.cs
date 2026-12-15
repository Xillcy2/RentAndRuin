using Meitou.Content;
using Meitou.Data;
using Meitou.Data.Gameplay;
using Meitou.Data.Save;
using Meitou.Data.World;
using Meitou.Simulation;
using Meitou.Simulation.Population;
using Meitou.Simulation.Saving;
using Meitou.Simulation.Trading;
using RentAndRuin;
using RentAndRuin.Core;
using RentAndRuin.Game;

/// <summary>
/// The "import" check (0.2.1): Meitou's own save, import and load paths on a COPY of a save, with the mod's world system in the worlds, built
/// as meitou-tools mod-check builds its worlds (base game data plus RentAndRuin.mod, synchronous paths, no background population, one thread).
/// <list type="number">
/// <item>Load the copy, rent the house for sale nearest the player's people, open a debt and an impound lot, and save into a scratch folder
/// with the game's capture and writer (the mod's file written as the game writes it).</item>
/// <item>Import that save with the window's default ticks (Import Buildings on): the engine's import leaves the mod's file behind; the mod reads
/// it back from the save folder in Ready. The lease goes on, the house is still the player's, rent is billed, and MOVE OUT gives the house
/// back to its town.</item>
/// <item>Import it with Import Buildings off: the lease ends and the deposit comes back.</item>
/// </list>
/// Reads only the copy; writes only under the scratch folder, deleted at the end. Not part of "all": it needs a save and a minute or two.
/// </summary>
static class ImportCheck
{
    const RngPurpose Purpose = (RngPurpose)0x5245_4E54;

    internal sealed record Setup(PopulationData Data, IWalkability Walk, WorldLevelData Levels, Func<float, float, float> Height);

    internal static void Run(Action<bool, string> check, string saveName)
    {
        string saves = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Meitou", "save");
        string source = Path.Combine(saves, saveName);
        if (!File.Exists(Path.Combine(source, SaveFolder.QuickSaveName)))
        {
            check(false, $"import: no save {source}");
            return;
        }

        string work = Path.Combine(Path.GetTempPath(), $"rentandruin-import-check-{Environment.ProcessId}");
        string copy = Path.Combine(work, "source"), saved = Path.Combine(work, "rented");
        try
        {
            CopyFolder(source, copy);
            var setup = LoadSetup();
            Console.WriteLine($"import: data loaded; save {saveName} copied to {copy}");
            if (Rent(check, setup, copy, saved) is not { } r) return;
            LoadAgain(check, setup, saved, r);
            ImportWithBuildings(check, setup, saved, r);
            ImportWithoutBuildings(check, setup, saved, r);
            ImportFarAway(check, setup, saved, r);
        }
        catch (Exception e)
        {
            check(false, $"import: {e.GetType().Name}: {e.Message} at {e.StackTrace?.Split('\n').FirstOrDefault()?.Trim()}");
        }
        finally
        {
            try { if (Directory.Exists(work)) Directory.Delete(work, recursive: true); }
            catch (Exception e) { Console.WriteLine($"import: scratch folder {work} not removed: {e.Message}"); }
        }
    }

    /// <summary>What the first world rented and saved.</summary>
    sealed record Rented(string Lease, string House, int Site, long Deposit, string Debt, string Lot, string Tenant, string TenantName);

    static Rented? Rent(Action<bool, string> check, Setup setup, string copy, string saved)
    {
        var save = SaveGame.Load(SaveFolder.Open(copy));
        using var world = Open(setup, save, new SaveLoadOptions { Appearances = setup.Data.Appearances }, out var sys, out var loaded);
        world.TellReady(new WorldStart(WorldStartKind.Load, copy));
        Focus(world);

        string? house = null;
        for (int i = 0; i < 600 && house is null; i++)
        {
            world.RunTick();
            if (i % 20 == 19) house = NearestForSale(world, sys);
        }

        if (house is null)
        {
            check(false, "import: no house for sale near the player's people in this save (pick another save)");
            return null;
        }

        var q = sys.QuoteFor(world, house);
        var tick = world.Tick;
        world.Commands.Enqueue(new InspectBuildingCommand(house) { Tick = tick });
        world.ApplyPausedInterfaceCommands();
        check(world.Tick == tick && sys.Published.Selected is { Why: null } inspected && inspected.Key == house && inspected.ToSign == q.ToSign,
            "inspection while paused publishes the selected house's quote without advancing time");
        world.Commands.Enqueue(new InspectBuildingCommand(null) { Tick = tick });
        world.ApplyPausedInterfaceCommands();
        check(sys.Published.Selected is null, "inspection while paused clears the old house's quote when deselected");
        world.Player.Money = q.ToSign + 50_000;
        sys.ApplyNow(world, new RentHouse(house, "") { Tick = world.Tick });
        var lease = sys.State.Leases.Values.FirstOrDefault(l => l.Building == house);
        check(lease is { Active: true } && world.Fixtures.OwnsBuilding(house, world.Player.Faction),
            $"import: rented {q.House} in {q.Town} ({house}) for {q.Rent} a {(q.PeriodHours >= 168 ? "week" : "day")}, deposit {q.Deposit}");
        if (lease is null) return null;

        sys.ApplyNow(world, new DebugRent("debt", "1000") { Tick = world.Tick });
        var debt = sys.State.Debts.Values.Single(d => d.Open);
        var lot = Impound.Open(sys.State.NewId('I'), lease.Id, lease.Creditor, lease.Site, world.GameHours,
            [new ImpoundedItem("42159-gamedata.base", 10, 50, 500) { Name = "Iron Plates" }], sys.Rules) with { TownName = lease.TownName };
        sys.State.Impound[lot.Id] = lot;
        for (int i = 0; i < 30; i++) world.RunTick();
        world.TakeMessages();

        // The game's save: capture, the mods' files (what ModHost.CaptureSaveData writes), the writer.
        double h = world.GameHours;
        var clock = new SaveClock((int)Math.Floor(h / 24), world.Hour, (int)Math.Floor((h - Math.Floor(h)) * 60));
        var game = SaveCapture.CaptureState(world, setup.Data, clock, loaded, new SaveCaptureOptions { Levels = setup.Levels }, null);
        using (var m = new MemoryStream())
        {
            sys.Write(m);
            game.ModData[RentMod.Id] = ModSidecar.Write([(RentMod.SystemName, m.ToArray())]);
        }

        game.UpdateDerived();
        game.Write(saved);
        string file = Path.Combine(saved, "meitou-mods", RentMod.Id + ".dat");
        check(File.Exists(file), $"import: saved with the mod's file ({new FileInfo(file).Length} bytes)");
        return new Rented(lease.Id, house, lease.Site, lease.Deposit, debt.Id, lot.Id, lease.Tenant, lease.TenantName);
    }

    /// <summary>A plain load of the saved game (the game hands the mod its file, as ModHost.RestoreSaveData does): nothing changes there.</summary>
    static void LoadAgain(Action<bool, string> check, Setup setup, string saved, Rented r)
    {
        var save = SaveGame.Load(SaveFolder.Open(saved));
        using var world = Open(setup, save, new SaveLoadOptions { Appearances = setup.Data.Appearances }, out var sys, out _);
        if (save.ModData.TryGetValue(RentMod.Id, out var file) && ModSidecar.Entry(file, RentMod.SystemName) is { } entry) sys.Read(new MemoryStream(entry));
        world.TellReady(new WorldStart(WorldStartKind.Load, saved));
        var said = world.TakeMessages();
        var lease = sys.State.Leases.GetValueOrDefault(r.Lease);
        check(lease is { Active: true } && lease.Tenant == r.Tenant && sys.State.Debts.ContainsKey(r.Debt) && sys.State.Impound.ContainsKey(r.Lot)
              && !said.Any(s => s.Contains("import")),
            $"load: a plain load restores the ledger as before (lease {lease?.State.ToString() ?? "missing"}, tenant {lease?.Tenant}, {said.Count} messages)");
    }

    static void ImportWithBuildings(Action<bool, string> check, Setup setup, string saved, Rented r)
    {
        var imported = SaveImport.Filter(SaveGame.Load(SaveFolder.Open(saved)), ImportOptions.Default, setup.Data);
        check(imported.ModData.Count == 0, $"import (buildings on): the engine's import leaves every mod's file behind ({imported.ModData.Count} kept)");
        using var world = Open(setup, imported, new SaveLoadOptions { Appearances = setup.Data.Appearances }, out var sys, out _);
        // Control: what 0.2.0 was left with (it had no Ready): the engine's load hands the mod nothing.
        check(sys.State.Leases.Count == 0 && sys.State.Debts.Count == 0 && sys.State.Impound.Count == 0,
            $"import (buildings on): control: before Ready the mod holds nothing ({sys.State.Leases.Count} leases), as 0.2.0 was left");
        world.TellReady(new WorldStart(WorldStartKind.Import, saved));
        var said = world.TakeMessages();

        var lease = sys.State.Leases.GetValueOrDefault(r.Lease);
        check(lease is { Active: true }, $"import (buildings on): the lease came back ({lease?.State.ToString() ?? "missing"})");
        check(sys.State.Debts.GetValueOrDefault(r.Debt) is { Open: true } d && d.Balance > 0, "import (buildings on): the debt came back");
        check(sys.State.Impound.GetValueOrDefault(r.Lot) is { Closed: false } lot && lot.Items.Count == 1, "import (buildings on): the impound lot came back");
        check(Houses.Owned(world, setup.Data, r.House, r.Site).Ours, $"import (buildings on): the house is still the player's (its town registered yet: {world.Fixtures.IsRegistered(r.Site)})");
        check(said.Any(s => s.Contains("came along with the import")), $"import (buildings on): the player is told ({string.Join(" | ", said)})");
        string name = WorldInfo.LivingPlayer(world, WorldInfo.ParseId(lease?.Tenant ?? "") ?? default) is int ts and >= 0 ? world.Characters.Cold(ts)?.Name ?? "" : "";
        check(r.TenantName.Length == 0 || name == r.TenantName, $"import (buildings on): the tenant is {r.TenantName} again (id {r.Tenant} -> {lease?.Tenant}: {name})");
        if (lease is null) return;

        // Rent is billed again: due now.
        long before = world.Player.Money = 100_000;
        sys.ApplyNow(world, new DebugRent("due", "") { Tick = world.Tick });
        check(before - world.Player.Money == lease.Rent, $"import (buildings on): rent is billed ({before - world.Player.Money} of {lease.Rent})");

        // MOVE OUT while the house's town is not back in the world: the lease ends at once, the house waits for its town.
        sys.ApplyNow(world, new MoveOutLease(r.Lease) { Tick = world.Tick });
        if (!world.Fixtures.IsRegistered(r.Site))
        {
            for (int i = 0; i < 5 && !world.Fixtures.IsRegistered(r.Site); i++) world.RunTick();
            if (!world.Fixtures.IsRegistered(r.Site))
                check(sys.State.Leases[r.Lease].State == LeaseState.Ended && sys.State.PendingReturns.ContainsKey(r.Lease)
                      && Houses.Owned(world, setup.Data, r.House, r.Site).Ours,
                    "import (buildings on): MOVE OUT with its town not back yet: the lease ended, the house waits for its town");
            else Console.WriteLine("import: note: the town came back within 5 ticks, the wait was not seen");
        }
        else Console.WriteLine("import: note: the town was already back, the wait was not seen");

        Focus(world);
        for (int i = 0; i < 600 && sys.State.PendingReturns.Count > 0; i++) world.RunTick();
        check(sys.State.Leases[r.Lease].State == LeaseState.Ended && sys.State.PendingReturns.Count == 0
              && !world.Fixtures.OwnsBuilding(r.House, world.Player.Faction),
            $"import (buildings on): MOVE OUT ended the lease and gave the house back (owned now: {world.Fixtures.OwnsBuilding(r.House, world.Player.Faction)})");
    }

    static void ImportWithoutBuildings(Action<bool, string> check, Setup setup, string saved, Rented r)
    {
        var imported = SaveImport.Filter(SaveGame.Load(SaveFolder.Open(saved)), ImportOptions.Default & ~ImportOptions.Buildings, setup.Data);
        using var world = Open(setup, imported, new SaveLoadOptions { Appearances = setup.Data.Appearances }, out var sys, out _);
        long before = world.Player.Money;
        world.TellReady(new WorldStart(WorldStartKind.Import, saved));
        var said = world.TakeMessages();
        var lease = sys.State.Leases.GetValueOrDefault(r.Lease);
        check(lease?.State == LeaseState.Ended, $"import (buildings off): the lease ended ({lease?.State.ToString() ?? "missing"})");
        check(world.Player.Money - before == r.Deposit, $"import (buildings off): the deposit came back ({world.Player.Money - before} of {r.Deposit})");
        check(!Houses.Owned(world, setup.Data, r.House, r.Site).Ours, "import (buildings off): the house is its town's");
        check(said.Any(s => s.Contains("did not come with your imported game")), $"import (buildings off): the player is told ({string.Join(" | ", said)})");
        check(sys.State.Debts.GetValueOrDefault(r.Debt) is { Open: true } && sys.State.Impound.GetValueOrDefault(r.Lot) is { Closed: false },
            "import (buildings off): the debt and the impound lot came back");
    }

    /// <summary>
    /// Import with "Reset squad positions": the squads start far from the house, so its town stays out of the world. MOVE OUT there ends the
    /// lease, and the house waits for its town instead of failing to go back (before 0.2.1 it stayed the player's, free).
    /// </summary>
    static void ImportFarAway(Action<bool, string> check, Setup setup, string saved, Rented r)
    {
        var imported = SaveImport.Filter(SaveGame.Load(SaveFolder.Open(saved)), ImportOptions.Default | ImportOptions.ResetPositions, setup.Data);
        SaveImport.PlaceOnGround(imported, setup.Height);
        using var world = Open(setup, imported, new SaveLoadOptions { Appearances = setup.Data.Appearances }, out var sys, out _);
        world.TellReady(new WorldStart(WorldStartKind.Import, saved));
        Focus(world);
        for (int i = 0; i < 30; i++) world.RunTick();
        world.TakeMessages();
        if (world.Fixtures.IsRegistered(r.Site))
        {
            Console.WriteLine("import: note: the house's town is in the world even with the squads reset: the wait cannot be seen on this save");
            return;
        }

        check(sys.State.Leases.GetValueOrDefault(r.Lease) is { Active: true } && Houses.Owned(world, setup.Data, r.House, r.Site).Ours,
            "import (squads reset): the lease came back and the house is the player's, its town not in the world");
        // Control: what 0.2.0 did here (it gave the house back at once): the return finds no property and the house stays the player's, free.
        check(Houses.Return(world, r.House) == "not a town property",
            "import (squads reset): control: giving the house back before its town is in the world fails, as 0.2.0 tried to");
        sys.ApplyNow(world, new MoveOutLease(r.Lease) { Tick = world.Tick });
        for (int i = 0; i < 120; i++) world.RunTick();
        var said = world.TakeMessages();
        check(!world.Fixtures.IsRegistered(r.Site) && sys.State.Leases[r.Lease].State == LeaseState.Ended && sys.State.PendingReturns.ContainsKey(r.Lease)
              && Houses.Owned(world, setup.Data, r.House, r.Site).Ours && !said.Any(s => s.Contains("could not give")),
            $"import (squads reset): MOVE OUT ended the lease and the house waits for its town ({string.Join(" | ", said)})");
    }

    // ---------------------------------------------------------------- worlds

    /// <summary>For InnCheck: the same game data, world and copy as this check.</summary>
    internal static Setup LoadSetupForChecks() => LoadSetup();

    /// <summary>For InnCheck: a world loaded from <paramref name="save"/> with the mod's system in it.</summary>
    internal static World OpenForChecks(Setup setup, SaveGame save, out RentSystem sys) =>
        Open(setup, save, new SaveLoadOptions { Appearances = setup.Data.Appearances }, out sys, out _);

    /// <summary>For InnCheck: copies a save folder.</summary>
    internal static void CopyFolderTo(string from, string to) => CopyFolder(from, to);

    static Setup LoadSetup()
    {
        var install = GameInstall.Locate() ?? GameInstall.Open(@"E:\SteamLibrary\steamapps\common\Kenshi");
        string mod = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", Ids.File));
        if (!File.Exists(mod)) mod = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", Ids.File));
        var order = LoadOrder.BaseGame(install);
        order.Entries.Add(new LoadOrderEntry(Ids.File, mod));
        var db = GameDatabase.Load(order);
        var levels = WorldLevelData.Load(install, includeInteriors: true);
        var map = TerrainHeightmap.Open(install);
        var gate = new Lock();
        Func<float, float, float> height = (x, z) => { lock (gate) return map.HeightAt(x, z); };
        var layouts = new BuildingLayouts(db, levels.Interiors);
        var buildings = TownBuildings.Build(db, levels, layouts, (x, z) => height((float)x, (float)z));
        var biomes = BiomeMap.Create(db, WeatherAreas.Load(install));
        var appearances = new GeneratedAppearances(db, install.Root);
        var data = PopulationData.Create(db, levels.Towns().ToList(), appearances, biomes: biomes, buildings: buildings,
            roads: levels.Roads(), townZones: levels.TownZones(), level: levels.Level);
        return new Setup(data, new OpenGroundWalkability(height), levels, height);
    }

    static World Open(Setup setup, SaveGame save, SaveLoadOptions options, out RentSystem sys, out LoadedSave loaded)
    {
        RentSystem? made = null;
        var ext = new SimulationExtensions();
        ext.Systems.Add(new SystemFactory("RentAndRuin", RentMod.SystemName, SystemAnchor.End,
            b => made = new RentSystem(setup.Data, b.Find<PopulationSystem>(), b.Find<TradeSystem>(), Purpose)));
        var systems = StandardSystems.Build(setup.Data, setup.Walk, new StandardSystemOptions
        {
            SynchronousPaths = true, Extensions = ext, Population = new PopulationSettings { Background = false },
        }).Systems;
        var world = new World(new WorldSettings { Seed = 1, Threads = 1, MinPartitionSize = 32, PublishSnapshots = false }, setup.Walk, systems);
        try
        {
            loaded = SaveLoader.Load(world, save, setup.Data, options);
        }
        catch
        {
            world.Dispose();
            throw;
        }

        sys = made ?? throw new InvalidOperationException("the mod's system was not made");
        return world;
    }

    static void Focus(World world)
    {
        if (world.Squads.Find(world.Player.Squad) is not { Leader.IsNone: false } squad) return;
        world.Commands.Enqueue(new FocusCommand(world.Characters.Previous[squad.Leader.Slot].Position) { Tick = world.Tick });
    }

    /// <summary>The town house for sale nearest the player's people that the mod would rent out now (its town registered), or null.</summary>
    static string? NearestForSale(World world, RentSystem sys)
    {
        var people = WorldInfo.PlayerCharacters(world);
        if (people.Count == 0) return null;
        var at = people[0].At;
        string? best = null;
        float bestD = float.MaxValue;
        for (int s = 0; s < sys.Data.Sites.Count; s++)
        {
            if (!world.Fixtures.IsRegistered(s)) continue;
            foreach (var b in sys.Data.Sites[s].Buildings)
            {
                float d = WorldInfo.Flat(b.Position, at);
                if (d >= bestD || sys.QuoteFor(world, b.Key).Why is not null) continue;
                (best, bestD) = (b.Key, d);
            }
        }

        return best;
    }

    static void CopyFolder(string from, string to)
    {
        foreach (string dir in Directory.EnumerateDirectories(from, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(Path.Combine(to, Path.GetRelativePath(from, dir)));
        Directory.CreateDirectory(to);
        foreach (string file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
            File.Copy(file, Path.Combine(to, Path.GetRelativePath(from, file)));
    }
}
