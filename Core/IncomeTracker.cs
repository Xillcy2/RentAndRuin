namespace RentAndRuin.Core;

/// <summary>
/// Gross money coming in per game week (report 5.2 signal 3). Sampled once a game hour from the purse; money the mod itself took in that hour
/// (rent, debt, collectors) is added back, so paying rent never looks like earning less. Spending is not subtracted.
/// </summary>
/// <remarks>
/// A week with no income counts as 0 (a week the tracker watched, from the first sample's week on): otherwise one good week would keep lowering
/// the rent for as long as nothing else was earned. The plan left this open (Task 1.3 note); recorded in PROGRESS.
/// </remarks>
public sealed class IncomeTracker
{
    public const int WeeksKept = 4, WeeksInMedian = 3;
    const double WeekHours = 168;

    long? _lastPurse;
    long _firstWeek = long.MinValue;
    long _currentWeek;
    readonly SortedDictionary<long, long> _weeks = new();   // week index -> gross inflow (only weeks that had some)

    public IReadOnlyDictionary<long, long> Weeks => _weeks;
    public long? LastPurse => _lastPurse;

    public void Sample(double hour, long purse, long paidByMod)
    {
        long week = (long)Math.Floor(hour / WeekHours);
        if (_firstWeek == long.MinValue) _firstWeek = week;
        if (_lastPurse is { } last)
        {
            long gain = purse - last + paidByMod;
            if (gain > 0)
            {
                _weeks[week] = _weeks.GetValueOrDefault(week) + gain;
                while (_weeks.Count > WeeksKept) _weeks.Remove(_weeks.Keys.First());
            }
        }

        _lastPurse = purse;
        _currentWeek = week;
    }

    /// <summary>Median of the last three whole weeks before the current one (weeks without income count 0); null before one whole week was seen.</summary>
    public double? WeeklyMedian()
    {
        if (_firstWeek == long.MinValue) return null;
        long from = Math.Max(_firstWeek, _currentWeek - WeeksInMedian);
        if (from >= _currentWeek) return null;
        var whole = new List<double>();
        for (long w = from; w < _currentWeek; w++) whole.Add(_weeks.GetValueOrDefault(w));
        return EconomyIndex.Median(whole);
    }

    /// <summary>For the save codec.</summary>
    internal void Restore(long? lastPurse, long firstWeek, long currentWeek, IEnumerable<KeyValuePair<long, long>> weeks)
    {
        _lastPurse = lastPurse;
        _firstWeek = firstWeek;
        _currentWeek = currentWeek;
        _weeks.Clear();
        foreach (var (k, v) in weeks) _weeks[k] = v;
    }

    internal long FirstWeek => _firstWeek;
    internal long CurrentWeek => _currentWeek;
}
