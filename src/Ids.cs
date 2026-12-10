namespace RentAndRuin;

/// <summary>
/// The string ids of the records RentAndRuin.mod defines, and the mod's dialogue codes: written by the generator (Tools/RentAndRuinTools), looked up
/// by the mod; one file, compiled into both. Numbers are fixed forever (a renumbered record is a different record in every save): add new ones, never
/// reuse or change one.
/// </summary>
public static class Ids
{
    public const string File = "RentAndRuin.mod";
    static string Of(int n) => $"{n}-{File}";

    /// <summary>The debt collectors' own faction: neutral to everyone, so a fight with them never pulls a town's guards in (PROGRESS, M3).</summary>
    public static readonly string FactionCollectors = Of(101);

    /// <summary>Crew members per tier (thugs, enforcers, veterans, elites) and each tier's boss (the one who talks).</summary>
    public static readonly string[] Collector = [Of(201), Of(202), Of(203), Of(204)];
    public static readonly string[] Boss = [Of(211), Of(212), Of(213), Of(214)];

    public const int MinCrew = 2, MaxCrew = 12;

    /// <summary>The crew squad of a tier and size (boss + size-1 members), 2..12 people.</summary>
    public static string Squad(int tier, int size) => Of(1000 + Math.Clamp(tier, 0, 3) * 20 + Math.Clamp(size, MinCrew, MaxCrew));

    /// <summary>The collectors' AI package: no goals of their own (the mod gives their orders).</summary>
    public static readonly string AiCollectors = Of(901);

    // Dialogue: the call (a bubble whose line walks the boss up and hands over the demand), the demand (the conversation), and bubbles.
    public static readonly string DialogueCall = Of(401), DialogueDemand = Of(402), DialogueSameTime = Of(403), DialogueBeaten = Of(404),
        DialoguePatchUp = Of(405), DialogueTaken = Of(406);

    public static readonly string LineCall = Of(501), LineDemand = Of(502), ReplyAll = Of(503), ReplyShare = Of(504), ReplyMost = Of(505),
        ReplyCant = Of(506), ReplyNo = Of(507), AnswerAll = Of(508), AnswerShare = Of(509), AnswerMost = Of(510), AnswerCant = Of(511),
        AnswerNo = Of(512), OkAll = Of(513), OkShare = Of(514), OkMost = Of(515), OkCant = Of(516), OkNo = Of(517), LineSameTime = Of(518),
        LineBeaten = Of(519), LinePatchUp = Of(520), LineTaken = Of(521);

    public static readonly string ActTalkToLeader = Of(601), CondCanPayAll = Of(602), CondCanPayShare = Of(603), CondHasMoney = Of(604),
        ActPayAll = Of(611), ActPayShare = Of(612), ActAllIHave = Of(613), ActRefuse = Of(614);

    // Mod dialogue codes (ModContext.AddDialogueCondition / AddDialogueEffect; 1000 and up, one number space per kind; Guild & Quests uses 7101-7106).
    public const int ConditionCanPayAll = 4100, ConditionCanPayShare = 4101, ConditionHasMoney = 4103;
    public const int EffectPayAll = 4110, EffectPayShare = 4111, EffectAllIHave = 4112, EffectRefuse = 4113;

    /// <summary>The engine's dialogue effect "talk to leader" (the NPC's squad leader walks up to the player and opens the conversation).</summary>
    public const int VanillaTalkToLeader = 2;

    // Base-game records the generator copies and the mod reads.
    public const string Mercenary = "1227-gamedata.base", MercenaryHeavy = "1292-gamedata.base", MercenaryCaptain = "1289-gamedata.base";
    public const string MercenaryWanderers = "43388-rebirth.mod", NeutralFaction = "1088-gamedata.base", PlayerFaction = "204-gamedata.base";

    /// <summary>
    /// The crew's weapons per tier: base-game weapons that hit mostly blunt (measured 2026-11-15, scan_blunt_weapons.py: blunt / cut multipliers):
    /// Iron Stick 0.7/0.1, Iron Club 0.85/0.1, Jitte 0.9/0.0, Mercenary Club 1.0/0.2, Heavy Jitte 1.3/0.0. Blunt hits bleed far less than cuts.
    /// </summary>
    public static readonly string[][] Weapons =
    [
        ["2064-gamedata.base"],                         // Iron Stick
        ["52295-rebirth.mod", "52303-rebirth.mod"],     // Iron Club, Jitte
        ["2110-gamedata.base", "52303-rebirth.mod"],    // Mercenary Club, Jitte
        ["52290-rebirth.mod"],                          // Heavy Jitte
    ];

    /// <summary>The crew's combat skill per tier (report 9.1: thugs, enforcers, veterans, elites).</summary>
    public static readonly int[] Skill = [15, 30, 50, 70];

    public static readonly string[] TierName = ["Debt Collector", "Debt Enforcer", "Veteran Collector", "Elite Collector"];
}
