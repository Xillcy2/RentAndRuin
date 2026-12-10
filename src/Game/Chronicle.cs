using System.Numerics;
using System.Reflection;

namespace RentAndRuin.Game;

/// <summary>
/// Plan task 4.5: Rent &amp; Ruin's big moments in the Recap mod's chronicle, through Recap's public <c>Recap.RecapApi.AddMoment</c> (Recap 1.2 on).
/// Found by reflection over the loaded assemblies, so Recap is optional and no dependency is declared: without Recap (or with an older one)
/// every call does nothing. Never throws.
/// </summary>
internal static class Chronicle
{
    static Func<string, string?, Vector3?, int, bool, string, bool>? s_add;
    static bool s_looked;

    /// <summary>Whether Recap's call was found (for the F10 status line).</summary>
    internal static bool Available => Bind() is not null;

    /// <summary>Moments Recap kept and refused this session (the self-test reports them).</summary>
    internal static int Kept, Refused;

    /// <summary>Adds a moment; false when Recap is absent or refused it (it keeps at most 24 mod moments a session and drops repeats).</summary>
    internal static bool Add(string caption, string? place, int weight, bool picture, string kind)
    {
        try
        {
            if (Bind() is not { } add) return false;
            bool ok = add(caption, place, null, weight, picture, "RentAndRuin." + kind);
            if (ok) Kept++;
            else Refused++;
            return ok;
        }
        catch (Exception)
        {
            return false;
        }
    }

    static Func<string, string?, Vector3?, int, bool, string, bool>? Bind()
    {
        if (s_looked) return s_add;
        s_looked = true;
        try
        {
            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (asm.GetName().Name != "Recap") continue;
                var m = asm.GetType("Recap.RecapApi")?.GetMethod("AddMoment", BindingFlags.Public | BindingFlags.Static, null,
                    [typeof(string), typeof(string), typeof(Vector3?), typeof(int), typeof(bool), typeof(string)], null);
                if (m is not null && m.ReturnType == typeof(bool))
                {
                    s_add = m.CreateDelegate<Func<string, string?, Vector3?, int, bool, string, bool>>();
                    break;
                }
            }
        }
        catch (Exception)
        {
            s_add = null;
        }

        return s_add;
    }
}
