using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Game.Ui;
using RentAndRuin.Core;
using RentAndRuin.Game;

namespace RentAndRuin.Ui;

/// <summary>
/// The rent ledger (an overlay window) and the line just above the money panel. Window thread: reads only <see cref="RentSystem.Published"/> and
/// changes things only by queuing commands (they apply at the next tick, and wait while the game is paused). Immediate mode: the tree is rebuilt
/// every frame; styles are registered once per screen-scale bucket.
/// </summary>
internal sealed class LedgerWindow : IUiExtension
{
    internal static volatile bool Open;

    public string Id => "RentAndRuin";

    public void Register(UiRegistration r) => new View(r).Register();

    internal static IEnumerable<UiBuildingAction> BuildingActions(string building, Options options, Snapshot? snapshot)
    {
        if (!options.Enabled || !options.BuildingPanel || snapshot is not { Selected: { } quote } || quote.Key != building)
            yield break;

        if (quote.LeaseId is { } id && snapshot.Leases.FirstOrDefault(lease => lease.Id == id) is { } lease)
            yield return OpenLedger($"Rented · c.{Messages.Number(lease.Rent)} a {lease.Period}", "Open your lease in the rent ledger.");
        else if (quote.Why is null)
            yield return OpenLedger($"To rent · c.{Messages.Number(quote.Rent)} a {quote.Period}",
                $"Deposit {Messages.Cats(quote.Deposit)}. Open the rent ledger to review and confirm.");
        if (quote.InnBeds > 0)
            yield return OpenLedger($"Book beds · c.{Messages.Number(quote.InnWeek)} a week", "Open the rent ledger to book beds.");
    }

    static UiBuildingAction OpenLedger(string caption, string tooltip) => new(caption, tooltip, () => Open = true);

    sealed class View(UiRegistration r)
    {
        static readonly Vector4 WindowBg = new(0.075f, 0.066f, 0.058f, 0.96f), ButtonBg = new(0.27f, 0.19f, 0.12f, 1),
            ButtonHover = new(0.42f, 0.29f, 0.17f, 1), Off = new(0.16f, 0.14f, 0.12f, 1), LineBg = new(0.075f, 0.066f, 0.058f, 0.85f);
        static readonly Vector4 Ink = new(0.86f, 0.82f, 0.72f, 1), Muted = new(0.62f, 0.58f, 0.5f, 1), Gold = new(0.85f, 0.70f, 0.35f, 1),
            Bad = new(0.86f, 0.38f, 0.28f, 1), Good = new(0.66f, 0.72f, 0.45f, 1);

        readonly Dictionary<string, string> _styles = new(StringComparer.Ordinal);
        string? _toggle, _rent, _pay, _extend, _moveOut, _payDebt, _loan, _buyBack, _book;
        int _ids;

        public void Register()
        {
            _toggle = r.RegisterAction("toggle", _ => Open = !Open);
            r.AddBuildingActions(context => BuildingActions(context.Building.Instance, Options.Current, RentSystem.Current?.Published));
            _rent = r.RegisterAction("rent", a => Send(new RentHouse(a.Argument, "") { Tick = 0 }));
            _pay = r.RegisterAction("pay", a => Send(Split(a.Argument) is { } t ? new PayLease(t.Id, t.Amount) { Tick = 0 } : null));
            _extend = r.RegisterAction("extend", a => Send(new ExtendLease(a.Argument) { Tick = 0 }));
            _moveOut = r.RegisterAction("moveout", a => Send(new MoveOutLease(a.Argument) { Tick = 0 }));
            _payDebt = r.RegisterAction("paydebt", a => Send(Split(a.Argument) is { } t ? new PayDebt(t.Id, t.Amount) { Tick = 0 } : null));
            _loan = r.RegisterAction("loan", a => Send(long.TryParse(a.Argument, out long n) ? new TakeLoan(n) { Tick = 0 } : null));
            _buyBack = r.RegisterAction("buyback", a => Send(new BuyBack(a.Argument) { Tick = 0 }));
            _book = r.RegisterAction("book", a => Send(new BookLodging(a.Argument) { Tick = 0 }));
            r.Contribute(UiSlots.Overlay, Build);
        }

        static (string Id, long Amount)? Split(string arg)
        {
            int bar = arg.LastIndexOf('|');
            return bar > 0 && long.TryParse(arg[(bar + 1)..], out long n) ? (arg[..bar], n) : null;
        }

        static void Send(RentCommand? cmd)
        {
            if (cmd is null || RentMod.Context is not { } c) return;
            c.Enqueue(cmd with { Tick = c.Tick + 1 });
        }

        string Style(string role, float s)
        {
            string name = $"{role}-{(int)MathF.Round(s * 20)}";
            if (_styles.TryGetValue(name, out var key)) return key;
            var pad = new UiInsets(8 * s, 0, 6 * s, 0);
            UiStyle style = role switch
            {
                "window" => new() { Skin = ModWindowStyling.MeitouWindowTheme.Plate, Background = WindowBg },
                "line" => new() { Skin = ModWindowStyling.MeitouWindowTheme.Button, Background = LineBg, Hover = ButtonBg, Active = LineBg, Text = Ink, TextScale = 0.8f * s, TextAlign = "Center VCenter" },
                "linebad" => new() { Skin = ModWindowStyling.MeitouWindowTheme.Warning, Background = LineBg, Hover = ButtonBg, Active = LineBg, Text = Bad, TextScale = 0.8f * s, TextAlign = "Center VCenter" },
                "text" => new() { Text = Ink, TextScale = 0.85f * s, TextPadding = pad },
                "muted" => new() { Text = Muted, TextScale = 0.8f * s, TextPadding = pad },
                "bad" => new() { Text = Bad, TextScale = 0.85f * s, TextPadding = pad },
                "good" => new() { Text = Good, TextScale = 0.85f * s, TextPadding = pad },
                "title" => new() { Skin = ModWindowStyling.MeitouWindowTheme.PaperTitle, Text = Gold, TextScale = 1.1f * s, TextPadding = pad },
                "head" => new() { Text = Gold, TextScale = 0.9f * s, TextPadding = pad },
                "off" => new() { Skin = ModWindowStyling.MeitouWindowTheme.Disabled, Background = Off, Text = Muted, TextScale = 0.8f * s, TextAlign = "Center VCenter" },
                _ => new() { Skin = ModWindowStyling.MeitouWindowTheme.Button, Background = ButtonBg, Hover = ButtonHover, Active = ButtonBg, Text = Ink, TextScale = 0.8f * s, TextAlign = "Center VCenter" },
            };
            return _styles[name] = r.RegisterStyle(name, style);
        }

        UiNode Node(float x, float y, float w, float h, string style, UiNodeKind kind = UiNodeKind.Panel, string text = "", string? action = null,
            string arg = "", bool pick = false) =>
            new(r.Key($"n{_ids++}"), kind)
            {
                Placement = new UiPlacement(Math.Max(0, w), Math.Max(0, h), x, y), Style = style, Text = text, Action = action ?? "", Argument = arg,
                Pickable = pick || kind == UiNodeKind.Button,
            };

        UiNode Button(float x, float y, float w, float h, float s, string text, string? action, string arg, bool enabled = true) =>
            enabled ? Node(x, y, w, h, Style("button", s), UiNodeKind.Button, text, action, arg) : Node(x, y, w, h, Style("off", s), UiNodeKind.Label, text);

        UiNode Build(UiFrameContext ctx)
        {
            _ids = 0;
            var screen = ctx.Viewport;
            float s = Math.Clamp(screen.Height / 1080f, 0.75f, 2.5f);
            var root = new UiNode(r.Key("root")) { Pickable = false };
            var snap = RentSystem.Current?.Published ?? Snapshot.Empty;
            var o = Options.Current;

            // The line just above the money panel (Kenshi_MainPanel.layout's TimeMoneyPanel: 0.857 0.693 of the screen, 0.102 wide). Click: the ledger.
            if (o.MoneyLine && o.Enabled && snap.MoneyLine.Length > 0)
                root.Children.Add(Node(screen.Width * 0.8568f, screen.Height * 0.6926f - 24 * s, screen.Width * 0.1016f, 22 * s,
                    Style(snap.MoneyLineBad ? "linebad" : "line", s), UiNodeKind.Button, snap.MoneyLine, _toggle));
            if (!Open) return root;

            float ww = 860 * s, wh = 600 * s, x0 = (screen.Width - ww) / 2, y0 = (screen.Height - wh) / 2;
            var win = Node(x0, y0, ww, wh, Style("window", s), pick: true);
            root.Children.Add(win);
            win.Children.Add(Node(0, 0, ww - 340 * s, 36 * s, Style("title", s), UiNodeKind.Label, "RENT LEDGER"));
            win.Children.Add(Node(ww - 38 * s, 4 * s, 30 * s, 28 * s, Style("button", s), UiNodeKind.Button, "X", _toggle));
            win.Children.Add(Node(ww - 330 * s, 6 * s, 280 * s, 26 * s, Style("muted", s), UiNodeKind.Label,
                $"Your money: {Messages.Cats(snap.Purse)}{(snap.Enabled ? "" : "   (the mod is OFF)")}"));
            float y = 44 * s, row = 26 * s, lx = 10 * s, lw = ww - 20 * s;

            // ---- the selected building
            win.Children.Add(Node(lx, y, lw, row, Style("head", s), UiNodeKind.Label, "SELECTED BUILDING"));
            y += row;
            if (snap.Selected is not { } q)
            {
                win.Children.Add(Node(lx, y, lw, row, Style("muted", s), UiNodeKind.Label, "Select a town house to see its rent."));
                y += row;
            }
            else
            {
                string name = q.House.Length > 0 ? $"{q.House}{(q.Town.Length > 0 ? " in " + q.Town : "")}" : "This building";
                if (q.Why is null)
                {
                    win.Children.Add(Node(lx, y, lw - 200 * s, row, Style("text", s), UiNodeKind.Label,
                        $"{name}: to rent {Messages.Cats(q.Rent)} a {q.Period} (deposit {Messages.Cats(q.Deposit)}); for sale {Messages.Cats(q.SalePrice)}"));
                    win.Children.Add(Button(lw - 190 * s, y, 190 * s, row - 2 * s, s, $"RENT IT ({Messages.Number(q.ToSign)})", _rent, q.Key,
                        snap.Purse >= q.ToSign));
                }
                else
                {
                    win.Children.Add(Node(lx, y, lw, row, Style("muted", s), UiNodeKind.Label, $"{name}: {q.Why}."));
                }

                y += row;
                if (q.InnBeds > 0)
                {
                    win.Children.Add(Node(lx, y, lw - 200 * s, row, Style("text", s), UiNodeKind.Label,
                        $"Inn: a bed for a week costs {Messages.Cats(q.InnWeek)} ({q.InnBeds} beds); one bed for each of the squad."));
                    win.Children.Add(Button(lw - 190 * s, y, 190 * s, row - 2 * s, s, "BOOK A WEEK", _book, q.Key));
                    y += row;
                }
            }

            // ---- leases
            y += 6 * s;
            win.Children.Add(Node(lx, y, lw, row, Style("head", s), UiNodeKind.Label, "LEASES"));
            y += row;
            var leases = snap.Leases.Where(l => l.State is not (LeaseState.Ended or LeaseState.Void) || l.Leaving).TakeLast(6).ToList();
            if (leases.Count == 0) win.Children.Add(Node(lx, (y += row) - row, lw, row, Style("muted", s), UiNodeKind.Label, "None."));
            foreach (var l in leases)
            {
                bool behind = l.State is LeaseState.Overdue or LeaseState.Late or LeaseState.Extended or LeaseState.Notice;
                // Two lines: the house and its rent beside the buttons, its state under it (one line cut the state off: "LATE: 715 cats. Decide...").
                string style = behind ? "bad" : l.State == LeaseState.Owned ? "good" : "text";
                win.Children.Add(Node(lx, y, lw - 420 * s, row, Style(style, s), UiNodeKind.Label, $"{l.House}, {l.Town}: {Messages.Number(l.Rent)} a {l.Period}."));
                win.Children.Add(Node(lx + 16 * s, y + row, lw - 26 * s, row, Style(behind ? "bad" : "muted", s), UiNodeKind.Label, StateText(l)));
                if (l.State is LeaseState.Current or LeaseState.Overdue or LeaseState.Late or LeaseState.Extended or LeaseState.Notice)
                {
                    float bx = lw - 410 * s;
                    win.Children.Add(Button(bx, y, 130 * s, row - 2 * s, s, l.Arrears > 0 ? $"PAY {Messages.Number(l.Arrears)}" : "PAID UP", _pay,
                        $"{l.Id}|{l.Arrears}", l.Arrears > 0 && snap.Purse > 0));
                    win.Children.Add(Button(bx + 136 * s, y, 130 * s, row - 2 * s, s, $"MORE TIME ({l.ExtensionsLeft})", _extend, l.Id,
                        l.State is LeaseState.Overdue or LeaseState.Late && l.ExtensionsLeft > 0));
                    win.Children.Add(Button(bx + 272 * s, y, 130 * s, row - 2 * s, s, "MOVE OUT", _moveOut, l.Id));
                }

                y += 2 * row;
            }

            // ---- debts
            y += 6 * s;
            win.Children.Add(Node(lx, y, lw, row, Style("head", s), UiNodeKind.Label, "DEBTS"));
            y += row;
            if (snap.Debts.Count == 0) win.Children.Add(Node(lx, (y += row) - row, lw, row, Style("muted", s), UiNodeKind.Label, "None."));
            foreach (var d in snap.Debts.Take(4))
            {
                string when = d.Escalated ? "the law holds it now (a bounty)" : d.VisitIn > 0 ? $"collectors in {Messages.Span(d.VisitIn)}" : "collectors due now";
                string ahead = d.PaidAhead >= d.Share && !d.Escalated ? " (this week's share paid)" : "";
                win.Children.Add(Node(lx, y, lw - 280 * s, row, Style("bad", s), UiNodeKind.Label,
                    $"{d.Creditor}{(d.Kind == DebtKind.Loan ? " loan" : "")}: {Messages.Cats(d.Balance)}, {when}{ahead}"));
                win.Children.Add(Button(lw - 270 * s, y, 130 * s, row - 2 * s, s, $"SHARE {Messages.Number(d.Share)}", _payDebt, $"{d.Id}|{d.Share}",
                    snap.Purse >= d.Share && !d.Escalated));
                win.Children.Add(Button(lw - 134 * s, y, 130 * s, row - 2 * s, s, $"ALL {Messages.Number(d.Balance)}", _payDebt, $"{d.Id}|{d.Balance}",
                    snap.Purse >= d.Balance && !d.Escalated));
                y += row;
            }

            // ---- the impound
            y += 6 * s;
            win.Children.Add(Node(lx, y, lw, row, Style("head", s), UiNodeKind.Label, "IMPOUND"));
            y += row;
            if (snap.Lots.Count == 0) win.Children.Add(Node(lx, (y += row) - row, lw, row, Style("muted", s), UiNodeKind.Label, "Nothing held."));
            foreach (var lot in snap.Lots.Take(3))
            {
                string left = lot.Free ? "kept for you" : $"sold in {Messages.Span(lot.ExpiresIn)}";
                win.Children.Add(Node(lx, y, lw - 220 * s, row, Style("text", s), UiNodeKind.Label,
                    $"{lot.Town}: {lot.Stacks} of your things, {left}{(lot.InTown ? "" : " (go to the town)")}"));
                win.Children.Add(Button(lw - 210 * s, y, 206 * s, row - 2 * s, s, lot.Fee > 0 ? $"GET THEM ({Messages.Number(lot.Fee)})" : "GET THEM",
                    _buyBack, lot.Id, lot.InTown && snap.Purse >= lot.Fee));
                y += row;
            }

            // ---- loans
            if (snap.LoanOffer > 0)
            {
                y += 6 * s;
                win.Children.Add(Node(lx, y, lw - 280 * s, row, Style("muted", s), UiNodeKind.Label,
                    $"The Traders Guild lends up to {Messages.Cats(snap.LoanOffer)} (10% fee, 5% a week)."));
                long small = Math.Min(1_000, snap.LoanOffer);
                if (small < snap.LoanOffer) // one button when the offer is 1,000 or less (0.1.0 showed two identical ones)
                    win.Children.Add(Button(lw - 270 * s, y, 130 * s, row - 2 * s, s, $"BORROW {Messages.Number(small)}", _loan, $"{small}"));
                win.Children.Add(Button(lw - 134 * s, y, 130 * s, row - 2 * s, s, $"BORROW {Messages.Number(snap.LoanOffer)}", _loan, $"{snap.LoanOffer}"));
            }

            return root;
        }

        static string StateText(LeaseRow l) => l.State switch
        {
            LeaseState.Current => l.Leaving ? "Moving out." : $"Next rent in {Messages.Span(l.DueIn)}.",
            LeaseState.Overdue => $"OVERDUE: {Messages.Cats(l.Arrears)}, late fee in {Messages.Span(l.StateLeft)}.",
            LeaseState.Late => $"LATE: {Messages.Cats(l.Arrears)}. Decide within {Messages.Span(l.StateLeft)}.",
            LeaseState.Extended => $"More time: {Messages.Cats(l.Arrears)} due in {Messages.Span(l.StateLeft)}.",
            LeaseState.Notice => $"EVICTION in {Messages.Span(l.StateLeft)} unless you pay {Messages.Cats(l.Arrears)}.",
            LeaseState.Evicted => l.Leaving ? "Evicted: your people are leaving." : "Evicted.",
            LeaseState.Owned => "Paid off: the house is yours.",
            LeaseState.Ended => "Moving out.",
            _ => "",
        };
    }
}
