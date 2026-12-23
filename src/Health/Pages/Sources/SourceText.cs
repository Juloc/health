using System.Globalization;
using Base.Ui;
using Health.Entries;
using Health.Workouts;

namespace Health.Sources;

/// <summary>The link to the sources in the ⋮ of the pages with values.</summary>
internal static class SourcesLink
{
    public static LinkButton Menu => new("/quellen", "sources.title", ButtonKind.Quiet) { IconName = "upload", InMenu = true };
}

/// <summary>Values, counts and spans as the pages of the sources write them.</summary>
internal static class SourceText
{
    public static string Number(in Html h, decimal value, int decimals = 0)
    {
        Span<char> b = stackalloc char[Format.BufferSize];
        return new string(b[..Format.Number(b, (double)value, decimals, h.Texts.Format)]);
    }

    /// <summary>A text with a number in it, the number written in the person's way (<c>3.389</c>): <c>key.one</c> for 1, else <c>key.other</c>.</summary>
    public static string Count(in Html h, string key, int n) => h.Plain(n == 1 ? key + ".one" : key + ".other").Replace("{n}", Number(h, n), StringComparison.Ordinal);

    public static string NameKey(string kind) => Kinds.Find(kind)?.NameKey ?? "nav.training";

    /// <summary>A value with its unit: <c>82,4 kg</c>, <c>7:10 Std.</c>, <c>124/79</c>, <c>4 von 5</c>, <c>32 min</c>; steps and blood pressure have none.</summary>
    public static string Value(in Html h, string kind, decimal value, decimal? value2)
    {
        if (Kinds.Find(kind) is not { } k) return Number(h, value) + " " + h.Plain("workout.unit.min");
        var text = k.AsClock ? Kinds.Clock(value) : Number(h, value, k.Decimals) + (value2 is { } second ? "/" + Number(h, second, k.Decimals) : "");
        return k.Key is Kinds.Steps or Kinds.BloodPressure ? text : text + " " + h.Plain(k.UnitKey);
    }

    public static string Day(in Html h, DateOnly day)
    {
        Span<char> b = stackalloc char[Format.BufferSize];
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(h.Context.Now, h.Context.Zone).DateTime);
        return new string(b[..Format.ShortDate(b, day, today, h.Texts.Format)]);
    }

    private static string Month(in Html h, DateOnly day) => h.Plain("fmt.month." + day.Month.ToString(CultureInfo.InvariantCulture)) + " " + day.Year.ToString(CultureInfo.InvariantCulture);

    /// <summary><c>März 2021 bis heute</c>.</summary>
    public static string Period(in Html h, DateOnly from, DateOnly to)
    {
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(h.Context.Now, h.Context.Zone).DateTime);
        var end = to >= today ? h.Plain("sources.today") : Month(h, to);
        return h.Plain("sources.period").Replace("{from}", Month(h, from), StringComparison.Ordinal).Replace("{to}", end, StringComparison.Ordinal);
    }

    /// <summary><c>5 J. 9 M.</c>, <c>9 M.</c> or <c>12 T.</c>.</summary>
    public static string Length(in Html h, DateOnly from, DateOnly to)
    {
        var months = (to.Year - from.Year) * 12 + to.Month - from.Month - (to.Day < from.Day ? 1 : 0);
        if (months < 1) return Part(h, "sources.days", to.DayNumber - from.DayNumber + 1);
        var years = months / 12;
        var rest = months % 12;
        return years == 0 ? Part(h, "sources.months", rest) : rest == 0 ? Part(h, "sources.years", years) : Part(h, "sources.years", years) + " " + Part(h, "sources.months", rest);

        static string Part(in Html h, string key, int n) => h.Plain(key).Replace("{n}", n.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    public static Avatar Tile(string kind, string? type, AvatarSize size = AvatarSize.Row) => Kinds.Find(kind) is { } k
        ? new Avatar { IconName = k.Icon, Cat = k.Cat, Square = true, Size = size }
        : WorkoutTypes.Find(type) is { } t ? new Avatar { IconName = t.Icon, Cat = t.Cat, Square = true, Size = size } : new Avatar { IconName = "flame", Cat = 3, Square = true, Size = size };

    public static Badge Source(string source) => source switch
    {
        "google" => new Badge("source.google", BadgeKind.Info) { IconName = "cloud" },
        "apple" => new Badge("source.apple", "accent") { IconName = "file" },
        _ => new Badge("source.hand", BadgeKind.No) { IconName = Ic.Edit },
    };

    /// <summary>The sentence of an import that failed, by its stable code.</summary>
    public static void Failure(ref Html h, string? code)
    {
        if (code is null || !h.TryT("err." + code)) h.T("err.import.failed");
    }
}
