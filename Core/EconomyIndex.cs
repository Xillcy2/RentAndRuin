namespace RentAndRuin.Core;

/// <summary>
/// What the mod list pays the player, read from the merged data at load (report 5.2 signal 2): the three loot sell fractions and the basket level
/// (EconomyIndex.BasketLevel). Missing values are null (an economy mod may delete an item or a constant).
/// </summary>
public sealed record IncomeInputs(double? LootMult, double? GearMult, double? ArmourMult, double? BasketLevel);

/// <summary>
/// What the mod list makes houses cost and what it pays the player, both relative to vanilla (report 5.2), and the rent's economy factor.
/// </summary>
/// <remarks>
/// Housing is measured per creditor faction against that faction's OWN vanilla value (<see cref="VanillaData"/>): vanilla factions do not all
/// multiply building costs by 2 (Fisher 0.8, the Old Empire 1.2, Mongrel 1, the Anti-Slavers 4), and a median over the mod list's houses
/// would mix "dearer houses" with "more cheap modded house types". So H = (median ratio of a vanilla house's materials now / in vanilla) x
/// (the faction's building cost mult now / in vanilla, or / the vanilla median 2 for a modded faction). On the owner's list (2026-11-15) the
/// United Cities give H = 1 x 6/2 = 3, the report's figure. This replaces the plan's single median (plan Task 1.2), recorded in PROGRESS.
/// </remarks>
public static class EconomyIndex
{
    /// <summary>The vanilla median faction multiplier, for a faction vanilla does not have.</summary>
    public const double VanillaMedianFactionMult = 2.0;

    /// <summary>
    /// The materials level: the median over vanilla house types still in the data of (materials x 400 now / in vanilla); 1 when none is left.
    /// </summary>
    public static double MaterialsLevel(IEnumerable<(string BuildingId, double PriceNow)> houses)
    {
        var ratios = new List<double>();
        foreach (var (id, now) in houses)
            if (VanillaData.HouseBase.TryGetValue(id, out double vanilla) && vanilla > 0 && now > 0 && double.IsFinite(now))
                ratios.Add(now / vanilla);
        return ratios.Count == 0 ? 1 : Median(ratios);
    }

    /// <summary>
    /// The basket level: the median over the basket's items still in the data of (base value now / in vanilla); null when none is left.
    /// </summary>
    public static double? BasketLevel(IEnumerable<(string ItemId, double ValueNow)> items)
    {
        var ratios = new List<double>();
        foreach (var (id, now) in items)
            if (VanillaData.Basket.TryGetValue(id, out double vanilla) && vanilla > 0 && now > 0 && double.IsFinite(now))
                ratios.Add(now / vanilla);
        return ratios.Count == 0 ? null : Median(ratios);
    }

    /// <summary>The housing level of one faction: materials level x the faction's multiplier relative to its vanilla one.</summary>
    public static double Housing(double materialsLevel, double factionMult, string factionId)
    {
        double vanilla = VanillaData.FactionMult.TryGetValue(factionId, out double v) && v > 0 ? v : VanillaMedianFactionMult;
        return materialsLevel * factionMult / vanilla;
    }

    /// <summary>
    /// The income level: the geometric mean of each signal relative to vanilla. A missing or non-positive signal is left out (an economy mod
    /// deleting an item must not poison the mean); with none left it is 1.
    /// </summary>
    public static double Income(IncomeInputs e)
    {
        var ratios = new List<double>();
        void Add(double? now, double vanilla)
        {
            if (now is { } x && x > 0 && double.IsFinite(x) && vanilla > 0) ratios.Add(x / vanilla);
        }

        Add(e.LootMult, VanillaData.LootMult);
        Add(e.GearMult, VanillaData.GearMult);
        Add(e.ArmourMult, VanillaData.ArmourMult);
        Add(e.BasketLevel, 1);
        return ratios.Count == 0 ? 1 : Math.Exp(ratios.Average(Math.Log));
    }

    /// <summary>The economy factor (I / H) ^ blend, clamped to a quarter and four times; 1 when either level is not a usable number.</summary>
    public static double Factor(double housing, double income, double blend)
    {
        if (!(housing > 0) || !double.IsFinite(housing) || !(income > 0) || !double.IsFinite(income)) return 1;
        return Math.Clamp(Math.Pow(income / housing, Math.Clamp(blend, 0, 1)), RentCalculator.MinEconomy, RentCalculator.MaxEconomy);
    }

    internal static double Median(List<double> xs)
    {
        xs.Sort();
        int n = xs.Count;
        return n % 2 == 1 ? xs[n / 2] : (xs[n / 2 - 1] + xs[n / 2]) / 2;
    }
}
