using System.Collections.Concurrent;
using Meitou.Data;
using Meitou.Data.Gameplay.Construction;
using Meitou.Data.Gameplay.Economy;
using RentAndRuin.Core;

namespace RentAndRuin.Game;

/// <summary>
/// The mod list's prices, read once from the merged data (report 5.2 signals 1 and 2): the materials level of the vanilla house types still in the
/// data, the loot sell fractions and the basket level. The housing level is per creditor faction (its own building cost multiplier against its
/// vanilla one) and cached.
/// </summary>
internal sealed class EconomyReader
{
    public double MaterialsLevel { get; }
    public double IncomeLevel { get; }
    public IncomeInputs Income { get; }
    readonly GameDatabase _db;
    readonly ConcurrentDictionary<string, double> _housing = new(StringComparer.Ordinal);

    public EconomyReader(GameDatabase db)
    {
        _db = db;
        var houses = new List<(string, double)>();
        foreach (string id in VanillaData.HouseBase.Keys)
            if (db.Find(id) is { } r)
                houses.Add((id, BuildingBuildData.From(r).Target * 400.0));
        MaterialsLevel = EconomyIndex.MaterialsLevel(houses);

        var prices = PriceConstants.FromDatabase(db);
        var basket = new List<(string, double)>();
        foreach (string id in VanillaData.Basket.Keys)
            if (db.Find(id) is { } r)
                basket.Add((id, r.GetInt("value")));
        Income = new IncomeInputs(prices.LootPriceMult, prices.LootPriceMultGear, prices.LootPriceMultPlayerArmour, EconomyIndex.BasketLevel(basket));
        IncomeLevel = EconomyIndex.Income(Income);
    }

    /// <summary>The creditor faction's housing level: materials level x its building cost multiplier now / in vanilla.</summary>
    public double Housing(string factionId) => _housing.GetOrAdd(factionId, id =>
        EconomyIndex.Housing(MaterialsLevel, _db.Find(id)?.GetFloat("building cost mult", 1) ?? 1, id));

    public double Factor(string factionId, double blend) => EconomyIndex.Factor(Housing(factionId), IncomeLevel, blend);

    public string Describe() =>
        $"economy: materials x{MaterialsLevel:0.##}, income x{IncomeLevel:0.##} (loot {Income.LootMult:0.###}, gear {Income.GearMult:0.###}, "
        + $"armour {Income.ArmourMult:0.###}, basket x{Income.BasketLevel:0.##})";
}
