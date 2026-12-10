using System.Reflection;
using HarmonyLib;
using Meitou.Data.Fcs;
using Meitou.Game.DevTools;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Locks;
using RentAndRuin.Game;
using RentAndRuin.Ui;
using GameKey = Meitou.Game.Host.Input.Key;

namespace RentAndRuin;

/// <summary>
/// One Harmony patch and the game members it needs (the kit's pattern).
/// </summary>
internal sealed record Hook(string Name, string Wanted, Func<MethodBase?> Find, HarmonyMethod? Prefix = null, HarmonyMethod? Postfix = null,
    Func<string?>? Also = null, bool Required = false);

/// <summary>
/// Everything the mod patches, found BY NAME, in one place. A by-name lookup that finds nothing fails silently, so Initialize turns a missing member
/// into an "off" part with a log line, and the check program (Check/) resolves and applies every hook against the game it was built for.
/// Members read in the Meitou 0.23.1 source.
/// </summary>
internal static class Hooks
{
    const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

    static HarmonyMethod First(Type t, string name) => new(t.GetMethod(name, Any)) { priority = Priority.First };

    internal static readonly Hook[] All =
    [
        new("ledger key", "Meitou.Game.PlayerInterface.UiKey(Key, bool, bool)", LedgerKey.Target,
            Postfix: new HarmonyMethod(typeof(LedgerKey), nameof(LedgerKey.Postfix))),
        new("console command 'rent'", "Meitou.Game.DevTools.DevConsoleHost.RegisterConsoleCommands()", RentConsole.Target,
            Postfix: new HarmonyMethod(typeof(RentConsole), nameof(RentConsole.AfterRegister)), Also: RentConsole.Missing),
        new("beatings stay blunt", "Meitou.Simulation.Bodies.MedicalState.ApplyHit(int, in HitDamage, in MedicalContext, List<MedicalEvent>)",
            () => AccessTools.Method(typeof(MedicalState), "ApplyHit", [typeof(int), typeof(HitDamage).MakeByRefType(), typeof(MedicalContext).MakeByRefType(),
                typeof(List<MedicalEvent>)]),
            Prefix: First(typeof(FightGuard), nameof(FightGuard.BeforeHit)), Postfix: new HarmonyMethod(typeof(FightGuard), nameof(FightGuard.AfterHit))),
        new("no death during a visit", "Meitou.Simulation.Bodies.MedicalState.Die(DeathCause, List<MedicalEvent>)",
            () => AccessTools.Method(typeof(MedicalState), "Die", [typeof(DeathCause), typeof(List<MedicalEvent>)]),
            Prefix: First(typeof(FightGuard), nameof(FightGuard.BeforeDie))),
        new("no lost limbs during a visit", "Meitou.Simulation.Bodies.MedicalState.Sever(int, in MedicalContext, List<MedicalEvent>)",
            () => AccessTools.Method(typeof(MedicalState), "Sever", [typeof(int), typeof(MedicalContext).MakeByRefType(), typeof(List<MedicalEvent>)]),
            Prefix: First(typeof(FightGuard), nameof(FightGuard.BeforeSever))),
        new("no lost heads during a visit", "Meitou.Simulation.Bodies.MedicalState.Decapitate(List<MedicalEvent>)",
            () => AccessTools.Method(typeof(MedicalState), "Decapitate", [typeof(List<MedicalEvent>)]),
            Prefix: First(typeof(FightGuard), nameof(FightGuard.BeforeDecapitate))),
        new("returned houses in saves", "Meitou.Simulation.Locks.FixtureRegistry.WriteResets(IReadOnlyDictionary<string, FcsRecord>)",
            () => AccessTools.Method(typeof(FixtureRegistry), "WriteResets", [typeof(IReadOnlyDictionary<string, FcsRecord>)]),
            Postfix: new HarmonyMethod(typeof(Houses), nameof(Houses.ScrubReturned)), Also: Houses.Missing, Required: true),
    ];

    internal static string? Problem(Hook hook)
    {
        if (hook.Find() is null) return $"not in this game: {hook.Wanted}";
        return hook.Also?.Invoke() is { } missing ? $"not in this game: {missing}" : null;
    }
}

/// <summary>Ctrl + the chosen key opens and closes the ledger (window thread; it only flips a flag).</summary>
internal static class LedgerKey
{
    static PropertyInfo? s_uiVisible, s_titleOpen;

    internal static MethodBase? Target()
    {
        var ui = AccessTools.TypeByName("Meitou.Game.PlayerInterface");
        if (ui is null) return null;
        s_uiVisible = AccessTools.Property(ui, "UiVisible");
        s_titleOpen = AccessTools.Property(ui, "TitleOpen");
        return AccessTools.Method(ui, "UiKey", [typeof(GameKey), typeof(bool), typeof(bool)]);
    }

    public static void Postfix(object __instance, GameKey key, bool ctrl, ref bool __result)
    {
        try
        {
            if (__result || !ctrl || Options.Current.LedgerKey != key) return;
            if (s_uiVisible?.GetValue(__instance) is false || s_titleOpen?.GetValue(__instance) is true) return;
            LedgerWindow.Open = !LedgerWindow.Open;
            __result = true;
        }
        catch (Exception e)
        {
            RentMod.LogError($"ledger key: {e.GetType().Name}: {e.Message}");
        }
    }
}

/// <summary>
/// The console command <c>rent</c>, so a script can drive the mod (the agent channel runs console lines; F10 rows cannot be scripted). Window thread:
/// it queues commands, never touches the world.
/// </summary>
internal static class RentConsole
{
    static Type? Host => AccessTools.TypeByName("Meitou.Game.DevTools.DevConsoleHost");

    internal static MethodBase? Target() => Host is { } host ? AccessTools.Method(host, "RegisterConsoleCommands", Type.EmptyTypes) : null;

    internal static string? Missing() =>
        Host is { } host && AccessTools.Field(host, "DevConsole") is null ? "Meitou.Game.DevTools.DevConsoleHost.DevConsole (field)" : null;

    const string Usage = "rent status | ledger | quote | take [building] | pay <lease> <cats> | extend <lease> | moveout <lease> | paydebt <debt> <cats> "
        + "| loan <cats> | buyback <lot> | book [building] | due [lease] | lapse [lease] | debt [cats] | collectors [debt] | endvisit | list";

    public static void AfterRegister(object __instance)
    {
        try
        {
            if (AccessTools.Field(__instance.GetType(), "DevConsole")?.GetValue(__instance) is not DevConsole console)
            {
                RentMod.LogError("console command: no console");
                return;
            }

            console.Register(new ConsoleCommand("rent", Usage, "Rent & Ruin test commands", Run));
        }
        catch (Exception e)
        {
            RentMod.LogError($"console command: {e.GetType().Name}: {e.Message}");
        }
    }

    static void Run(IReadOnlyList<string> args, DevConsole console)
    {
        string verb = args.Count > 0 ? args[0].ToLowerInvariant() : "status";
        string a1 = args.Count > 1 ? args[1] : "", a2 = args.Count > 2 ? args[2] : "";
        var snap = RentSystem.Current?.Published ?? Snapshot.Empty;
        switch (verb)
        {
            case "status":
                console.Print(RentMod.Status());
                return;
            case "ledger":
                LedgerWindow.Open = !LedgerWindow.Open;
                console.Print($"rent ledger {(LedgerWindow.Open ? "open" : "closed")}");
                return;
            case "quote":
                console.Print(snap.Selected is { } q
                    ? q.Why is null
                        ? $"{q.Key} {q.House} ({q.Town}): rent {q.Rent}/{q.Period}, deposit {q.Deposit}, to sign {q.ToSign}, sale price {q.SalePrice}; inn beds {q.InnBeds} week {q.InnWeek}"
                        : $"{q.Key} {q.House} ({q.Town}): not for rent: {q.Why}"
                    : "no building selected");
                return;
            case "list":
                foreach (var l in snap.Leases) console.Print($"{l.Id} {l.House} ({l.Town}) {l.State} rent {l.Rent}/{l.Period} due in {l.DueIn:0.0} h arrears {l.Arrears} ext {l.ExtensionsLeft}{(l.Leaving ? " leaving" : "")}");
                foreach (var d in snap.Debts) console.Print($"{d.Id} {d.Creditor} {d.Kind} balance {d.Balance} share {d.Share} visit in {d.VisitIn:0.0} h{(d.Escalated ? " escalated" : "")}");
                foreach (var lot in snap.Lots) console.Print($"{lot.Id} {lot.Town} {lot.Stacks} stacks fee {lot.Fee}{(lot.InTown ? " (in town)" : "")}{(lot.Free ? " free" : "")}");
                if (snap.Visit is { } v) console.Print($"visit {v.Debt} {v.Stage} balance {v.Balance} share {v.Share}");
                return;
        }

        RentCommand? cmd = verb switch
        {
            "take" => new RentHouse(a1.Length > 0 ? a1 : snap.Selected?.Key ?? "", "") { Tick = 0 },
            "pay" => new PayLease(a1, long.TryParse(a2, out long p) ? p : long.MaxValue) { Tick = 0 },
            "extend" => new ExtendLease(a1) { Tick = 0 },
            "moveout" => new MoveOutLease(a1) { Tick = 0 },
            "paydebt" => new PayDebt(a1, long.TryParse(a2, out long pd) ? pd : long.MaxValue) { Tick = 0 },
            "loan" => new TakeLoan(long.TryParse(a1, out long n) ? n : 1_000) { Tick = 0 },
            "buyback" => new BuyBack(a1) { Tick = 0 },
            "book" => new BookLodging(a1.Length > 0 ? a1 : snap.Selected?.Key ?? "") { Tick = 0 },
            "due" or "lapse" or "debt" or "collectors" or "endvisit" => new DebugRent(verb, a1) { Tick = 0 },
            _ => null,
        };
        if (cmd is null)
        {
            console.Error(Usage);
            return;
        }

        if (RentMod.Context is not { } c || RentSystem.Current is null)
        {
            console.Error("rent: no world yet");
            return;
        }

        c.Enqueue(cmd with { Tick = c.Tick + 1 });
        console.Print($"rent {verb}: queued for tick {c.Tick + 1} (mod commands wait while the game is paused: send resume)");
    }
}
