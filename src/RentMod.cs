using Meitou.Modding;
using Meitou.Simulation;
using Meitou.Simulation.Population;
using Meitou.Simulation.Trading;
using RentAndRuin.Game;
using RentAndRuin.Ui;

namespace RentAndRuin;

/// <summary>
/// Rent &amp; Ruin: lease town houses by the week or day, pay rent that follows your mod list's prices and your income, ask for more time, get evicted,
/// and meet the debt collectors who beat you to a knock-out (never to death) until you pay. See README.txt.
/// </summary>
/// <remarks>
/// Meitou makes this class (meitou.json "entry") and calls <see cref="Initialize"/> once per game session, after the game data is loaded and before
/// the first world exists. A missing game member switches its part off with a log line, never throws.
/// </remarks>
public sealed class RentMod : IMod
{
    internal static ModContext? Context;

    /// <summary>The world system's name: it keys the system's entry in the save's meitou-mods/RentAndRuin.dat.</summary>
    internal const string SystemName = "rentandruin";

    /// <summary>The manifest id: the name of the mod's file in a save's meitou-mods folder.</summary>
    internal static string Id => Context?.Id ?? "RentAndRuin";
    internal static EconomyReader? Economy;

    internal static void Log(string text) => Context?.Log(text);

    internal static void LogError(string text) => Context?.LogError(text);

    public void Initialize(ModContext c)
    {
        ModWindowStyling.MeitouWindowTheme.Install(c, extensionId: "RentAndRuin");
        Context = c;
        var on = new List<string>();
        var off = new List<string>();

        var settings = new RentSettings();
        var group = c.AddSettings(settings);
        Options.Current = settings.ToOptions();
        group.Changed += _ => Options.Current = settings.ToOptions();

        try
        {
            Economy = new EconomyReader(c.Data);
        }
        catch (Exception e)
        {
            off.Add($"economy reading ({e.GetType().Name}: {e.Message}; rent uses the house price alone)");
        }

        c.AddSystem(SystemName, b => new RentSystem(c.Population, b.Find<PopulationSystem>(), b.Find<TradeSystem>(), c.RngPurpose), SystemAnchor.End);

        // The collectors need their records: RentAndRuin.mod enabled in the mod list.
        if (c.Data.Find(Ids.FactionCollectors) is null || c.Data.Find(Ids.Squad(0, 2)) is null)
            off.Add("debt collectors (RentAndRuin.mod is not in the mod list: debts still grow and can be paid in the ledger)");
        else on.Add("debt collector records");

        try
        {
            DialogueCodes.Register(c);
            on.Add("collector talk codes");
        }
        catch (Exception e)
        {
            off.Add($"collector talk codes ({e.GetBaseException().Message}: the collectors' replies will not work)");
        }

        try
        {
            c.AddUi(new LedgerWindow());
            on.Add("ledger window");
        }
        catch (Exception e)
        {
            off.Add($"ledger window ({e.GetBaseException().Message})");
        }

        foreach (var hook in Hooks.All)
        {
            if (Hooks.Problem(hook) is { } problem)
            {
                off.Add($"{hook.Name} ({problem})");
                continue;
            }

            try
            {
                c.Harmony.Patch(hook.Find()!, hook.Prefix, hook.Postfix);
                on.Add(hook.Name);
            }
            catch (Exception e)
            {
                off.Add($"{hook.Name} (patch refused: {e.GetBaseException().Message})");
            }
        }

        if (Houses.Missing() is { } houses) off.Add($"giving houses back ({houses}: an evicted house stays yours)");
        if (Collectors.Missing() is { } despawn) off.Add(despawn);
        if (Collectors.TalkMissing() is { } talk) off.Add($"opening the demand talk when the game does not ({talk})");

        string selftest = Path.Combine(c.Folder, "selftest.txt");
        SelfTest.Active = File.Exists(selftest);
        if (SelfTest.Active) SelfTest.Options = File.ReadAllText(selftest);
        if (SelfTest.Active) on.Add("SELF-TEST (selftest.txt is in the mod folder: remove it to play)");

        c.AddDebugCommand("Rent & Ruin: status", _ => Status());
        c.AddDebugCommand("Rent & Ruin: open the ledger", _ =>
        {
            LedgerWindow.Open = !LedgerWindow.Open;
            return $"rent ledger {(LedgerWindow.Open ? "open" : "closed")}";
        });
        c.AddDebugCommand("Rent & Ruin: quote the selected building", _ => RentSystem.Current?.Published.Selected is { } q
            ? q.Why is null ? $"{q.House} ({q.Town}): {q.Rent} a {q.Period}, deposit {q.Deposit}, renting takes {q.ToSign}" : $"{q.House}: {q.Why}"
            : "Rent & Ruin: select a town house first");
        c.AddDebugCommand("Rent & Ruin: rent due now (test)", d => Queue(d, new DebugRent("due", "") { Tick = d.Tick + 1 }, "all leases due now"));
        c.AddDebugCommand("Rent & Ruin: next timer now (test)", d => Queue(d, new DebugRent("lapse", "") { Tick = d.Tick + 1 }, "late leases move on"));
        c.AddDebugCommand("Rent & Ruin: a 1,000 cat debt (test)", d => Queue(d, new DebugRent("debt", "1000") { Tick = d.Tick + 1 }, "debt opened"));
        c.AddDebugCommand("Rent & Ruin: send collectors now (test)", d => Queue(d, new DebugRent("collectors", "") { Tick = d.Tick + 1 }, "collectors sent"));

        Log($"ready {c.Manifest.Version}: {Options.Current.Describe()}; {Economy?.Describe() ?? "economy unread"}; on: {Join(on)}; off: {Join(off)}");
    }

    static string Queue(DebugCommandContext d, SimCommand cmd, string what)
    {
        d.Enqueue(cmd);
        return $"Rent & Ruin: {what} at the next tick (mod commands wait while the game is paused)";
    }

    internal static string Status() => RentSystem.Current?.Published.Status ?? "Rent & Ruin: no world yet";

    static string Join(List<string> parts) => parts.Count == 0 ? "none" : string.Join(", ", parts);
}
