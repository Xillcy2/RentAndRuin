using System.Numerics;
using Meitou.Data.World;
using Meitou.Simulation;
using Meitou.Simulation.Items;
using Meitou.Simulation.Locks;
using Meitou.Simulation.Population;
using Meitou.Simulation.Trading;
using RentAndRuin.Core;

namespace RentAndRuin.Game;

/// <summary>
/// The player's things in an evicted house (report 7.1): loose items on its floors, what the player's own furniture inside holds, and any container
/// of the house the player owns. Each stack is kept as its item record, quantity and quality (a backpack's contents become stacks of their own),
/// valued at the town's selling price. Furniture the player built stays where it is, emptied (dismantling it is not built: README "Good to know").
/// Serial steps only.
/// </summary>
internal static class ImpoundStore
{
    /// <summary>Takes everything of the player's out of the house; returns the stacks (empty when there was nothing).</summary>
    internal static List<ImpoundedItem> Take(World world, PopulationData data, TradeSystem? trade, string key, int site, int townFaction)
    {
        var taken = new List<ItemInstance>();
        var b = Houses.Building(data, site, key);

        // Loose items on the house's floors (the sight map's room at the item's spot belongs to the house).
        foreach (var g in world.GroundItems.All.ToList())
        {
            int place = world.Sight.PlaceAt(g.Position);
            if (place < 0 || world.Sight.PlaceKey(place) != key) continue;
            if (world.GroundItems.Take(g.Id) is { } got) taken.Add(got.Item);
        }

        // The player's own furniture inside the house: its storage.
        int player = world.Player.Faction;
        foreach (var bs in world.Buildings.All)
        {
            if (bs.LevelPlacement is not null || bs.Owner != player) continue;
            bool inside = b is not null && (bs.Parent == b.InstanceId || bs.Parent == key) || world.Sight.PlaceAt(bs.Position) is int pl && pl >= 0 && world.Sight.PlaceKey(pl) == key;
            if (!inside || world.Machines.Find(bs.Id)?.Storage is not { } storage) continue;
            TakeAll(storage, taken);
        }

        // Any container fixture of the house the player owns.
        foreach (var f in world.Fixtures.OfBuilding(key))
            if (f.Kind == FixtureKind.Container && f.Owner == player && f.Contents is { } inv) TakeAll(inv, taken);

        var market = trade?.Market(world);
        var terms = new Trader(site, townFaction);
        var lots = new List<ImpoundedItem>();
        foreach (var item in taken)
        {
            long value = 0;
            try { value = market?.StackPrice(item, false, terms, townFaction) ?? 0; }
            catch { value = 0; }
            lots.Add(new ImpoundedItem(item.Record, Math.Max(1, item.Quantity), item.Quality, Math.Max(0, value)) { Name = item.Name });
        }

        return lots;
    }

    /// <summary>Moves every item (and every item inside each one) out of an inventory into the list, flattened.</summary>
    static void TakeAll(Inventory inv, List<ItemInstance> into)
    {
        foreach (var item in inv.Items.ToList())
        {
            if (item.Contents is { } inner) TakeAll(inner, into);
            inv.Remove(item);
            into.Add(item);
        }
    }

    /// <summary>Remakes the lot's stacks into a character's inventory; what does not fit is dropped at their feet. Returns the stacks given.</summary>
    internal static int Give(World world, PopulationData data, ImpoundLot lot, int slot)
    {
        var c = world.Characters.Cold(slot);
        var at = world.Characters.Next[slot].Position;
        int given = 0;
        foreach (var it in lot.Items)
        {
            if (data.Items.Create(it.RecordId, Math.Max(1, it.Quantity), it.Quality) is not { } item) continue;
            if (c?.Inventory is not { } inv || !inv.Add(item)) world.GroundItems.Drop(item, at, 0);
            given++;
        }

        return given;
    }

    /// <summary>What the lot brings when the town sells it: the town's buying price of each stack (the mod list's loot fractions apply).</summary>
    internal static long SaleProceeds(World world, PopulationData data, TradeSystem? trade, ImpoundLot lot, int townFaction)
    {
        var market = trade?.Market(world);
        if (market is null) return Impound.SaleProceeds(lot, i => i.Value / 4);
        var terms = new Trader(lot.Town, townFaction);
        return Impound.SaleProceeds(lot, i =>
        {
            try
            {
                return data.Items.Create(i.RecordId, Math.Max(1, i.Quantity), i.Quality) is { } item ? market.StackPrice(item, true, terms, world.Player.Faction) : 0;
            }
            catch
            {
                return 0;
            }
        });
    }

    /// <summary>A living player character standing in the lot's town (the impound is there), or -1.</summary>
    internal static int InTown(World world, PopulationData data, int site)
    {
        foreach (var (slot, _, at) in WorldInfo.PlayerCharacters(world))
            if (data.TownAt(at) == site) return slot;
        return -1;
    }
}
