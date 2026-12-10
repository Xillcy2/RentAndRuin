using Meitou.Simulation;
using Meitou.Simulation.Bodies;
using RentAndRuin.Core;

namespace RentAndRuin.Game;

/// <summary>
/// "Beaten, never killed" (report 9.2 step 5), on the people a visit beats (the tenant and whoever stepped in), never anyone else:
/// <list type="bullet">
/// <item>while the fight runs (<see cref="Blunted"/>): every hit on them counts as blunt (cut and pierce become blunt, so no wound opens and no blood
/// is lost) and is capped so it cannot destroy the part it lands on (Guild &amp; Quests' trial-fight rules, 0.5);</item>
/// <item>from the visit's start until GuardHoursAfterVisit after it (<see cref="Shielded"/>): Die, Sever and Decapitate are refused for them.</item>
/// </list>
/// The patched methods run in the parallel body step, so they only read the sets below, which a serial step replaces whole. All patches fail open
/// (a throw lets the game's own behaviour run). Off entirely with "Collectors may kill".
/// </summary>
internal static class FightGuard
{
    internal static volatile HashSet<MedicalState> Blunted = new(ReferenceEqualityComparer.Instance);
    internal static volatile HashSet<MedicalState> Shielded = new(ReferenceEqualityComparer.Instance);

    internal static int BluntedHits, CappedHits, RefusedDeaths, RefusedSevers, RefusedDecapitations;

    /// <summary>Sets who is protected (serial). Bodies are looked up again each call (a character's medical state can be replaced).</summary>
    internal static void Set(World world, IEnumerable<CharacterId> blunted, IEnumerable<CharacterId> shielded)
    {
        Blunted = BodiesOf(world, blunted);
        Shielded = BodiesOf(world, shielded);
    }

    internal static void Clear()
    {
        Blunted = new(ReferenceEqualityComparer.Instance);
        Shielded = new(ReferenceEqualityComparer.Instance);
        BluntedHits = CappedHits = RefusedDeaths = RefusedSevers = RefusedDecapitations = 0;
    }

    static HashSet<MedicalState> BodiesOf(World world, IEnumerable<CharacterId> ids)
    {
        var bodies = new HashSet<MedicalState>(ReferenceEqualityComparer.Instance);
        foreach (var id in ids)
            if (world.Characters.TryResolveNext(id, out int s) && world.Characters.Cold(s)?.Medical is { } m) bodies.Add(m);
        return bodies;
    }

    /// <summary>ApplyHit prefix: blunt and capped on a beaten body. The part is the first argument (__0), the damage the second (__1).</summary>
    public static void BeforeHit(MedicalState __instance, int __0, ref HitDamage __1)
    {
        try
        {
            if (!Blunted.Contains(__instance)) return;
            ref HitDamage hit = ref __1;
            if (hit.Cut > 0 || hit.Pierce > 0) Interlocked.Increment(ref BluntedHits);
            float blunt = hit.Blunt + hit.Cut + hit.Pierce, extra = hit.ExtraStun;
            var parts = __instance.Parts;
            if (__0 >= 0 && __0 < parts.Count)
            {
                var p = parts[__0];
                (blunt, extra, bool capped) = HitCap.Cap(p.Flesh - p.Stun + p.Rig, p.MaxHp, blunt, extra);
                if (capped) Interlocked.Increment(ref CappedHits);
            }

            hit = hit with { Blunt = blunt, Cut = 0, Pierce = 0, ExtraStun = extra };
        }
        catch
        {
            // fail open
        }
    }

    /// <summary>ApplyHit postfix: no part of a beaten body stays at its destroyed point (blunt still takes some flesh through the permanent share).</summary>
    public static void AfterHit(MedicalState __instance)
    {
        try
        {
            if (!Blunted.Contains(__instance)) return;
            foreach (var p in __instance.Parts)
            {
                float least = -p.MaxHp + 1 + p.Stun - Math.Min(0, p.Rig);
                if (p.Flesh < least) p.Flesh = least;
            }
        }
        catch
        {
            // fail open
        }
    }

    public static bool BeforeDie(MedicalState __instance)
    {
        try
        {
            if (!Shielded.Contains(__instance)) return true;
            Interlocked.Increment(ref RefusedDeaths);
            return false;
        }
        catch
        {
            return true;
        }
    }

    public static bool BeforeSever(MedicalState __instance)
    {
        try
        {
            if (!Shielded.Contains(__instance)) return true;
            Interlocked.Increment(ref RefusedSevers);
            return false;
        }
        catch
        {
            return true;
        }
    }

    public static bool BeforeDecapitate(MedicalState __instance)
    {
        try
        {
            if (!Shielded.Contains(__instance)) return true;
            Interlocked.Increment(ref RefusedDecapitations);
            return false;
        }
        catch
        {
            return true;
        }
    }

    internal static string Describe() =>
        $"guard: {Blunted.Count} blunted, {Shielded.Count} shielded; hits blunted {BluntedHits}, capped {CappedHits}, deaths refused {RefusedDeaths}, "
        + $"severs refused {RefusedSevers}, decapitations refused {RefusedDecapitations}";
}
