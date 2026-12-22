namespace Health.Entries;

/// <summary>"Today" as the person's calendar has it, written once: the day in their time zone, by the clock of the host (CODE-05).</summary>
public static class Days
{
    public static DateOnly Today(TimeZoneInfo zone, TimeProvider? clock) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime((clock ?? TimeProvider.System).GetUtcNow(), zone).DateTime);
}
