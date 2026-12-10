namespace RentAndRuin.Core;

/// <summary>
/// How hard a collector's hit may land on someone they are beating (report 9.2 step 5), copied from Guild &amp; Quests' trial fights
/// (TrialHits.Cap, 0.5 review 2026-11-09). A pure blunt hit lowers a part's flesh - stun + rig by its blunt plus its extra stun
/// (MedicalState.ApplyHit), and the part is destroyed under -MaxHp: so the hit is scaled to leave the part at least one point above that, with a
/// tenth spare for a robot part's wear. The part can still go down (a knock-out). Pure.
/// </summary>
public static class HitCap
{
    public static (float Blunt, float Extra, bool Capped) Cap(float health, float maxHp, float blunt, float extra)
    {
        float room = (health + maxHp - 1) / 1.1f, total = Math.Max(0, blunt) + Math.Max(0, extra);
        if (total <= room) return (blunt, extra, false);
        float f = room > 0 ? room / total : 0;
        return (blunt * f, extra > 0 ? extra * f : extra, true);
    }
}
