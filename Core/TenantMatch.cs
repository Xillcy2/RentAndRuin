namespace RentAndRuin.Core;

/// <summary>
/// Who a saved tenant is in a world just loaded or imported. The ledger keeps a tenant as the game's character id (slot.generation), which the
/// game makes new for every world, so after a load or an import the id can name nobody, or another of the player's people. The ledger also keeps
/// the tenant's name: that finds them again.
/// </summary>
public static class TenantMatch
{
    /// <summary>
    /// The tenant's id in this world: the saved id when it names one of the player's living people with the tenant's name (or no name is known),
    /// else the first of them (in <paramref name="players"/>' order) with that name, else the saved id unchanged (the hourly rules then move a debt
    /// to the first of the player's people, as before).
    /// </summary>
    public static string Pick(string savedId, string name, IReadOnlyList<(string Id, string Name)> players)
    {
        if (name.Length == 0) return savedId;
        foreach (var p in players)
            if (p.Id == savedId && p.Name == name) return savedId;
        foreach (var p in players)
            if (p.Name == name) return p.Id;
        return savedId;
    }
}
