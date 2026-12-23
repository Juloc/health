using System.Globalization;
using System.Text.Json;
using Health.Entries;
using Health.Import;
using Health.Sources;

namespace Health.GoogleHealth;

/// <summary>One request of a run, with the token of the person behind it (the run gets a fresh one and handles a 401).</summary>
internal interface IGoogleCall
{
    Task<JsonDocument> GetAsync(string path, CancellationToken ct);

    Task<JsonDocument> PostAsync(string path, string json, CancellationToken ct);
}

/// <summary>
/// Reads one kind for some days and makes of the answer what the app keeps. The rules are in one place:
/// <list type="bullet">
/// <item>steps and water: Google's total of each day (<c>dailyRollUp</c>), which counts overlapping devices once;</item>
/// <item>weight: single values, one for the same minute and number;</item>
/// <item>resting pulse: one a day, a watch before a phone before an app;</item>
/// <item>sleep: one night on the day of waking, the time really asleep; of the sources that saw it one counts (the same order, then the longest). A nap belongs to no night and is left out;</item>
/// <item>training: the app's types with minutes and distance; two sources that recorded the same stretch of time are one.</item>
/// </list>
/// A day is the person's local day as the device saw it. Every number is checked against the range of its kind. A missing field never breaks a read; a point that cannot be understood marks the reading as not complete, so nothing is taken for gone.
/// </summary>
internal sealed class GoogleHealthReader(Guid person, int account, TimeZoneInfo zone, DateTimeOffset now, int maxPages)
{
    private const int RankWorn = 0, RankPhone = 1, RankOther = 2;

    private sealed class Collect
    {
        public readonly List<GoogleItem> Items = [];
        public readonly HashSet<string> Seen = new(StringComparer.Ordinal);
        public bool Complete = true;

        public GoogleReading Done() => new(Items, Seen, Complete);
    }

    private sealed record Origin(string? Name, int Rank);

    public Task<GoogleReading> ReadAsync(IGoogleCall call, string kind, DateOnly from, DateOnly to, CancellationToken ct) => kind switch
    {
        Kinds.Steps => TotalsAsync(call, "steps", kind, from, to, ct),
        Kinds.Water => TotalsAsync(call, "hydration-log", kind, from, to, ct),
        Kinds.Weight => WeightAsync(call, from, to, ct),
        Kinds.Pulse => PulseAsync(call, from, to, ct),
        Kinds.Sleep => SleepAsync(call, from, to, ct),
        GoogleKinds.Workout => WorkoutsAsync(call, from, to, ct),
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    // the identity is per account: two accounts never share one
    private string Key(string kind, string? source, string start, string end) => Item.Identity(person, $"google:{account}:{kind}", source, start, end);

    private static string Day(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    // ---- day totals ----

    private async Task<GoogleReading> TotalsAsync(IGoogleCall call, string type, string kind, DateOnly from, DateOnly to, CancellationToken ct)
    {
        var found = new Collect();
        var days = new Dictionary<DateOnly, decimal>();
        var limits = Kinds.Find(kind)!;
        var end = to.AddDays(1);
        var range = JsonSerializer.Serialize(new { start = new { date = new { year = from.Year, month = from.Month, day = from.Day } }, end = new { date = new { year = end.Year, month = end.Month, day = end.Day } } });
        string? page = null;
        var tokens = new HashSet<string>(StringComparer.Ordinal);
        for (var n = 0; ; n++)
        {
            var body = "{\"range\":" + range + ",\"windowSizeDays\":1,\"pageSize\":90" + (page is null ? "" : ",\"pageToken\":" + JsonSerializer.Serialize(page)) + "}";
            using var answer = await call.PostAsync($"users/me/dataTypes/{type}/dataPoints:dailyRollUp", body, ct);
            foreach (var point in Points(answer.RootElement, "rollupDataPoints"))
            {
                if (CivilDay(Get(point, "civilStartTime")) is not { } day) { found.Complete = false; continue; }
                if (day < from || day > to) continue;
                // a value of zero is left out of the answer, so a missing number or object is zero
                var value = kind == Kinds.Steps
                    ? Number(Get(Get(point, "steps"), "countSum")) ?? 0m
                    : (Number(Get(Get(Get(point, "hydrationLog"), "amountConsumed"), "millilitersSum")) ?? 0m) / 1000m;
                days[day] = days.GetValueOrDefault(day) + value;
            }
            if (!Next(answer.RootElement, tokens, n, ref page)) break;
        }
        foreach (var (day, sum) in days)
        {
            var key = Key(kind, null, Day(day), Day(day));
            var value = Math.Round(sum, limits.Decimals, MidpointRounding.AwayFromZero);
            if (value == 0m) continue;
            found.Seen.Add(key);
            if (value > limits.Min && value <= limits.Max) found.Items.Add(new(kind, null, day, Within(day, new TimeOnly(23, 59)), value, null, null, key));
        }
        return found.Done();
    }

    // ---- single values ----

    private async Task<GoogleReading> WeightAsync(IGoogleCall call, DateOnly from, DateOnly to, CancellationToken ct)
    {
        var found = new Collect();
        var limits = Kinds.Find(Kinds.Weight)!;
        var seen = new HashSet<(long, decimal)>();
        var filter = $"weight.sample_time.civil_time >= \"{Day(from)}\" AND weight.sample_time.civil_time < \"{Day(to.AddDays(1))}\"";
        await foreach (var point in ListAsync(call, "weight", filter, 500, ct))
        {
            var weight = Get(point, "weight");
            var time = Get(weight, "sampleTime");
            if (Moment(Get(time, "physicalTime")) is not { } at || Number(Get(weight, "weightGrams")) is not { } grams) { found.Complete = false; continue; }
            var day = CivilDay(Get(time, "civilTime")) ?? LocalDay(at, Get(time, "utcOffset"));
            if (day < from || day > to) continue;
            var origin = OriginOf(point);
            var stamp = at.UtcTicks.ToString(CultureInfo.InvariantCulture);
            var key = Name(point) is { } name ? Key(Kinds.Weight, name, "", "") : Key(Kinds.Weight, origin.Name, stamp, stamp);
            found.Seen.Add(key);
            var value = Math.Round(grams / 1000m, limits.Decimals, MidpointRounding.AwayFromZero);
            if (value >= limits.Min && value <= limits.Max && at <= now.AddDays(1) && seen.Add((at.UtcTicks / TimeSpan.TicksPerMinute, value)))
                found.Items.Add(new(Kinds.Weight, null, day, at, value, null, origin.Name, key));
        }
        return found.Done();
    }

    private async Task<GoogleReading> PulseAsync(IGoogleCall call, DateOnly from, DateOnly to, CancellationToken ct)
    {
        var found = new Collect();
        var limits = Kinds.Find(Kinds.Pulse)!;
        var best = new Dictionary<DateOnly, (decimal Value, Origin Origin)>();
        var filter = $"daily_resting_heart_rate.date >= \"{Day(from)}\" AND daily_resting_heart_rate.date < \"{Day(to.AddDays(1))}\"";
        await foreach (var point in ListAsync(call, "daily-resting-heart-rate", filter, 100, ct))
        {
            var rest = Get(point, "dailyRestingHeartRate");
            if (Date(Get(rest, "date")) is not { } day || Number(Get(rest, "beatsPerMinute")) is not { } beats) { found.Complete = false; continue; }
            if (day < from || day > to) continue;
            found.Seen.Add(Key(Kinds.Pulse, null, Day(day), Day(day)));
            var value = Math.Round(beats, 0, MidpointRounding.AwayFromZero);
            if (value < limits.Min || value > limits.Max) continue;
            var origin = OriginOf(point);
            if (!best.TryGetValue(day, out var held) || origin.Rank < held.Origin.Rank) best[day] = (value, origin);
        }
        foreach (var (day, one) in best)
            found.Items.Add(new(Kinds.Pulse, null, day, Within(day, new TimeOnly(12, 0)), one.Value, null, one.Origin.Name, Key(Kinds.Pulse, null, Day(day), Day(day))));
        return found.Done();
    }

    // ---- sleep ----

    private async Task<GoogleReading> SleepAsync(IGoogleCall call, DateOnly from, DateOnly to, CancellationToken ct)
    {
        var found = new Collect();
        var sessions = new List<(DateOnly Day, DateTimeOffset Start, DateTimeOffset End, decimal Minutes, Origin Origin)>();
        var filter = $"sleep.interval.civil_end_time >= \"{Day(from)}\" AND sleep.interval.civil_end_time < \"{Day(to.AddDays(1))}\"";
        await foreach (var point in ListAsync(call, "sleep", filter, 25, ct))
        {
            var sleep = Get(point, "sleep");
            var interval = Get(sleep, "interval");
            if (Moment(Get(interval, "startTime")) is not { } start || Moment(Get(interval, "endTime")) is not { } end || end <= start) { found.Complete = false; continue; }
            var day = CivilDay(Get(interval, "civilEndTime")) ?? LocalDay(end, Get(interval, "endUtcOffset"));
            if (day < from || day > to) continue;
            if (Get(Get(sleep, "metadata"), "nap") is { ValueKind: JsonValueKind.True }) continue;
            if (Asleep(sleep) is not { } minutes) { found.Complete = false; continue; }
            sessions.Add((day, start, end, minutes, OriginOf(point)));
        }
        foreach (var night in sessions.GroupBy(s => s.Day))
        {
            var key = Key(Kinds.Sleep, null, Day(night.Key), Day(night.Key));
            var best = night.GroupBy(s => s.Origin).Select(source =>
            {
                // the same stretch written twice by one source counts once: the longer one
                var kept = new List<(DateTimeOffset Start, DateTimeOffset End, decimal Minutes)>();
                foreach (var s in source.OrderByDescending(s => s.Minutes).ThenBy(s => s.Start))
                    if (!kept.Any(k => Overlaps(k.Start, k.End, s.Start, s.End))) kept.Add((s.Start, s.End, s.Minutes));
                return (Origin: source.Key, Minutes: kept.Sum(k => k.Minutes), End: kept.Max(k => k.End));
            }).OrderBy(s => s.Origin.Rank).ThenByDescending(s => s.Minutes).ThenBy(s => s.Origin.Name, StringComparer.Ordinal).First();
            var hours = Math.Round(best.Minutes / 60m, 2, MidpointRounding.AwayFromZero);
            if (hours == 0m) continue;
            found.Seen.Add(key);
            if (hours <= Kinds.Find(Kinds.Sleep)!.Max && best.End <= now.AddDays(1)) found.Items.Add(new(Kinds.Sleep, null, night.Key, best.End, hours, null, best.Origin.Name, key));
        }
        return found.Done();
    }

    // the minutes really asleep: Google's sum, else the stages that are sleep. Time awake or restless in bed does not count.
    private static decimal? Asleep(JsonElement? sleep)
    {
        if (Number(Get(Get(sleep, "summary"), "minutesAsleep")) is { } given) return given;
        if (Get(sleep, "stages") is not { ValueKind: JsonValueKind.Array } stages || stages.GetArrayLength() == 0) return null;
        decimal minutes = 0;
        foreach (var stage in stages.EnumerateArray())
            if (Text(Get(stage, "type")) is "LIGHT" or "DEEP" or "REM" or "ASLEEP" && Moment(Get(stage, "startTime")) is { } from && Moment(Get(stage, "endTime")) is { } to && to > from)
                minutes += (decimal)(to - from).TotalMinutes;
        return minutes;
    }

    // ---- training ----

    private async Task<GoogleReading> WorkoutsAsync(IGoogleCall call, DateOnly from, DateOnly to, CancellationToken ct)
    {
        var found = new Collect();
        var sessions = new List<(GoogleItem Item, DateTimeOffset End, int Rank)>();
        var filter = $"exercise.interval.civil_start_time >= \"{Day(from)}\" AND exercise.interval.civil_start_time < \"{Day(to.AddDays(1))}\"";
        await foreach (var point in ListAsync(call, "exercise", filter, 25, ct))
        {
            var exercise = Get(point, "exercise");
            var interval = Get(exercise, "interval");
            if (Moment(Get(interval, "startTime")) is not { } start || Moment(Get(interval, "endTime")) is not { } end || end < start) { found.Complete = false; continue; }
            var day = CivilDay(Get(interval, "civilStartTime")) ?? LocalDay(start, Get(interval, "startUtcOffset"));
            if (day < from || day > to) continue;
            var origin = OriginOf(point);
            var key = Name(point) is { } name
                ? Key(GoogleKinds.Workout, name, "", "")
                : Key(GoogleKinds.Workout, origin.Name, start.UtcTicks.ToString(CultureInfo.InvariantCulture), end.UtcTicks.ToString(CultureInfo.InvariantCulture));
            var seconds = Duration(Get(exercise, "activeDuration")) ?? (end - start);
            var minutes = Math.Round((decimal)seconds.TotalMinutes, 0, MidpointRounding.AwayFromZero);
            // one Google holds but the app does not take is not gone
            if (minutes < 1 || minutes > Workouts.WorkoutInput.MinutesMax || start > now.AddDays(1)) { found.Seen.Add(key); continue; }
            var metres = Number(Get(Get(exercise, "metricsSummary"), "distanceMillimeters")) is { } mm ? Math.Round(mm / 1000m, 0, MidpointRounding.AwayFromZero) : 0m;
            int? distance = metres >= 1 && metres <= Workouts.WorkoutInput.KmMax * 1000m ? (int)metres : null;
            sessions.Add((new(GoogleKinds.Workout, TypeOf(Text(Get(exercise, "exerciseType"))), day, start, minutes, distance, origin.Name, key), end, origin.Rank));
        }
        var kept = new List<(DateTimeOffset Start, DateTimeOffset End)>();
        foreach (var (item, end, _) in sessions.OrderBy(s => s.Rank).ThenByDescending(s => s.Item.Distance ?? 0).ThenBy(s => s.Item.At).ThenBy(s => s.Item.Key, StringComparer.Ordinal))
        {
            if (kept.Any(k => Overlaps(k.Start, k.End, item.At, end))) continue;
            kept.Add((item.At, end));
            found.Items.Add(item);
            // only the one that counts is held: a recording that another one replaces later goes, so nothing stands twice
            found.Seen.Add(item.Key);
        }
        return found.Done();
    }

    // more than half of the shorter stretch lies inside the other
    private static bool Overlaps(DateTimeOffset from1, DateTimeOffset to1, DateTimeOffset from2, DateTimeOffset to2)
    {
        var shared = (to1 < to2 ? to1 : to2) - (from1 > from2 ? from1 : from2);
        var shorter = to1 - from1 < to2 - from2 ? to1 - from1 : to2 - from2;
        return shared > TimeSpan.Zero && shared.Ticks * 2 > shorter.Ticks;
    }

    /// <summary>Google's many exercise types as the app's seven.</summary>
    internal static string TypeOf(string? type) => type switch
    {
        null => "other",
        "RUNNING" or "TRAIL_RUN" or "TRACK_RUN" or "TREADMILL" or "ULTRA_RUNNING" or "STROLLER_RUN" or "SKYRUNNING" => "run",
        "WALKING" or "NORDIC_WALKING" or "POWER_WALKING" or "TREADMILL_WALK" or "STROLLER_WALK" or "RACE_WALKING" or "WALK_WITH_WEIGHTS" or "HIKING" or "RUCKING" => "walk",
        "BIKING" or "OUTDOOR_BIKE" or "STATIONARY_BIKE" or "SPINNING" or "TRACK_CYCLING" or "MOUNTAIN_BIKING" or "ROAD_BIKING" => "bike",
        "STRENGTH_TRAINING" or "WEIGHTLIFTING" or "WEIGHTS" or "WEIGHT_MACHINES" or "POWERLIFTING" or "OLYMPIC_WEIGHTLIFTING" or "RESISTANCE_BANDS" => "strength",
        _ when type.StartsWith("SWIMMING", StringComparison.Ordinal) => "swim",
        _ when type.StartsWith("YOGA", StringComparison.Ordinal) => "yoga",
        _ => "other",
    };

    // ---- the answers ----

    private async IAsyncEnumerable<JsonElement> ListAsync(IGoogleCall call, string type, string filter, int pageSize, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        string? page = null;
        var tokens = new HashSet<string>(StringComparer.Ordinal);
        for (var n = 0; ; n++)
        {
            var path = $"users/me/dataTypes/{type}/dataPoints?filter={Uri.EscapeDataString(filter)}&pageSize={pageSize}" + (page is null ? "" : "&pageToken=" + Uri.EscapeDataString(page));
            using var answer = await call.GetAsync(path, ct);
            foreach (var point in Points(answer.RootElement, "dataPoints")) yield return point;
            if (!Next(answer.RootElement, tokens, n, ref page)) yield break;
        }
    }

    // the list of points; an answer without one holds none. An answer with other fields only is not the answer that was asked for.
    private static IEnumerable<JsonElement> Points(JsonElement root, string name)
    {
        if (root.TryGetProperty(name, out var points))
            return points.ValueKind == JsonValueKind.Array ? points.EnumerateArray() : throw new GoogleHealthException(GoogleCodes.Answer);
        if (!root.TryGetProperty("nextPageToken", out _) && root.EnumerateObject().Any()) throw new GoogleHealthException(GoogleCodes.Answer);
        return [];
    }

    private bool Next(JsonElement root, HashSet<string> tokens, int page, ref string? token)
    {
        token = Text(Get(root, "nextPageToken"));
        if (string.IsNullOrEmpty(token)) return false;
        // a list that goes round, or never ends
        if (page + 1 >= maxPages || !tokens.Add(token)) throw new GoogleHealthException(GoogleCodes.Answer);
        return true;
    }

    private static JsonElement? Get(JsonElement? from, string name) => from is { ValueKind: JsonValueKind.Object } o && o.TryGetProperty(name, out var found) ? found : null;

    private static string? Text(JsonElement? e) => e is { ValueKind: JsonValueKind.String } s ? s.GetString() : null;

    // a number comes as a number or, for a 64-bit integer, as a text
    private static decimal? Number(JsonElement? e)
    {
        if (e is { ValueKind: JsonValueKind.Number } n) return n.TryGetDecimal(out var value) && Math.Abs(value) <= 1_000_000_000_000m ? value : null;
        return Text(e) is { Length: > 0 and <= 30 } t && decimal.TryParse(t, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var parsed) && Math.Abs(parsed) <= 1_000_000_000_000m ? parsed : null;
    }

    private static DateTimeOffset? Moment(JsonElement? e) =>
        Text(e) is { Length: >= 20 and <= 40 } t && DateTimeOffset.TryParse(t, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var at) && at.Year is >= 2000 and <= 2999 ? at : null;

    // "3600s", "-7200s"
    private static TimeSpan? Duration(JsonElement? e) =>
        Text(e) is { Length: > 1 and <= 30 } t && t[^1] == 's' && decimal.TryParse(t[..^1], NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var seconds) && Math.Abs(seconds) <= 366m * 86400m
            ? TimeSpan.FromSeconds((double)seconds) : null;

    private static DateOnly? Date(JsonElement? e) =>
        Number(Get(e, "year")) is { } y && y is >= 2000 and <= 2999 && Number(Get(e, "month")) is { } m && m is >= 1 and <= 12 && Number(Get(e, "day")) is { } d && d >= 1 && d <= DateTime.DaysInMonth((int)y, (int)m)
            ? new DateOnly((int)y, (int)m, (int)d) : null;

    private static DateOnly? CivilDay(JsonElement? civil) => Date(Get(civil, "date"));

    private DateOnly LocalDay(DateTimeOffset at, JsonElement? offset) =>
        Duration(offset) is { } shift && shift.Duration() <= TimeSpan.FromHours(18) ? DateOnly.FromDateTime(at.UtcDateTime + shift) : DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(at, zone).DateTime);

    // the moment a value of a whole day is shown at: that local time of the day, never in the future
    private DateTimeOffset Within(DateOnly day, TimeOnly time)
    {
        var at = EntryInput.ToUtc(day, time, zone.Id);
        return at > now ? now : at;
    }

    // an identifiable point has a name
    private static string? Name(JsonElement point) => Text(Get(point, "name")) is { Length: > 0 and <= 500 } name ? name : null;

    // the device or app a point came from, and how close to the body it was worn
    private static Origin OriginOf(JsonElement point)
    {
        var source = Get(point, "dataSource");
        var device = Get(source, "device");
        var rank = Text(Get(device, "formFactor")) switch { "WATCH" or "FITNESS_BAND" or "RING" or "CHEST_STRAP" or "SCALE" => RankWorn, "PHONE" => RankPhone, _ => RankOther };
        var name = Clean(Text(Get(device, "displayName"))) ?? Clean(Text(Get(Get(source, "application"), "packageName"))) ?? Text(Get(source, "platform")) switch
        {
            "HEALTH_KIT" => "Apple Health",
            "HEALTH_CONNECT" => "Health Connect",
            "FITBIT" or "FITBIT_WEB_API" => "Fitbit",
            _ => null,
        };
        return new Origin(name, rank);
    }

    private static string? Clean(string? text)
    {
        if (text is null) return null;
        var kept = new string([.. text.Where(c => !char.IsControl(c))]).Trim();
        return kept.Length == 0 ? null : kept.Length <= 100 ? kept : kept[..(char.IsHighSurrogate(kept[99]) ? 99 : 100)];
    }
}
