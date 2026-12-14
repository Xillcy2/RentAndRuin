using System.Reflection;
using Meitou.Content;
using Meitou.Data;
using Meitou.Data.Fcs;
using RentAndRuin;

// Rent & Ruin's records generator. Every record copies a BASE-GAME record (never the author's load order, which would carry other mods' additions).
// Usage: generate [out folder] | check [file]. Exit code = number of problems.
string gameDir = typeof(Ids).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == "GameDir")?.Value ?? "";
AppDomain.CurrentDomain.AssemblyResolve += (_, e) =>
{
    string file = Path.Combine(gameDir, new AssemblyName(e.Name).Name + ".dll");
    return File.Exists(file) ? Assembly.LoadFrom(file) : null;
};

string mode = args.FirstOrDefault() ?? "generate";
string projectDir = FindProjectRoot();
string target = args.Length > 1 ? args[1] : Path.Combine(projectDir, Ids.File);
return mode switch
{
    "generate" => Generator.Generate(target),
    "check" => Generator.Check(target),
    _ => Usage(),
};

static int Usage()
{
    Console.WriteLine("RentAndRuinTools generate [file] | check [file]");
    return 1;
}

static string FindProjectRoot()
{
    var dir = new DirectoryInfo(AppContext.BaseDirectory);
    while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "RentAndRuin.csproj"))) dir = dir.Parent;
    return dir?.FullName ?? throw new DirectoryNotFoundException("RentAndRuin.csproj not found above the tool");
}

static class Generator
{
    static GameDatabase? s_base;

    static string KenshiFolder()
    {
        if (Environment.GetEnvironmentVariable("KENSHI_DIR") is { Length: > 0 } env) return env;
        string launcher = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Meitou", "launcher.json");
        if (File.Exists(launcher) && System.Text.Json.JsonDocument.Parse(File.ReadAllText(launcher)).RootElement.TryGetProperty("KenshiPath", out var p)
            && p.GetString() is { Length: > 0 } path) return path;
        return GameInstall.Locate()?.Root ?? throw new DirectoryNotFoundException("Kenshi folder not found: set KENSHI_DIR");
    }

    static GameDatabase Base()
    {
        if (s_base is not null) return s_base;
        var install = GameInstall.Open(KenshiFolder());
        s_base = GameDatabase.Load(LoadOrder.BaseGame(install));
        Console.WriteLine($"base game: {s_base.Records.Count:N0} records from {string.Join(", ", s_base.Files)}");
        return s_base;
    }

    static GameRecord Need(string id) => Base().Find(id) ?? throw new InvalidDataException($"record {id} is not in the base game");

    static FcsRecord New(FcsRecordType type, string id, string name) => new() { Type = (int)type, StringId = id, Name = name, Flags = 0 };

    /// <summary>A full copy of a base-game record under a new id and name: every field, reference list and instance.</summary>
    static FcsRecord Copy(GameRecord from, string id, string name)
    {
        var r = New(from.Type, id, name);
        foreach (var (k, v) in from.Bools) r.Bools[k] = v;
        foreach (var (k, v) in from.Floats) r.Floats[k] = v;
        foreach (var (k, v) in from.Ints) r.Ints[k] = v;
        foreach (var (k, v) in from.Vector3S) r.Vector3S[k] = v;
        foreach (var (k, v) in from.Vector4S) r.Vector4S[k] = v;
        foreach (var (k, v) in from.Strings) r.Strings[k] = v;
        foreach (var (k, v) in from.Filenames) r.Filenames[k] = v;
        foreach (string list in from.ReferenceLists)
        {
            var refs = from.GetReferences(list).Select(g => new FcsReference(g.TargetStringId, g.Values.Value0, g.Values.Value1, g.Values.Value2)).ToList();
            if (refs.Count > 0) r.References[list] = refs;
        }

        foreach (var inst in from.Instances.Values.Where(i => !i.IsCleared))
        {
            var fi = new FcsInstance { Id = inst.Id, Target = inst.Target, Position = inst.Position, Rotation = inst.Rotation };
            fi.States.AddRange(inst.States);
            r.Instances.Add(fi);
        }

        return r;
    }

    static void Set(FcsRecord r, string list, params (string Target, int V0, int V1, int V2)[] refs) =>
        r.References[list] = [.. refs.Select(x => new FcsReference(x.Target, x.V0, x.V1, x.V2))];

    public static int Generate(string path)
    {
        var records = new List<FcsRecord>();

        // ---- the faction: neutral to all, no bounties, its members' blows move no relations ----
        var faction = Copy(Need(Ids.NeutralFaction), Ids.FactionCollectors, "Debt Collectors");
        faction.References.Clear();
        faction.Ints["default relation"] = 0;
        faction.Bools["offers bounties"] = false;
        Set(faction, "relations", (Ids.PlayerFaction, 0, 0, 0));
        records.Add(faction);

        // ---- the AI package: no goals of their own; the mod orders them (walk up, attack, leave) ----
        var ai = New(FcsRecordType.AiPackage, Ids.AiCollectors, "Debt collectors AI");
        ai.Ints["signal func"] = 0;
        ai.Ints["unloaded func"] = 0;
        records.Add(ai);

        // ---- characters: four tiers of mercenaries with blunt weapons, and a boss per tier who carries the demand dialogue ----
        string[] memberSource = [Ids.Mercenary, Ids.Mercenary, Ids.MercenaryHeavy, Ids.MercenaryHeavy];
        for (int tier = 0; tier < 4; tier++)
        {
            foreach (bool boss in new[] { false, true })
            {
                string id = boss ? Ids.Boss[tier] : Ids.Collector[tier];
                string name = boss ? $"{Ids.TierName[tier]} Boss" : Ids.TierName[tier];
                var c = Copy(Need(boss ? Ids.MercenaryCaptain : memberSource[tier]), id, name);
                Set(c, "faction", (Ids.FactionCollectors, 0, 0, 0));
                c.References.Remove("weapon");
                c.References.Remove("inventory");
                c.References.Remove("crossbows");
                c.References.Remove("dialogue package");
                // val0 quantity, val1 0 = on the hip, val2 relative chance (CharacterGenerator weapons): one blunt weapon of the tier's list.
                Set(c, "weapons", [.. Ids.Weapons[tier].Select(w => (w, 1, 0, 100))]);
                int skill = Ids.Skill[tier] + (boss ? 5 : 0);
                c.Ints["combat stats"] = skill;
                c.Ints["unarmed stats"] = skill;
                c.Ints["ranged stats"] = 0;
                c.Ints["wages"] = 0;
                c.Ints.Remove("faction importance");
                c.Floats["faction importance"] = 0f;   // a float, as the game reads it (Guild & Quests 0.6.2 note)
                if (boss) Set(c, "dialogue", (Ids.DialogueDemand, 0, 0, 0));
                else c.References.Remove("dialogue");
                records.Add(c);
            }
        }

        // ---- squads: one per tier and size (boss + size-1 members), so the mod chooses the exact crew ----
        var sourceSquad = Need(Ids.MercenaryWanderers);
        for (int tier = 0; tier < 4; tier++)
            for (int size = Ids.MinCrew; size <= Ids.MaxCrew; size++)
            {
                var s = Copy(sourceSquad, Ids.Squad(tier, size), $"Debt collectors ({Ids.TierName[tier]}, {size})");
                Set(s, "leader", (Ids.Boss[tier], 1, 0, 0));
                Set(s, "squad", (Ids.Collector[tier], size - 1, size - 1, 0));
                s.References.Remove("squad2");
                Set(s, "faction", (Ids.FactionCollectors, 0, 0, 0));
                Set(s, "AI packages", (Ids.AiCollectors, 0, 0, 0));
                s.References.Remove("dialog leader");
                s.References.Remove("dialog squad");
                s.References.Remove("vendors");
                s.Strings["name"] = "Debt Collectors";
                s.Bools["dont multiply"] = true;
                records.Add(s);
            }

        // ---- dialogue ----
        FcsRecord Line(string id, int speaker, string text, params string[] next)
        {
            var l = New(FcsRecordType.DialogueLine, id, text.Length > 40 ? text[..40] : text);
            l.Ints["speaker"] = speaker;
            l.Strings["text0"] = text;
            if (next.Length > 0) Set(l, "lines", [.. next.Select(n => (n, 0, 0, 0))]);
            records.Add(l);
            return l;
        }

        FcsRecord Action(string id, string name, params (string Key, int Value)[] ints)
        {
            var a = New(FcsRecordType.DialogAction, id, name);
            foreach (var (k, v) in ints) a.Ints[k] = v;
            records.Add(a);
            return a;
        }

        FcsRecord Dialogue(string id, string name, string root)
        {
            var d = New(FcsRecordType.Dialogue, id, name);
            Set(d, "lines", (root, 0, 0, 0));
            records.Add(d);
            return d;
        }

        Action(Ids.ActTalkToLeader, "rent collectors talk to leader", ("action name", Ids.VanillaTalkToLeader));
        Action(Ids.CondCanPayAll, "rent can pay all", ("condition name", Ids.ConditionCanPayAll), ("compare by", 0), ("who", 0));
        Action(Ids.CondCanPayShare, "rent can pay the share", ("condition name", Ids.ConditionCanPayShare), ("compare by", 0), ("who", 0));
        Action(Ids.CondHasMoney, "rent has any money", ("condition name", Ids.ConditionHasMoney), ("compare by", 0), ("who", 0));
        Action(Ids.ActPayAll, "rent pay all", ("action name", Ids.EffectPayAll));
        Action(Ids.ActPayShare, "rent pay the share", ("action name", Ids.EffectPayShare));
        Action(Ids.ActAllIHave, "rent pay all I have", ("action name", Ids.EffectAllIHave));
        Action(Ids.ActRefuse, "rent refuse to pay", ("action name", Ids.EffectRefuse));

        // The call: a speech bubble whose line sends the boss to the tenant (talk to leader) and hands him the demand as an interrupt, which the
        // engine opens when he arrives (DialogueSystem.Start uses a pending interrupt first; the boss's own dialogue list also has the demand).
        Dialogue(Ids.DialogueCall, "Debt collectors call", Ids.LineCall);
        var call = Line(Ids.LineCall, 0, "You there! The landlord wants a word with you.");
        Set(call, "effects", (Ids.ActTalkToLeader, 0, 0, 0));
        Set(call, "interrupt", (Ids.DialogueDemand, 0, 0, 0));

        Dialogue(Ids.DialogueDemand, "Debt collectors demand", Ids.LineDemand);
        Line(Ids.LineDemand, 0, "You owe the landlord, and today is collection day. Pay up, or we take it out of your hide.",
            Ids.ReplyAll, Ids.ReplyShare, Ids.ReplyMost, Ids.ReplyCant, Ids.ReplyNo);
        var all = Line(Ids.ReplyAll, 1, "Here, all of it.", Ids.AnswerAll);
        Set(all, "conditions", (Ids.CondCanPayAll, 1, 0, 0));
        Set(all, "effects", (Ids.ActPayAll, 0, 0, 0));
        var share = Line(Ids.ReplyShare, 1, "Take this week's share.", Ids.AnswerShare);
        Set(share, "conditions", (Ids.CondCanPayShare, 1, 0, 0));
        Set(share, "effects", (Ids.ActPayShare, 0, 0, 0));
        var most = Line(Ids.ReplyMost, 1, "It's all I have.", Ids.AnswerMost);
        Set(most, "conditions", (Ids.CondHasMoney, 1, 0, 0), (Ids.CondCanPayAll, 0, 0, 0));
        Set(most, "effects", (Ids.ActAllIHave, 0, 0, 0));
        Set(Line(Ids.ReplyCant, 1, "I can't pay.", Ids.AnswerCant), "effects", (Ids.ActRefuse, 0, 0, 0));
        Set(Line(Ids.ReplyNo, 1, "Get lost.", Ids.AnswerNo), "effects", (Ids.ActRefuse, 0, 0, 0));

        // Each answer has one reply after it: a line with no reply after it ends a player conversation without being shown (Guild & Quests 0.6.2).
        Line(Ids.AnswerAll, 0, "Pleasure doing business. Don't make us come back.", Ids.OkAll);
        Line(Ids.AnswerShare, 0, "That will do, for now. Same time next week.", Ids.OkShare);
        Line(Ids.AnswerMost, 0, "We'll see if it's enough.", Ids.OkMost);
        Line(Ids.AnswerCant, 0, "Then we'll take it out of your hide.", Ids.OkCant);
        Line(Ids.AnswerNo, 0, "Wrong answer.", Ids.OkNo);
        Line(Ids.OkAll, 1, "Goodbye.");
        Line(Ids.OkShare, 1, "Fine.");
        Line(Ids.OkMost, 1, "...");
        Line(Ids.OkCant, 1, "...");
        Line(Ids.OkNo, 1, "...");

        // Speech bubbles the mod plays at the end of a visit.
        Dialogue(Ids.DialogueSameTime, "Debt collectors leave", Ids.LineSameTime);
        Line(Ids.LineSameTime, 0, "Same time next week.");
        Dialogue(Ids.DialogueBeaten, "Debt collectors beaten", Ids.LineBeaten);
        Line(Ids.LineBeaten, 0, "This isn't over. The debt just went up.");
        Dialogue(Ids.DialoguePatchUp, "Debt collectors patch up", Ids.LinePatchUp);
        Line(Ids.LinePatchUp, 0, "Patch them up. Dead people don't pay.");
        Dialogue(Ids.DialogueTaken, "Debt collectors take", Ids.LineTaken);
        Line(Ids.LineTaken, 0, "We'll take what you owe, then.");

        var file = new FcsFile
        {
            FileType = FcsFileType.V16, Version = 1, Author = "roscatoday",
            Description = "Rent & Ruin: the debt collectors (their faction, crews and talk). Needs the Rent & Ruin code mod.", NextId = 1000,
        };
        file.Records.AddRange(records);
        FcsWriter.WriteFile(file, path);
        Console.WriteLine($"wrote {records.Count} records to {path}");
        return Check(path);
    }

    /// <summary>The base game with the generated file through Meitou's own loader: every problem the loader reports about our file, and every reference
    /// of ours that names a record the base game and our file do not have.</summary>
    public static int Check(string path)
    {
        var install = GameInstall.Open(KenshiFolder());
        var order = LoadOrder.BaseGame(install);
        order.Entries.Add(new LoadOrderEntry(Ids.File, path));
        var db = GameDatabase.Load(order);
        int problems = 0;
        foreach (var issue in db.Issues.Where(i => i.File.Contains("RentAndRuin", StringComparison.OrdinalIgnoreCase)))
        {
            Console.WriteLine($"ISSUE {issue}");
            problems++;
        }

        var ours = db.Records.Values.Where(r => r.StringId.EndsWith("-" + Ids.File, StringComparison.Ordinal)).ToList();
        foreach (var r in ours)
            foreach (string list in r.ReferenceLists)
                foreach (var g in r.GetReferences(list))
                    if (db.Find(g.TargetStringId) is null)
                    {
                        Console.WriteLine($"BROKEN {r.StringId} {r.Name}: {list} -> {g.TargetStringId}");
                        problems++;
                    }

        foreach (int tier in Enumerable.Range(0, 4))
            foreach (string w in Ids.Weapons[tier])
                if (db.Find(w) is not { Type: FcsRecordType.Weapon })
                {
                    Console.WriteLine($"WEAPON {w} (tier {tier}) is not a base-game weapon");
                    problems++;
                }

        Console.WriteLine($"check: {ours.Count} records of ours loaded, {problems} problems");
        return problems;
    }
}
