namespace Health.Import;

/// <summary>Stretches of time without overlaps. Pure.</summary>
internal sealed class Coverage
{
    private List<(long From, long To)> _spans = [];

    public void Add(List<(long From, long To)> more)
    {
        if (more.Count == 0) return;
        var all = new List<(long From, long To)>(_spans.Count + more.Count);
        all.AddRange(_spans);
        all.AddRange(more);
        all.Sort();
        var merged = new List<(long From, long To)>();
        foreach (var span in all)
            if (merged.Count > 0 && span.From <= merged[^1].To) merged[^1] = (merged[^1].From, Math.Max(merged[^1].To, span.To));
            else merged.Add(span);
        _spans = merged;
    }

    /// <summary>The share of the stretch that is not covered yet, 0 to 1; a moment (no length) is 0 when covered, else 1.</summary>
    public decimal Free(long from, long to)
    {
        int low = 0, high = _spans.Count;
        while (low < high)
        {
            var mid = (low + high) / 2;
            if (_spans[mid].To <= from) low = mid + 1; else high = mid;
        }
        if (to <= from) return low < _spans.Count && _spans[low].From <= from ? 0m : 1m;
        long covered = 0;
        for (var i = low; i < _spans.Count && _spans[i].From < to; i++) covered += Math.Min(to, _spans[i].To) - Math.Max(from, _spans[i].From);
        return 1m - (decimal)covered / (to - from);
    }

    public int Count => _spans.Count;

    public long Length => _spans.Sum(s => s.To - s.From);
}
