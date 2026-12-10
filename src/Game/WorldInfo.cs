using System.Numerics;
using Meitou.Data.Gameplay.Bodies;
using Meitou.Simulation;
using Meitou.Simulation.Population;

namespace RentAndRuin.Game;

/// <summary>Small lookups on the world (serial steps only, unless a method says otherwise).</summary>
internal static class WorldInfo
{
    /// <summary>World units per metre (10 units = 1 m).</summary>
    internal const float Metre = 10;

    internal static string Text(CharacterId id) => $"{id.Slot}.{id.Generation}";

    internal static CharacterId? ParseId(string text)
    {
        if (string.IsNullOrEmpty(text)) return null;
        if (text.StartsWith("c:", StringComparison.Ordinal)) text = text[2..];
        int dot = text.IndexOf('.');
        return dot > 0 && int.TryParse(text[..dot], out int slot) && int.TryParse(text[(dot + 1)..], out int gen) ? new CharacterId(slot, gen) : null;
    }

    /// <summary>A living player character's slot, or -1.</summary>
    internal static int LivingPlayer(World world, CharacterId id)
    {
        if (!world.Characters.TryResolveNext(id, out int s) || !world.Characters.Next[s].Alive) return -1;
        return world.Characters.Cold(s) is { IsPlayer: true } c && c.Medical is not { Dead: true } ? s : -1;
    }

    internal static Vector3 Position(World world, int slot) => world.Characters.Next[slot].Position;

    internal static bool Down(World world, int slot) => world.Characters.Cold(slot)?.Medical is { Incapacitated: true };

    internal static bool Dead(World world, int slot) => !world.Characters.Next[slot].Alive || world.Characters.Cold(slot)?.Medical is { Dead: true };

    /// <summary>Every living player character: slot, id, position.</summary>
    internal static List<(int Slot, CharacterId Id, Vector3 At)> PlayerCharacters(World world)
    {
        var list = new List<(int, CharacterId, Vector3)>();
        var t = world.Characters;
        for (int i = 0; i < t.HighWater; i++)
            if (t.Next[i].Alive && t.Cold(i) is { IsPlayer: true, Animal: null } c && c.Medical is not { Dead: true })
                list.Add((i, t.IdOf(i), t.Next[i].Position));
        return list;
    }

    /// <summary>The nearest living player character's distance (world units) on the ground plane; float.MaxValue with none.</summary>
    internal static float NearestPlayer(World world, Vector3 at)
    {
        float best = float.MaxValue;
        foreach (var p in PlayerCharacters(world)) best = Math.Min(best, Flat(p.At, at));
        return best;
    }

    internal static float Flat(Vector3 a, Vector3 b) => Vector2.Distance(new(a.X, a.Z), new(b.X, b.Z));

    /// <summary>A fighter's combat score (0-100): the mean of the melee, defence, dodge, unarmed, toughness, strength and dexterity stats.</summary>
    internal static double CombatScore(World world, int slot)
    {
        if (world.Characters.Cold(slot)?.Stats is not { } s) return 0;
        StatsEnumerated[] stats =
        [
            StatsEnumerated.MeleeAttack, StatsEnumerated.MeleeDefence, StatsEnumerated.Dodge, StatsEnumerated.MartialArts, StatsEnumerated.Toughness,
            StatsEnumerated.Strength, StatsEnumerated.Dexterity,
        ];
        return stats.Average(x => (double)s[x]);
    }

    internal static string FactionName(PopulationData data, string factionId)
    {
        int i = data.FactionIndex(factionId);
        return i >= 0 && i < data.Factions.Count ? data.Factions[i].Name : factionId;
    }

    internal static string FactionName(PopulationData data, int index) =>
        index >= 0 && index < data.Factions.Count ? data.Factions[index].Name : "landlord";

    /// <summary>The town site whose site lies nearest to a point (the origin a spawned crew needs); 0 with none.</summary>
    internal static int NearestSite(PopulationData data, Vector3 at)
    {
        int best = 0;
        float bestD = float.MaxValue;
        for (int i = 0; i < data.Sites.Count; i++)
        {
            float d = Flat(data.Sites[i].Position, at);
            if (d < bestD) (best, bestD) = (i, d);
        }

        return best;
    }
}
