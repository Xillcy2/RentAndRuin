using System.Collections;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay;
using Meitou.Data.World;
using Meitou.Simulation;
using Meitou.Simulation.Items;
using Meitou.Simulation.Locks;
using Meitou.Simulation.Population;

namespace RentAndRuin.Game;

/// <summary>What the mod knows of a town house: where it is, who owns it, and whether the engine would sell it.</summary>
internal sealed record HouseInfo(string Key, string Name, int Site, string Town, TownType TownType, int Owner, string OwnerId, long? SalePrice,
    bool Ruin, bool Ours);

/// <summary>
/// Town houses (report 7.2 build way A): a lease IS the engine's own purchase (so doors, locks, privacy and the emptied interior are the engine's,
/// tested code), and an eviction gives the house back by the engine's own per-building path from <c>FixtureRegistry.TownReplaced</c>: the building
/// is registered again as the level has it (doors, locks, furniture and its containers, empty), its saved record is dropped, and it goes into the
/// registry's reset list so the next save writes the town as its owner. Read in the Meitou 0.23.1 source (FixtureRegistry.Property.cs,
/// FixtureRegistry.cs, ItemSlots.cs). Serial steps only. Ruins are not leased (their rebuild site cannot be undone cleanly).
/// </summary>
internal static class Houses
{
    const BindingFlags I = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    static readonly Type Registry = typeof(FixtureRegistry);
    internal static readonly Type? PropertyType = Registry.GetNestedType("Property", BindingFlags.NonPublic | BindingFlags.Public);
    internal static readonly FieldInfo? Properties = Registry.GetField("_properties", I);
    internal static readonly FieldInfo? ResetBuildings = Registry.GetField("_resetBuildings", I);
    internal static readonly FieldInfo? PublicFlags = Registry.GetField("_publicFlags", I);
    internal static readonly FieldInfo? EmptiedRevision = Registry.GetField("_emptiedRevision", I);
    internal static readonly MethodInfo? RegisterBuilding = Registry.GetMethod("RegisterBuilding", I, null,
        [typeof(World), typeof(PopulationData), typeof(int), typeof(TownBuilding), typeof(int)], null);
    internal static readonly MethodInfo? Bind = Registry.GetMethod("Bind", I, null, [typeof(World), typeof(bool)], null);
    internal static readonly MethodInfo? PlaceSlots = typeof(ItemSlots).GetMethod("PlaceBuilding", I, null,
        [typeof(World), typeof(PopulationData), typeof(int), typeof(TownBuilding)], null);

    static PropertyInfo? P(string name) => PropertyType?.GetProperty(name, I);

    /// <summary>The first member the return path needs that this game lacks, or null.</summary>
    internal static string? Missing()
    {
        if (PropertyType is null) return "FixtureRegistry.Property (nested type)";
        foreach (string p in new[] { "Data", "Site", "Building", "Owner", "Purchased", "Construction" })
            if (P(p) is null) return $"FixtureRegistry.Property.{p}";
        if (Properties is null) return "FixtureRegistry._properties";
        if (ResetBuildings is null) return "FixtureRegistry._resetBuildings";
        if (PublicFlags is null) return "FixtureRegistry._publicFlags";
        if (EmptiedRevision is null) return "FixtureRegistry._emptiedRevision";
        if (RegisterBuilding is null) return "FixtureRegistry.RegisterBuilding(World, PopulationData, int, TownBuilding, int)";
        if (Bind is null) return "FixtureRegistry.Bind(World, bool)";
        if (PlaceSlots is null) return "ItemSlots.PlaceBuilding(World, PopulationData, int, TownBuilding)";
        return null;
    }

    static object? PropertyOf(World world, string key) =>
        Properties?.GetValue(world.Fixtures) is IDictionary props && props.Contains(key) ? props[key] : null;

    /// <summary>The house behind a building key, or null when the key is no town property.</summary>
    internal static HouseInfo? Info(World world, PopulationData data, string key)
    {
        if (PropertyOf(world, key) is not { } p || P("Site")?.GetValue(p) is not int site || site < 0 || site >= data.Sites.Count) return null;
        var b = data.Sites[site].Buildings.FirstOrDefault(x => x.Key == key) ?? P("Building")?.GetValue(p) as TownBuilding;
        if (b is null) return null;
        int owner = world.Fixtures.PropertyOwner(key) ?? -1;
        string ownerId = owner >= 0 && owner < data.Factions.Count ? data.Factions[owner].Id : "";
        var town = data.Sites[site].Town;
        bool ours = owner >= 0 && owner == world.Player.Faction;
        return new HouseInfo(key, b.Name, site, town.Name, town.Type, owner, ownerId, world.Fixtures.SalePrice(key, world.Player.Faction),
            world.Fixtures.IsDestroyed(b), ours);
    }

    /// <summary>
    /// Leases the house the engine's way: the engine's own Buy at its quoted price, with the purse set to that price for the call and then put back
    /// to what it was minus what the lease takes. False (nothing changed) when the engine refused.
    /// </summary>
    internal static bool Rent(World world, string key, long salePrice, long toSign)
    {
        long before = world.Player.Money;
        world.Player.Money = salePrice;
        try
        {
            world.Fixtures.Buy(world, new BuyBuilding(key, salePrice) { Tick = world.Tick });
        }
        finally
        {
            bool bought = world.Fixtures.OwnsBuilding(key, world.Player.Faction) && world.Fixtures.IsEmptied(key);
            world.Player.Money = bought ? before - toSign : before;
        }

        return world.Fixtures.OwnsBuilding(key, world.Player.Faction);
    }

    /// <summary>The houses returned this session, for the save-time scrub (<see cref="ScrubReturned"/>).</summary>
    internal static readonly ConditionalWeakTable<FixtureRegistry, Dictionary<string, TownBuilding>> Returned = new();

    /// <summary>
    /// Gives a leased house back to its town (the engine's TownReplaced path for one building). Null when done, else why not (the house then stays
    /// the player's: it fails toward the player).
    /// </summary>
    internal static string? Return(World world, string key)
    {
        if (Missing() is { } missing) return $"this game lacks {missing}";
        var reg = world.Fixtures;
        if (Properties!.GetValue(reg) is not IDictionary props || !props.Contains(key) || props[key] is not { } p) return "not a town property";
        if (P("Purchased")!.GetValue(p) is not true) return "not the player's purchase";
        if (P("Construction")!.GetValue(p) is not null) return "it is a rebuild site";
        var data = (PopulationData)P("Data")!.GetValue(p)!;
        int site = (int)P("Site")!.GetValue(p)!;
        var b = data.Sites[site].Buildings.FirstOrDefault(x => x.Key == key) ?? (TownBuilding)P("Building")!.GetValue(p)!;
        int townFaction = site < data.SiteFactions.Count ? data.SiteFactions[site] : -1;
        int levelOwner = data.LevelOwnerOf(b, townFaction);
        // Whether a town house is for sale is its residents template's `sell home`, and the template the town gave it can live only in the saved record
        // the return drops (FixtureRegistry.ResidentsTemplate): read it now, stamp it back after the return.
        string template = reg.ResidentsTemplate(b);

        // Never edit the saved records in place: the background save clone shares them.
        if (reg.Saved is { } saved && saved.ContainsKey(key))
            reg.Saved = saved.Where(s => s.Key != key).ToDictionary(s => s.Key, s => s.Value, StringComparer.Ordinal);
        if (ResetBuildings!.GetValue(reg) is IDictionary reset) reset[key] = (b, data, levelOwner);

        reg.Unregister(key);
        props.Remove(key);
        if (PublicFlags!.GetValue(reg) is IDictionary flags) flags.Remove(key);
        if (reg.ResidentsTemplate(b) != template) reg.StampResidents(b, template);
        RegisterBuilding!.Invoke(reg, [world, data, site, b, townFaction]);
        foreach (var f in reg.OfBuilding(key)) f.Owner = levelOwner;
        Bind!.Invoke(reg, [world, false]);
        PlaceSlots!.Invoke(world.ItemSlots, [world, data, site, b]);
        world.ItemSlots.TransferBuilding(world, b, levelOwner);
        EmptiedRevision!.SetValue(reg, (long)EmptiedRevision.GetValue(reg)! + 1);   // the host draws the interior again
        Returned.GetOrCreateValue(reg)[key] = b;
        return reg.OwnsBuilding(key, world.Player.Faction) ? "the player still owns it after the return" : null;
    }

    /// <summary>
    /// WriteResets postfix: a returned house's saved record still carries the purchase's <c>sell home</c>, <c>is public day</c> and
    /// <c>is public night</c> (the new save starts as a copy of the loaded one); put the level's values back. A stale saved <c>is public day</c>
    /// = false would load the house closed to the public (FixtureRegistry.RestoreBuilding reads it), and the building panel reads both public
    /// flags; <c>sell home</c> goes back too, so the save says what the level says.
    /// </summary>
    public static void ScrubReturned(FixtureRegistry __instance, IReadOnlyDictionary<string, FcsRecord> states)
    {
        try
        {
            if (!Returned.TryGetValue(__instance, out var map)) return;
            foreach (var (key, b) in map)
            {
                if (__instance.IsEmptied(key) || !states.TryGetValue(key, out var s)) continue;   // leased again since
                Level(b, s, "sell home");
                Level(b, s, "is public night");
                if (__instance.RecordOf(key)?.PublicDay is null) Level(b, s, "is public day");
            }
        }
        catch (Exception e)
        {
            RentMod.LogError($"save scrub: {e.GetType().Name}: {e.Message}");
        }
    }

    static void Level(TownBuilding b, FcsRecord s, string k)
    {
        if (b.LevelState is { } l && l.Bools.TryGetValue(k, out bool v)) s.Bools[k] = v;
        else s.Bools.Remove(k);
    }

    /// <summary>Player characters inside the building now (sight map, as of its last update).</summary>
    internal static List<(int Slot, CharacterId Id)> PlayersInside(World world, string key)
    {
        var list = new List<(int, CharacterId)>();
        foreach (var (slot, id, _) in WorldInfo.PlayerCharacters(world))
            if (world.Sight.BuildingOf(slot) == key) list.Add((slot, id));
        return list;
    }

    /// <summary>A point just outside the building's first door, or the building's origin pushed out when no door is known.</summary>
    internal static Vector3 Outside(World world, PopulationData data, string key, Vector3 fallback)
    {
        foreach (var f in world.Fixtures.OfBuilding(key))
        {
            if (f.Kind != FixtureKind.Door || world.Fixtures.DoorSpotOf(f) is not { } spot) continue;
            var o = DoorPoints.Outer(spot, f.Position);   // 4.8 m out from the door leaf, on the side away from the building
            return new Vector3(o.X, spot.Centre.Y, o.Y);
        }

        return fallback + new Vector3(80, 0, 80);
    }

    /// <summary>
    /// Whether the player owns a town house now, also in a town not in the world yet (the engine registers a town's buildings only when its people
    /// first spawn): the registered property's owner, else the owner the loaded save names, else the level's (FixtureRegistry.OwnerNow). Also the
    /// house's town site now (the saved one, or the site whose buildings hold the key when the mod list moved the towns); -1 when no town has it.
    /// </summary>
    internal static (bool Ours, int Site) Owned(World world, PopulationData data, string key, int site)
    {
        var b = Building(data, site, key);
        for (int s = 0; b is null && s < data.Sites.Count; s++)
            if ((b = Building(data, s, key)) is not null) site = s;
        if (b is null) return (false, -1);
        int townFaction = site < data.SiteFactions.Count ? data.SiteFactions[site] : -1;
        int owner = world.Fixtures.OwnerNow(data, b, townFaction);
        return (owner >= 0 && owner == world.Player.Faction, site);
    }

    /// <summary>The town building behind a key (null when none).</summary>
    internal static TownBuilding? Building(PopulationData data, int site, string key) =>
        site >= 0 && site < data.Sites.Count ? data.Sites[site].Buildings.FirstOrDefault(x => x.Key == key) : null;
}
