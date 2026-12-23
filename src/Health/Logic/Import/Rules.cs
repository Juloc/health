using System.Globalization;
using Health.Entries;
using Npgsql;

namespace Health.Import;

/// <summary>
/// What a file would bring, with every rule about values, sums and overlaps in one place (and none in SQL):
/// one value for the same kind, minute and number, whatever the source; blood pressure is the pair with the same source, start and end; steps count one device per stretch of time (watch before phone before other apps), then
/// one total a day; water is summed a day; sleep is one value on the day of waking, segments less than three hours apart belonging together. The day the export was made is not complete, so its steps and water are left for a
/// later file.
/// </summary>
internal static class Rules
{
    public static readonly TimeSpan NightGap = TimeSpan.FromHours(3);

    public static DateOnly Day(DateTimeOffset at, TimeZoneInfo zone) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(at, zone).DateTime);

    public static async Task<List<Item>> CollectAsync(NpgsqlConnection connection, Guid person, TimeZoneInfo zone, DateTimeOffset? exported, CancellationToken ct)
    {
        var open = exported is { } made ? Day(made, zone) : (DateOnly?)null;
        var items = new List<Item>();
        await SinglesAsync(connection, person, Kinds.Weight, items, ct);
        await SinglesAsync(connection, person, Kinds.Pulse, items, ct);
        await PressureAsync(connection, person, items, ct);
        await WorkoutsAsync(connection, person, items, ct);
        await WaterAsync(connection, person, open, items, ct);
        await StepsAsync(connection, person, open, items, ct);
        await SleepAsync(connection, person, zone, items, ct);
        return items;
    }

    private static long Minute(DateTimeOffset at) => at.UtcTicks / TimeSpan.TicksPerMinute;

    private static string Key(Guid person, string kind, Staging.Raw r) =>
        Item.Identity(person, kind, r.Source, r.At.UtcTicks.ToString(CultureInfo.InvariantCulture), r.Until.UtcTicks.ToString(CultureInfo.InvariantCulture));

    private static async Task SinglesAsync(NpgsqlConnection connection, Guid person, string kind, List<Item> items, CancellationToken ct)
    {
        var seen = new HashSet<(long, decimal)>();
        await foreach (var r in Staging.ReadAsync(connection, kind, byTime: false, ct))
            if (seen.Add((Minute(r.At), r.Value))) items.Add(new Item(kind, null, r.At, r.Day, r.Value, null, null, r.Source, Key(person, kind, r)));
    }

    // the two halves stand inside a Correlation and again at the top level; both ways they are the same records
    private static async Task PressureAsync(NpgsqlConnection connection, Guid person, List<Item> items, CancellationToken ct)
    {
        var lower = new Dictionary<(string?, DateTimeOffset, DateTimeOffset), decimal>();
        await foreach (var r in Staging.ReadAsync(connection, "dia", byTime: false, ct)) lower[(r.Source, r.At, r.Until)] = r.Value;
        var seen = new HashSet<(long, decimal, decimal)>();
        await foreach (var r in Staging.ReadAsync(connection, "sys", byTime: false, ct))
            if (lower.TryGetValue((r.Source, r.At, r.Until), out var low) && seen.Add((Minute(r.At), r.Value, low)))
                items.Add(new Item(Kinds.BloodPressure, null, r.At, r.Day, r.Value, low, null, r.Source, Key(person, Kinds.BloodPressure, r)));
    }

    private static async Task WorkoutsAsync(NpgsqlConnection connection, Guid person, List<Item> items, CancellationToken ct)
    {
        var seen = new HashSet<(string?, long)>();
        await foreach (var r in Staging.ReadAsync(connection, Item.Workout, byTime: false, ct))
            if (seen.Add((r.Type, Minute(r.At))))
                items.Add(new Item(Item.Workout, r.Type, r.At, r.Day, r.Value, null, (int?)r.Value2, r.Source, Key(person, Item.Workout, r)));
    }

    private static Item Total(Guid person, string kind, DateOnly day, DateTimeOffset at, decimal value, string? source)
    {
        var text = day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        return new Item(kind, null, at, day, value, null, null, source, Item.Identity(person, kind, null, text, text));
    }

    private static async Task WaterAsync(NpgsqlConnection connection, Guid person, DateOnly? open, List<Item> items, CancellationToken ct)
    {
        var kind = Kinds.Find(Kinds.Water)!;
        var days = new Dictionary<DateOnly, (decimal Value, DateTimeOffset At, string? Source)>();
        var seen = new HashSet<(long, decimal)>();
        await foreach (var r in Staging.ReadAsync(connection, Kinds.Water, byTime: false, ct))
        {
            if (!seen.Add((Minute(r.At), r.Value)) || (open is { } o && r.Day >= o)) continue;
            days[r.Day] = days.TryGetValue(r.Day, out var sum) ? (sum.Value + r.Value, sum.At > r.At ? sum.At : r.At, sum.Source) : (r.Value, r.At, r.Source);
        }
        foreach (var (day, sum) in days)
            if (Math.Round(sum.Value, kind.Decimals, MidpointRounding.AwayFromZero) is var value && value > 0 && value <= kind.Max)
                items.Add(Total(person, Kinds.Water, day, sum.At, value, sum.Source));
    }

    // ordered by device, the best first: each counts only the share of its records that no better device covers
    private static async Task StepsAsync(NpgsqlConnection connection, Guid person, DateOnly? open, List<Item> items, CancellationToken ct)
    {
        var days = new Dictionary<DateOnly, (decimal Value, DateTimeOffset At, string? Source)>();
        var covered = new Coverage();
        var mine = new List<(long, long)>();
        (int, string?) device = default;
        await foreach (var r in Staging.ReadAsync(connection, Kinds.Steps, byTime: false, ct))
        {
            if ((r.Rank, r.Source) != device) { covered.Add(mine); mine = []; device = (r.Rank, r.Source); }
            mine.Add((r.At.UtcTicks, r.Until.UtcTicks));
            var share = r.Value * covered.Free(r.At.UtcTicks, r.Until.UtcTicks);
            if (share <= 0 || (open is { } o && r.Day >= o)) continue;
            // the source named is the best device that brought a part of the day
            days[r.Day] = days.TryGetValue(r.Day, out var sum) ? (sum.Value + share, sum.At > r.At ? sum.At : r.At, sum.Source) : (share, r.At, r.Source);
        }
        var max = Kinds.Find(Kinds.Steps)!.Max;
        foreach (var (day, sum) in days)
            if (Math.Round(sum.Value, 0, MidpointRounding.AwayFromZero) is var value && value > 0 && value <= max)
                items.Add(Total(person, Kinds.Steps, day, sum.At, value, sum.Source));
    }

    // one night = the segments less than three hours apart; of the devices that saw it only the best counts. A second sleep that ends the same day adds to it.
    private static async Task SleepAsync(NpgsqlConnection connection, Guid person, TimeZoneInfo zone, List<Item> items, CancellationToken ct)
    {
        var days = new Dictionary<DateOnly, (long Ticks, long Longest, DateTimeOffset At, string? Source)>();
        var night = new List<(int Rank, long From, long To, string? Source)>();
        long end = 0;

        void Close()
        {
            if (night.Count == 0) return;
            var best = night.Min(s => s.Rank);
            var seen = night.Where(s => s.Rank == best).ToList();
            var covered = new Coverage();
            covered.Add([.. seen.Select(s => (s.From, s.To))]);
            var wake = new DateTimeOffset(seen.Max(s => s.To), TimeSpan.Zero);
            var day = Day(wake, zone);
            var length = covered.Length;
            days[day] = !days.TryGetValue(day, out var sum) ? (length, length, wake, seen[0].Source)
                : length > sum.Longest ? (sum.Ticks + length, length, wake, seen[0].Source) : (sum.Ticks + length, sum.Longest, sum.At, sum.Source);
            night.Clear();
        }

        await foreach (var r in Staging.ReadAsync(connection, Kinds.Sleep, byTime: true, ct))
        {
            var (from, to) = (r.At.UtcTicks, r.Until.UtcTicks);
            if (night.Count > 0 && from - end >= NightGap.Ticks) Close();
            end = night.Count == 0 ? to : Math.Max(end, to);
            night.Add((r.Rank, from, to, r.Source));
        }
        Close();
        foreach (var (day, sum) in days)
            if (Math.Round((decimal)sum.Ticks / TimeSpan.TicksPerHour, 2, MidpointRounding.AwayFromZero) is var hours && hours is > 0 and <= 24)
                items.Add(Total(person, Kinds.Sleep, day, sum.At, hours, sum.Source));
    }
}
