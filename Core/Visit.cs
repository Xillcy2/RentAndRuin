namespace RentAndRuin.Core;

/// <summary>The tenant's answers to the collectors (report 9.2 step 3).</summary>
public enum TalkChoice { PayAll, PayInstallment, AllIHave, Refuse }

public sealed record TalkResult(long Paid, bool Beating);

/// <summary>From the first collector's arrival (Start) until GuardHoursAfterVisit after the visit ended (End; null while it runs).</summary>
public sealed record GuardWindow(double Start, double? End)
{
    /// <summary>The people it protects (CharacterId texts, comma separated: a string keeps the record's value equality).</summary>
    public string Targets { get; init; } = "";

    public bool Protects(double now, RentRules r) =>
        !r.CollectorsMayKill && now >= Start && (End is not { } end || now <= end + r.GuardHoursAfterVisit);
}

/// <summary>The talk's rules: which answers the tenant may give, and what each costs (report 9.2 step 3, 8 "Payment plan").</summary>
public static class Visit
{
    public static IReadOnlyList<TalkChoice> Choices(Debt d, long purse, RentRules r)
    {
        var c = new List<TalkChoice>();
        long inst = DebtBook.Installment(d, r);
        if (purse >= d.Balance) c.Add(TalkChoice.PayAll);
        if (purse >= inst && inst < d.Balance) c.Add(TalkChoice.PayInstallment);
        c.Add(TalkChoice.AllIHave);
        c.Add(TalkChoice.Refuse);
        return c;
    }

    public static TalkResult Talk(Debt d, long purse, TalkChoice choice, RentRules r)
    {
        long inst = DebtBook.Installment(d, r);
        long all = Math.Min(Math.Max(0, purse), d.Balance);
        return choice switch
        {
            TalkChoice.PayAll when purse >= d.Balance => new(d.Balance, false),
            TalkChoice.PayInstallment when purse >= inst => new(inst, !r.InstallmentSparesBeating),
            TalkChoice.AllIHave => new(all, all < d.Balance && !(r.InstallmentSparesBeating && purse >= inst)),
            _ => new(0, true),
        };
    }
}

public sealed record CrewPlan(int Size, int Tier);

/// <summary>How big and how tough a crew to send (report 9.1: should usually win; one tier up after a lost visit).</summary>
public static class CrewPlanner
{
    public const int MinSize = 2, MaxSize = 12;

    /// <summary><paramref name="sideSkills"/>: each player character within 100 m of the tenant, the mean of its combat stats (0-100).</summary>
    public static CrewPlan Plan(IReadOnlyList<double> sideSkills, int debtTier)
    {
        int size = Math.Clamp((int)Math.Ceiling(sideSkills.Count * 1.2), MinSize, MaxSize);
        double avg = sideSkills.Count == 0 ? 0 : sideSkills.Average();
        int skillTier = avg < 25 ? 0 : avg < 45 ? 1 : avg < 65 ? 2 : 3;
        return new CrewPlan(size, Math.Clamp(Math.Max(skillTier, debtTier), 0, 3));
    }
}

public sealed record Good(string Key, long Value);

public sealed record Collected(long Money, IReadOnlyList<Good> Goods, long Credited);

/// <summary>What the collectors take from a downed tenant: money first, then goods (report 8, 9.2 step 6).</summary>
public static class Collection
{
    /// <summary>
    /// Money first, then goods from the most valuable down, taken while the debt is not yet covered. The last good taken may be worth more than
    /// what was still owed; only the amount owed is credited (the collectors are not careful).
    /// </summary>
    public static Collected Take(long owed, long purse, IReadOnlyList<Good> goods)
    {
        long money = Math.Min(Math.Max(0, purse), Math.Max(0, owed));
        long left = owed - money;
        var taken = new List<Good>();
        long value = 0;
        foreach (var g in goods.OrderByDescending(g => g.Value).ThenBy(g => g.Key, StringComparer.Ordinal))
        {
            if (value >= left) break;
            if (g.Value <= 0) continue;
            taken.Add(g);
            value += g.Value;
        }

        return new Collected(money, taken, money + Math.Min(value, Math.Max(0, left)));
    }
}
