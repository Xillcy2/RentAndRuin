using Meitou.Modding;
using RentAndRuin.Core;
using GameKey = Meitou.Game.Host.Input.Key;

namespace RentAndRuin;

/// <summary>
/// The settings group on Esc > Settings > Mods. The game's rules (docs/modding.md "Settings"): public get/set properties marked [Setting], in
/// declaration order; bool = Off/On switch, int = slider (Min and Max required), string with Options = a list. One bad setting refuses the whole
/// mod, so the check program builds this group offline. The player's values live in meitou.user.json; the values below are the defaults (report
/// section 14's recommendations). The page sets a property on the window thread and raises Changed.
/// </summary>
public sealed class RentSettings
{
    internal static readonly string[] LedgerKeys = ["Ctrl+R", "Ctrl+Y", "Off"];
    internal static readonly string[] PresetNames = ["Custom", "Relaxed", "Standard", "Harsh", "Hardcore"];
    internal static readonly string[] Rhythms = ["Weekly", "Daily"];
    internal static readonly string[] Adaptations = ["Off", "Mod list", "Mod list and my income"];
    internal static readonly string[] Escalations = ["Off", "Bounty", "Blacklist"];

    [Setting("Rent & Ruin", Hint = "Off: no rent is charged, no collectors come, leases wait (the mod stays loaded).")]
    public bool Enabled { get; set; } = true;

    [Setting("Rules", Options = ["Custom", "Relaxed", "Standard", "Harsh", "Hardcore"],
        Hint = "Custom uses the settings below. Relaxed: 3 extensions, no collectors. Harsh: daily rent, no payment plan. Hardcore: collectors may kill.")]
    public string Preset { get; set; } = "Custom";

    [Setting("Rent rhythm", Options = ["Weekly", "Daily"], Hint = "How often rent falls due. Daily rent costs 15% more.")]
    public string Rhythm { get; set; } = "Weekly";

    [Setting("Payback weeks", Min = 8, Max = 104, Hint = "Weeks of rent that add up to the house's price. Higher = cheaper rent.")]
    public int PaybackWeeks { get; set; } = 26;

    [Setting("Economy adaptation", Options = ["Off", "Mod list", "Mod list and my income"],
        Hint = "Mod list: rent follows what your mods make houses cost and loot pay. My income: a rent above a quarter of your week's income is lowered.")]
    public string Adaptation { get; set; } = "Mod list and my income";

    [Setting("Pay automatically", Hint = "Rent is paid from your money on the due hour when you have it.")]
    public bool AutoPay { get; set; } = true;

    [Setting("Extensions", Min = 0, Max = 3, Hint = "Extra time you may ask for each time rent is late (3 days each, 15% fee).")]
    public int Extensions { get; set; } = 2;

    [Setting("Debt collectors", Hint = "Off: debts still grow and can be paid in the ledger, but nobody comes for them.")]
    public bool Collectors { get; set; } = true;

    [Setting("Paying the share spares the beating",
        Hint = "On: paying a fifth of the debt (to the collectors, or in the ledger before they come) sends them away. Off: only paying all of it.")]
    public bool InstallmentSparesBeating { get; set; } = true;

    [Setting("Collectors may kill", Hint = "Off: a beating never kills. On (hardcore): no protection from death during a visit.")]
    public bool CollectorsMayKill { get; set; }

    [Setting("After failed visits", Options = ["Off", "Bounty", "Blacklist"],
        Hint = "What happens when the collectors failed too often: a bounty with the landlord's law, or the landlord's faction refuses you for good.")]
    public string Escalation { get; set; } = "Bounty";

    [Setting("Failed visits before that", Min = 1, Max = 10)]
    public int EscalateAfter { get; set; } = 5;

    [Setting("Rent holiday when a town falls", Hint = "No rent is due while the town is ruined or occupied.")]
    public bool RentHoliday { get; set; } = true;

    [Setting("Rent to own (% of rent)", Min = 0, Max = 100,
        Hint = "This share of every rent payment counts toward buying the house; at its price the house is yours. 0 = off.")]
    public int EquityPercent { get; set; }

    [Setting("Loans", Hint = "The ledger offers loans from the Traders Guild, paid back like a debt.")]
    public bool Loans { get; set; } = true;

    [Setting("Garnish earnings (%)", Min = 0, Max = 50, Hint = "While you owe money, this share of the money you take in each hour goes to the creditor. 0 = off.")]
    public int GarnishPercent { get; set; }

    [Setting("Rent line on buildings", Hint = "The rent price and a Rent button for the building you selected (a small box above the building panel).")]
    public bool BuildingPanel { get; set; } = true;

    [Setting("Rent line by the money", Hint = "\"Rent due in 2d\" or \"Debt 1,410\" just above your money.")]
    public bool MoneyLine { get; set; } = true;

    [Setting("Ledger key", Options = ["Ctrl+R", "Ctrl+Y", "Off"], Hint = "Opens the rent ledger (also F10 and the console command 'rent ledger').")]
    public string LedgerKey { get; set; } = LedgerKeys[0];

    /// <summary>The settings as the mod reads them.</summary>
    internal Options ToOptions()
    {
        var custom = new RentRules
        {
            Cadence = Rhythm == "Daily" ? Cadence.Daily : Cadence.Weekly,
            PaybackWeeks = Math.Clamp(PaybackWeeks, 8, 104),
            Adaptation = Adaptation switch { "Off" => Core.Adaptation.Off, "Mod list" => Core.Adaptation.ModList, _ => Core.Adaptation.ModListAndIncome },
            AutoPay = AutoPay,
            ExtensionsPerMiss = Math.Clamp(Extensions, 0, 3),
            Collectors = Collectors,
            InstallmentSparesBeating = InstallmentSparesBeating,
            CollectorsMayKill = CollectorsMayKill,
            Escalation = Escalation switch { "Off" => Core.Escalation.Off, "Blacklist" => Core.Escalation.Blacklist, _ => Core.Escalation.Bounty },
            EscalateAfterVisits = Math.Clamp(EscalateAfter, 1, 10),
            RentHolidayAfterRaid = RentHoliday,
            EquityShare = Math.Clamp(EquityPercent, 0, 100) / 100.0,
            Loans = Loans,
            GarnishShare = Math.Clamp(GarnishPercent, 0, 50) / 100.0,
        };
        var preset = Enum.TryParse<Core.Preset>(Preset, ignoreCase: true, out var p) ? p : Core.Preset.Custom;
        return new Options
        {
            Enabled = Enabled, Rules = Presets.Apply(preset, custom), Preset = preset, BuildingPanel = BuildingPanel, MoneyLine = MoneyLine,
            LedgerKey = KeyOf(LedgerKey),
        };
    }

    /// <summary>"Ctrl+R" to the key R; "Off" (or anything else) to none.</summary>
    internal static GameKey? KeyOf(string text)
    {
        if (!text.StartsWith("Ctrl+", StringComparison.OrdinalIgnoreCase)) return null;
        return Enum.TryParse<GameKey>(text[5..], ignoreCase: true, out var key) ? key : null;
    }
}

/// <summary>The settings as the mod reads them: one immutable object, replaced whole when a setting changes.</summary>
internal sealed record Options
{
    internal static volatile Options Current = new();

    public bool Enabled { get; init; } = true;
    public RentRules Rules { get; init; } = new();
    public Core.Preset Preset { get; init; } = Core.Preset.Custom;
    public bool BuildingPanel { get; init; } = true;
    public bool MoneyLine { get; init; } = true;
    public GameKey? LedgerKey { get; init; } = GameKey.R;

    internal string Describe()
    {
        if (!Enabled) return "off";
        var r = Rules;
        return $"on, rules {Preset}, {r.Cadence} rent, payback {r.PaybackWeeks} weeks, economy {r.Adaptation}, auto-pay {Onoff(r.AutoPay)}, "
            + $"{r.ExtensionsPerMiss} extensions, collectors {Onoff(r.Collectors)}, share spares {Onoff(r.InstallmentSparesBeating)}, "
            + $"may kill {Onoff(r.CollectorsMayKill)}, escalation {r.Escalation} after {r.EscalateAfterVisits}, holiday {Onoff(r.RentHolidayAfterRaid)}, "
            + $"rent-to-own {r.EquityShare:P0}, loans {Onoff(r.Loans)}, garnish {r.GarnishShare:P0}, ledger key {(LedgerKey is { } k ? "Ctrl+" + k : "off")}";
    }

    static string Onoff(bool b) => b ? "on" : "off";
}
