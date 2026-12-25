using System.Collections;
using System.Reflection;
using HarmonyLib;
using Meitou.Content;
using Meitou.Data;
using Meitou.Modding;
using RentAndRuin;
using RentAndRuin.Core;
using RentAndRuin.Game;

// Offline checks of Rent & Ruin against the game it was built for (see RentAndRuinCheck.csproj). Exit code = the number of failures.
string gameDir = typeof(Program).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == "GameDir")?.Value ?? "";
Console.WriteLine($"game: {gameDir}");
AppDomain.CurrentDomain.AssemblyResolve += (_, e) => FromGame(gameDir, e.Name);

int failures = 0;
string mode = args.FirstOrDefault() ?? "all";

if (mode is "all" or "hooks") CheckHooks();
if (mode is "all" or "settings") CheckSettings();
if (mode is "all" or "save") CheckSave();
if (mode is "all" or "records") CheckRecords();
if (mode is "all" or "ui") CheckUi();
if (mode is "import") ImportCheck.Run(Check, args.Skip(1).FirstOrDefault() ?? "test11");   // slow, needs a save: not part of "all"
if (mode is "inn") InnCheck.Run(Check, args.Skip(1).FirstOrDefault() ?? "");   // 0.2.5: a booked inn week is free at the game's bed payment; needs a save folder path

Console.WriteLine(failures == 0 ? "ALL PASS" : $"{failures} FAILED");
return failures;

void Check(bool ok, string what)
{
    Console.WriteLine((ok ? "PASS " : "FAIL ") + what);
    if (!ok) failures++;
}

void CheckHooks()
{
    var harmony = new Harmony("rentandruin.check");
    foreach (var hook in Hooks.All)
    {
        string? problem = Hooks.Problem(hook);
        Check(problem is null, $"{hook.Name}: {problem ?? Describe(hook.Find()!)}");
        if (problem is not null) continue;
        try
        {
            harmony.Patch(hook.Find()!, hook.Prefix, hook.Postfix);
            Check(true, $"{hook.Name}: patch applied");
        }
        catch (Exception e)
        {
            Check(false, $"{hook.Name}: patch refused: {e.GetBaseException().Message}");
        }
    }

    harmony.UnpatchAll("rentandruin.check");
    Check(Houses.Missing() is null, $"giving houses back: {Houses.Missing() ?? "every member found (Property, _properties, _resetBuildings, _publicFlags, _emptiedRevision, RegisterBuilding, Bind, ItemSlots.PlaceBuilding)"}");
    Check(Collectors.Missing() is null, $"removing crews: {Collectors.Missing() ?? "PopulationSystem.Despawn(World, Platoon, bool, bool, PlatoonGone, int) found"}");
    Check(Collectors.TalkMissing() is null, $"opening the demand talk: {Collectors.TalkMissing() ?? "World.SystemOf<T>, DialogueSystem.Start(World, CharacterId, CharacterId, int, bool, bool, int) and DialogueSystem.InOpenTalk(CharacterId) and DialogueSystem._opens found"}");

}

void CheckSettings()
{
    try
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        object?[] arguments = ["RentAndRuin", "Rent & Ruin", new RentSettings()];
        var group = (ModSettingsGroup)Activator.CreateInstance(typeof(ModSettingsGroup), flags, null, arguments, null)!;
        var shown = group.Settings.Select(s => $"{s.Label} [{s.Kind}]");
        Check(true, $"settings: {group.Settings.Count} accepted: {string.Join(" | ", shown)}");
    }
    catch (Exception e)
    {
        Check(false, $"settings refused: {e.GetBaseException().Message}");
    }

    foreach (string key in RentSettings.LedgerKeys.Where(k => k != "Off"))
        Check(RentSettings.KeyOf(key) is not null, $"settings: key '{key}' exists in this game");
    var o = new RentSettings().ToOptions();
    Check(o.Rules == new RentRules(), "settings: the defaults are the rules' defaults (report section 14)");
    Check(new RentSettings { Preset = "Hardcore" }.ToOptions().Rules.CollectorsMayKill, "settings: the Hardcore preset applies");
    Check(new RentSettings { Rhythm = "Daily", EquityPercent = 40 }.ToOptions().Rules is { Cadence: Cadence.Daily, EquityShare: 0.4 }, "settings: rhythm and rent-to-own read");
}

void CheckSave()
{
    var s = new LedgerState();
    s.Leases["L1"] = LeaseMachine.Sign("L1", "1.2:3", 4, "f", "5.6", new RentQuote(923, 923, 168, 923), 10, new RentRules()) with { HouseName = "Stephouse" };
    s.Debts["D2"] = DebtBook.Open("D2", "f", "5.6", 1_000, 10, new RentRules());
    s.Income.Sample(0, 100, 0);
    var sys = RentSystem.ForTest(null!, s);
    byte[] first = Bytes(sys);
    var loaded = RentSystem.ForTest(null!, new LedgerState());
    loaded.Read(new MemoryStream(first));
    Check(first.AsSpan().SequenceEqual(Bytes(loaded)), $"save: write, read, write gives the same {first.Length} bytes");

    var newer = RentSystem.ForTest(null!, new LedgerState());
    newer.Read(new MemoryStream([255]));
    Check(newer.State.Leases.Count == 0, "save: a newer format starts fresh without throwing");

    var unknown = RentSystem.ForTest(null!, new LedgerState());
    byte[] zero = [.. first];
    zero[0] = 0;
    unknown.Read(new MemoryStream(zero));
    Check(unknown.State.Leases.Count == 0 && unknown.State.Debts.Count == 0, "save: an unknown (older) format starts fresh without throwing");

    var junk = RentSystem.ForTest(null!, new LedgerState());
    junk.Read(new MemoryStream([1, 2, 3]));
    Check(junk.State.Leases.Count == 0, "save: cut-off data starts fresh without throwing");
}

void CheckRecords()
{
    // The base game plus RentAndRuin.mod through Meitou's own loader: the records the mod looks up are there, with the codes the mod registers.
    try
    {
        string mod = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", Ids.File));
        if (!File.Exists(mod)) mod = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", Ids.File));
        var install = GameInstall.Locate() ?? GameInstall.Open(@"E:\SteamLibrary\steamapps\common\Kenshi");
        var order = LoadOrder.BaseGame(install);
        order.Entries.Add(new LoadOrderEntry(Ids.File, mod));
        var db = GameDatabase.Load(order);
        Check(db.Find(Ids.FactionCollectors) is { } f && f.Name == "Debt Collectors", "records: the collectors' faction");
        int squads = 0;
        for (int t = 0; t < 4; t++)
            for (int n = Ids.MinCrew; n <= Ids.MaxCrew; n++)
                if (db.Find(Ids.Squad(t, n)) is { } sq && sq.GetReferences("squad").FirstOrDefault().Values.Value0 == n - 1) squads++;
        Check(squads == 44, $"records: {squads} of 44 crew squads, each boss + size-1 members");
        Check(db.Find(Ids.Boss[2])?.GetReferences("dialogue").Any(r => r.TargetStringId == Ids.DialogueDemand) == true, "records: a boss carries the demand dialogue");
        var call = db.Find(Ids.LineCall);
        Check(call?.GetReferences("interrupt").FirstOrDefault().TargetStringId == Ids.DialogueDemand, "records: the call line hands over the demand (interrupt)");
        Check(db.Find(Ids.ActTalkToLeader)?.GetInt("action name") == Ids.VanillaTalkToLeader, "records: the call line's effect is talk to leader");
        int[] codes = [Ids.ConditionCanPayAll, Ids.ConditionCanPayShare, Ids.ConditionHasMoney];
        Check(codes.All(c => db.Records.Values.Any(r => r.StringId.EndsWith(Ids.File) && r.GetInt("condition name") == c)), "records: the reply conditions use the mod's codes");
        int[] effects = [Ids.EffectPayAll, Ids.EffectPayShare, Ids.EffectAllIHave, Ids.EffectRefuse];
        Check(effects.All(c => db.Records.Values.Any(r => r.StringId.EndsWith(Ids.File) && r.GetInt("action name") == c)), "records: the reply effects use the mod's codes");
        foreach (string w in Ids.Weapons.SelectMany(x => x).Distinct())
            Check(db.Find(w) is { } wr && wr.GetFloat("blunt damage multiplier") >= 0.7f && wr.GetFloat("cut damage multiplier") <= 0.2f,
                $"records: crew weapon {w} ({db.Find(w)?.Name}) hits mostly blunt");
        Check(db.Issues.All(i => !i.File.Contains("RentAndRuin")), $"records: the loader reports {db.Issues.Count(i => i.File.Contains("RentAndRuin"))} problems in our file");
    }
    catch (Exception e)
    {
        Check(false, $"records: {e.GetType().Name}: {e.Message}");
    }
}

void CheckUi()
{
    // A ledger as the system would publish it: a late lease, a current one, a debt, an impound lot, a selected house that is also an inn.
    var sys = RentSystem.ForTest(null!, new LedgerState());
    sys.Published = new Snapshot(100, 500, 1_200, true,
        [
            new LeaseRow("L1", "Stephouse", "Stack", 923, "week", LeaseState.Late, 30, 14, 1_015, 2, 923, 0, 24_000, "Beep", false),
            new LeaseRow("L2", "Small Shack", "Squin", 154, "week", LeaseState.Current, 50, double.NaN, 0, 2, 154, 0, 4_000, "Beep", false),
        ],
        [new DebtRow("D3", "United Cities", 1_410, 282, 70, DebtKind.Rent, false, "Beep", 0)],
        [new LotRow("I4", "Stack", 3, 420, 200, true, false)],
        new QuoteRow("1.2:3", "Stephouse", "Stack", 24_000, 923, 923, 1_846, "week", null, null, 4, 750),
        null, 8_000, "Rent late: 1,015", true, "status");
    var host = new Meitou.Game.Ui.UiHost();
    var problems = new List<string>();
    host.Diagnostic += d => problems.Add($"{d.Operation}: {d.Error.Message}");
    host.Register(new RentAndRuin.Ui.LedgerWindow());
    var quote = sys.Published.Selected!;
    IReadOnlyList<Meitou.Game.Ui.UiBuildingAction> Actions(string building) => host.BuildingActions(
        new Meitou.Game.Ui.UiBuildingContext(new(building, null, null, "Selected building", false), null!, () => 100, _ => { }));
    var actions = Actions(quote.Key);
    Check(actions.Count == 2 && actions[0].Caption.StartsWith("To rent") && actions[1].Caption.StartsWith("Book beds"),
        "ui: the engine's building action list contains rent and book buttons for the inspected building");
    RentAndRuin.Ui.LedgerWindow.Open = false;
    if (actions.Count > 0) actions[0].Press();
    Check(RentAndRuin.Ui.LedgerWindow.Open, "ui: pressing the building's rent button opens the ledger");
    Check(Actions("another-building").Count == 0, "ui: a stale quote never adds a button to a different building");
    sys.Published = sys.Published with { Selected = quote with { Why = "not for sale", InnBeds = 0 } };
    Check(Actions(quote.Key).Count == 0, "ui: a building without a rent offer or beds has no mod button");
    sys.Published = sys.Published with { Selected = quote with { LeaseId = "L1", Why = "already rented", InnBeds = 0 } };
    Check(Actions(quote.Key).SingleOrDefault()?.Caption.StartsWith("Rented") == true, "ui: a leased property opens the existing lease");
    sys.Published = sys.Published with { Selected = quote };
    Check(!RentAndRuin.Ui.LedgerWindow.BuildingActions(quote.Key, Options.Current with { BuildingPanel = false }, sys.Published).Any(),
        "ui: the building panel setting hides the buttons");
    IReadOnlyList<Meitou.Data.Ui.UiControl> Frame(int w = 1920, int h = 1080) => host.Arrange(Meitou.Data.Ui.UiMode.Meitou, w, h,
        new Meitou.Data.Ui.UiBindings(), new Dictionary<string, Meitou.Data.Ui.UiRect> { [Meitou.Game.Ui.UiSlots.Overlay] = new(0, 0, w, h),
            [Meitou.Game.Ui.UiSlots.Toolbar] = new(1645, 748, 195, 67) });
    Meitou.Data.Ui.UiControl? Find(string prefix) => Frame().LastOrDefault(c => c.Caption.StartsWith(prefix, StringComparison.Ordinal) && c.Action.Length > 0);
    RentAndRuin.Ui.LedgerWindow.Open = false;
    Check(Find("Rent late") is { } line && line.Bounds.Y > 700 && line.Bounds.Y < 748, $"ui: the money line sits just above the money panel ({Find("Rent late")?.Bounds})");
    Check(Find("Rent late") is { } l2 && host.Dispatch(l2) && RentAndRuin.Ui.LedgerWindow.Open, "ui: clicking the money line opens the ledger");
    var theme = typeof(ModWindowStyling.MeitouWindowTheme);
    var slice = AccessTools.Method(AccessTools.TypeByName("Meitou.Game.Ui.Hud.HudComposer"), "DrawControlSlice");
    var prefix = AccessTools.Method(theme, "PaintNative");
    var patcher = new Harmony("rentandruin.check.native");
    patcher.Patch(slice, prefix: new HarmonyMethod(prefix));
    try
    {
        AccessTools.Field(theme, "extension").SetValue(null, "RentAndRuin");
        AccessTools.Field(theme, "active").SetValue(null, true);
        var ledger = Frame();
        var other = ledger.First() with { Name = "Other:panel", Skin = "MeitouModPlate" };
        object?[] parameters = { ledger.Append(other).ToArray(), System.Numerics.Vector2.Zero, null };
        prefix.Invoke(null, parameters);
        var painted = (IReadOnlyList<Meitou.Data.Ui.UiControl>)parameters[0]!;
        Check(painted.Count > ledger.Count + 1 && painted.Any(c => c.Properties.ContainsKey("ImageTexture")),
            "ui: native painter adds atlas surfaces to the ledger");
        Check(ReferenceEquals(painted.Last(), other), "ui: native painter leaves another extension alone");
    }
    finally
    {
        AccessTools.Field(theme, "active").SetValue(null, false);
        patcher.Unpatch(slice, prefix);
    }
    foreach (string b in new[] { "BOOK A WEEK", "PAY 1,015", "MORE TIME (2)", "MOVE OUT", "SHARE 282", "GET THEM (420)", "BORROW 1,000", "BORROW 8,000", "X" })
        Check(Find(b) is not null, $"ui: button {b}");
    Check(Frame().Any(c => c.Caption == "ALL 1,410" && c.Action.Length == 0), "ui: ALL 1,410 is shown off (the purse holds 1,200)");
    Check(Frame().Any(c => c.Caption == "RENT IT (1,846)" && c.Action.Length == 0), "ui: RENT IT (1,846) is shown off (the purse holds 1,200)");
    sys.Published = sys.Published with { Purse = 30_000 };
    Check(Find("RENT IT (1,846)") is not null && Find("ALL 1,410") is not null, "ui: with 30,000 cats RENT IT and ALL are buttons");
    sys.Published = sys.Published with { Purse = 1_200 };
    var all = Frame();
    var buttons = all.Where(c => c.Action.Length > 0 || c.Caption.Length > 0).ToList();
    int overlaps = 0;
    for (int i = 0; i < buttons.Count; i++)
        for (int j = i + 1; j < buttons.Count; j++)
        {
            var a = buttons[i].Bounds; var b = buttons[j].Bounds;
            if (buttons[i].Caption.Length == 0 || buttons[j].Caption.Length == 0) continue;
            bool hit = a.X < b.X + b.Width - 1 && b.X < a.X + a.Width - 1 && a.Y < b.Y + b.Height - 1 && b.Y < a.Y + a.Height - 1;
            if (hit) { overlaps++; Console.WriteLine($"     overlap: '{buttons[i].Caption}' {a} / '{buttons[j].Caption}' {b}"); }
        }
    Check(overlaps == 0, $"ui: no two captioned controls overlap ({overlaps})");
    var dump = new List<object>();
    foreach (var (w, h) in new[] { (1920, 1080), (2560, 1440) })
        dump.Add(new { width = w, height = h, controls = Frame(w, h).Select(c => new { c.Name, c.Type, c.Caption, x = c.Bounds.X, y = c.Bounds.Y,
            w = c.Bounds.Width, h = c.Bounds.Height }) });
    File.WriteAllText("ui-ledger-dump.json", System.Text.Json.JsonSerializer.Serialize(dump));
    Check(Find("X") is { } x && host.Dispatch(x) && !RentAndRuin.Ui.LedgerWindow.Open, "ui: X closes the ledger");
    Check(problems.Count == 0, $"ui: UI host diagnostics: {string.Join("; ", problems)}");
}

static byte[] Bytes(RentSystem system)
{
    var stream = new MemoryStream();
    system.Write(stream);
    return stream.ToArray();
}

static string Describe(MethodBase method)
{
    var parameters = method.GetParameters().Select(p => $"{p.ParameterType.Name} {p.Name}");
    return $"found {method.DeclaringType?.FullName}.{method.Name}({string.Join(", ", parameters)})";
}

static Assembly? FromGame(string gameDir, string name)
{
    string file = Path.Combine(gameDir, new AssemblyName(name).Name + ".dll");
    return File.Exists(file) ? Assembly.LoadFrom(file) : null;
}
