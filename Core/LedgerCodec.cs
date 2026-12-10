using System.Text;

namespace RentAndRuin.Core;

/// <summary>
/// The save format (versioned binary). Write and Read sit side by side, field by field, so a new field is added to both in one place. A newer
/// format is refused (NotSupportedException); the glue catches every exception and starts fresh with a log line.
/// </summary>
public static class LedgerCodec
{
    public const byte Format = 1;

    public static byte[] Write(LedgerState s)
    {
        var m = new MemoryStream();
        using (var w = new BinaryWriter(m, Encoding.UTF8, leaveOpen: true))
        {
            w.Write(Format);
            w.Write(s.NextId);
            w.Write(s.PaidByModThisHour);
            w.Write(s.LastHour);

            w.Write(s.Leases.Count);
            foreach (var l in s.Leases.Values.OrderBy(l => l.Id, StringComparer.Ordinal)) WriteLease(w, l);

            w.Write(s.Debts.Count);
            foreach (var d in s.Debts.Values.OrderBy(d => d.Id, StringComparer.Ordinal)) WriteDebt(w, d);

            w.Write(s.Impound.Count);
            foreach (var lot in s.Impound.Values.OrderBy(l => l.Id, StringComparer.Ordinal)) WriteLot(w, lot);

            w.Write(s.Records.Count);
            foreach (var (faction, r) in s.Records.OrderBy(r => r.Key, StringComparer.Ordinal))
            {
                w.Write(faction);
                w.Write(r.OnTimeStreak);
                w.Write(r.Defaults);
                w.Write(r.Blacklisted);
                w.Write(r.LeasesEnded);
            }

            w.Write(s.Bookings.Count);
            foreach (var b in s.Bookings)
            {
                w.Write(b.Building);
                w.Write(b.InnName);
                w.Write(b.Beds);
                w.Write(b.Paid);
                w.Write(b.Until);
            }

            w.Write(s.PendingReturns.Count);
            foreach (var (lease, since) in s.PendingReturns.OrderBy(p => p.Key, StringComparer.Ordinal))
            {
                w.Write(lease);
                w.Write(since);
            }

            w.Write(s.Guards.Count);
            foreach (var g in s.Guards)
            {
                w.Write(g.Start);
                w.Write(g.End.HasValue);
                w.Write(g.End ?? 0);
                w.Write(g.Targets);
            }

            w.Write(s.Visit is not null);
            if (s.Visit is { } v) WriteVisit(w, v);

            var inc = s.Income;
            w.Write(inc.LastPurse.HasValue);
            w.Write(inc.LastPurse ?? 0);
            w.Write(inc.FirstWeek);
            w.Write(inc.CurrentWeek);
            w.Write(inc.Weeks.Count);
            foreach (var (k, val) in inc.Weeks)
            {
                w.Write(k);
                w.Write(val);
            }
        }

        return m.ToArray();
    }

    public static LedgerState Read(byte[] bytes)
    {
        using var r = new BinaryReader(new MemoryStream(bytes), Encoding.UTF8);
        byte format = r.ReadByte();
        if (format > Format) throw new NotSupportedException($"save data format {format} is newer than this build ({Format})");
        if (format < 1) throw new InvalidDataException($"save data format {format} is not one of this mod's");

        var s = new LedgerState { NextId = r.ReadInt64(), PaidByModThisHour = r.ReadInt64(), LastHour = r.ReadInt64() };

        for (int i = Count(r); i > 0; i--)
        {
            var l = ReadLease(r);
            s.Leases[l.Id] = l;
        }

        for (int i = Count(r); i > 0; i--)
        {
            var d = ReadDebt(r);
            s.Debts[d.Id] = d;
        }

        for (int i = Count(r); i > 0; i--)
        {
            var lot = ReadLot(r);
            s.Impound[lot.Id] = lot;
        }

        for (int i = Count(r); i > 0; i--)
        {
            string faction = r.ReadString();
            s.Records[faction] = new TenantRecord
            {
                OnTimeStreak = r.ReadInt32(), Defaults = r.ReadInt32(), Blacklisted = r.ReadBoolean(), LeasesEnded = r.ReadInt32(),
            };
        }

        for (int i = Count(r); i > 0; i--)
            s.Bookings.Add(new Booking(r.ReadString(), r.ReadString(), r.ReadInt32(), r.ReadInt64(), r.ReadDouble()));

        for (int i = Count(r); i > 0; i--) s.PendingReturns[r.ReadString()] = r.ReadDouble();

        for (int i = Count(r); i > 0; i--)
        {
            double start = r.ReadDouble();
            bool hasEnd = r.ReadBoolean();
            double end = r.ReadDouble();
            s.Guards.Add(new GuardWindow(start, hasEnd ? end : null) { Targets = r.ReadString() });
        }

        if (r.ReadBoolean()) s.Visit = ReadVisit(r);

        bool hasPurse = r.ReadBoolean();
        long purse = r.ReadInt64();
        long first = r.ReadInt64();
        long current = r.ReadInt64();
        var weeks = new List<KeyValuePair<long, long>>();
        for (int i = Count(r); i > 0; i--) weeks.Add(new(r.ReadInt64(), r.ReadInt64()));
        s.Income.Restore(hasPurse ? purse : null, first, current, weeks);
        return s;
    }

    static int Count(BinaryReader r)
    {
        int n = r.ReadInt32();
        if (n < 0 || n > 1_000_000) throw new InvalidDataException($"bad count {n}");
        return n;
    }

    static void WriteLease(BinaryWriter w, Lease l)
    {
        w.Write(l.Id);
        w.Write((byte)l.Kind);
        w.Write(l.Building);
        w.Write(l.Site);
        w.Write(l.Creditor);
        w.Write(l.TownFaction);
        w.Write(l.Tenant);
        w.Write(l.TenantName);
        w.Write(l.HouseName);
        w.Write(l.TownName);
        w.Write(l.Rent);
        w.Write(l.Deposit);
        w.Write(l.PeriodHours);
        w.Write(l.DueAt);
        w.Write(l.SignedAt);
        w.Write(l.HousePrice);
        w.Write((byte)l.State);
        w.Write(l.StateUntil);
        w.Write(l.Arrears);
        w.Write(l.ExtensionsUsed);
        w.Write(l.CleanPeriods);
        w.Write(l.WarnedFor);
        w.Write(l.TotalPaid);
        w.Write(l.Equity);
        w.Write(l.HolidayUntil);
        w.Write(l.PaidOnTimeSinceRecord);
    }

    static Lease ReadLease(BinaryReader r) => new()
    {
        Id = r.ReadString(),
        Kind = (LeaseKind)r.ReadByte(),
        Building = r.ReadString(),
        Site = r.ReadInt32(),
        Creditor = r.ReadString(),
        TownFaction = r.ReadString(),
        Tenant = r.ReadString(),
        TenantName = r.ReadString(),
        HouseName = r.ReadString(),
        TownName = r.ReadString(),
        Rent = r.ReadInt64(),
        Deposit = r.ReadInt64(),
        PeriodHours = r.ReadDouble(),
        DueAt = r.ReadDouble(),
        SignedAt = r.ReadDouble(),
        HousePrice = r.ReadInt64(),
        State = (LeaseState)r.ReadByte(),
        StateUntil = r.ReadDouble(),
        Arrears = r.ReadInt64(),
        ExtensionsUsed = r.ReadInt32(),
        CleanPeriods = r.ReadInt32(),
        WarnedFor = r.ReadDouble(),
        TotalPaid = r.ReadInt64(),
        Equity = r.ReadInt64(),
        HolidayUntil = r.ReadDouble(),
        PaidOnTimeSinceRecord = r.ReadInt32(),
    };

    static void WriteDebt(BinaryWriter w, Debt d)
    {
        w.Write(d.Id);
        w.Write((byte)d.Kind);
        w.Write(d.Creditor);
        w.Write(d.Tenant);
        w.Write(d.TenantName);
        w.Write(d.Lease);
        w.Write(d.Principal);
        w.Write(d.Balance);
        w.Write(d.OpenedAt);
        w.Write(d.NextInterestAt);
        w.Write(d.NextVisitAt);
        w.Write(d.FailedVisits);
        w.Write(d.Tier);
        w.Write(d.Visits);
        w.Write(d.PaidSinceVisit);
        w.Write(d.TotalPaid);
        w.Write(d.Escalated);
        w.Write(d.WrittenOff);
    }

    static Debt ReadDebt(BinaryReader r) => new()
    {
        Id = r.ReadString(),
        Kind = (DebtKind)r.ReadByte(),
        Creditor = r.ReadString(),
        Tenant = r.ReadString(),
        TenantName = r.ReadString(),
        Lease = r.ReadString(),
        Principal = r.ReadInt64(),
        Balance = r.ReadInt64(),
        OpenedAt = r.ReadDouble(),
        NextInterestAt = r.ReadDouble(),
        NextVisitAt = r.ReadDouble(),
        FailedVisits = r.ReadInt32(),
        Tier = r.ReadInt32(),
        Visits = r.ReadInt32(),
        PaidSinceVisit = r.ReadInt64(),
        TotalPaid = r.ReadInt64(),
        Escalated = r.ReadBoolean(),
        WrittenOff = r.ReadBoolean(),
    };

    static void WriteLot(BinaryWriter w, ImpoundLot lot)
    {
        w.Write(lot.Id);
        w.Write(lot.Lease);
        w.Write(lot.Creditor);
        w.Write(lot.Town);
        w.Write(lot.TownName);
        w.Write(lot.OpenedAt);
        w.Write(lot.ExpiresAt);
        w.Write(lot.Closed);
        w.Write(lot.Free);
        w.Write(lot.Items.Count);
        foreach (var i in lot.Items)
        {
            w.Write(i.RecordId);
            w.Write(i.Name);
            w.Write(i.Quantity);
            w.Write(i.Quality);
            w.Write(i.Value);
        }
    }

    static ImpoundLot ReadLot(BinaryReader r)
    {
        string id = r.ReadString(), lease = r.ReadString(), creditor = r.ReadString();
        int town = r.ReadInt32();
        string townName = r.ReadString();
        double opened = r.ReadDouble(), expires = r.ReadDouble();
        bool closed = r.ReadBoolean(), free = r.ReadBoolean();
        var items = new List<ImpoundedItem>();
        for (int i = Count(r); i > 0; i--)
        {
            string rec = r.ReadString(), name = r.ReadString();
            items.Add(new ImpoundedItem(rec, r.ReadInt32(), r.ReadSingle(), r.ReadInt64()) { Name = name });
        }

        return new ImpoundLot
        {
            Id = id, Lease = lease, Creditor = creditor, Town = town, TownName = townName, OpenedAt = opened, ExpiresAt = expires, Closed = closed,
            Free = free, Items = items,
        };
    }

    static void WriteVisit(BinaryWriter w, VisitRecord v)
    {
        w.Write(v.Debt);
        w.Write(v.Platoon);
        w.Write((byte)v.Stage);
        w.Write(v.StartedAt);
        w.Write(v.StageAt);
        w.Write(v.Tier);
        w.Write(v.Size);
        w.Write(v.Targets.Count);
        foreach (string t in v.Targets) w.Write(t);
        w.Write(v.Collected);
        w.Write(v.Outcome.HasValue);
        w.Write((byte)(v.Outcome ?? VisitOutcome.Paid));
        w.Write(v.FromX);
        w.Write(v.FromZ);
    }

    static VisitRecord ReadVisit(BinaryReader r)
    {
        string debt = r.ReadString();
        long platoon = r.ReadInt64();
        var stage = (VisitStage)r.ReadByte();
        double started = r.ReadDouble(), stageAt = r.ReadDouble();
        int tier = r.ReadInt32(), size = r.ReadInt32();
        var targets = new List<string>();
        for (int i = Count(r); i > 0; i--) targets.Add(r.ReadString());
        long collected = r.ReadInt64();
        bool hasOutcome = r.ReadBoolean();
        var outcome = (VisitOutcome)r.ReadByte();
        return new VisitRecord
        {
            Debt = debt, Platoon = platoon, Stage = stage, StartedAt = started, StageAt = stageAt, Tier = tier, Size = size, Targets = targets,
            Collected = collected, Outcome = hasOutcome ? outcome : null, FromX = r.ReadSingle(), FromZ = r.ReadSingle(),
        };
    }
}
