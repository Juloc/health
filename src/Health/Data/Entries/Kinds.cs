using System.Globalization;
using Base.Core;
using Base.Ui;

namespace Health.Entries;

/// <summary>
/// One kind of body value of the fixed catalogue (<see cref="Kinds"/>). <see cref="Key"/> is what the table and the address hold; the name and the unit are texts (<c>kind.{key}</c>, <c>kind.{key}.unit</c>).
/// <see cref="Min"/> to <see cref="Max"/> is the allowed range of the value, <see cref="Decimals"/> how many places it keeps; <see cref="Min2"/> and <see cref="Max2"/> exist only for a kind with a second value (blood pressure).
/// <see cref="Cat"/> is the colour of the kit's categories (0 to 9) the kind is drawn in; <see cref="Unit"/> is the unit in English, for the tools (a model reads no text file of the app; pages use the text <c>kind.{key}.unit</c>).
/// <see cref="AsClock"/> says the value is hours that are shown as h:mm (sleep).
/// </summary>
public sealed record Kind(string Key, decimal Min, decimal Max, int Decimals, string Icon, int Cat, string Unit, decimal? Min2 = null, decimal? Max2 = null, bool AsClock = false)
{
    public bool HasTwo => Min2 is not null;

    /// <summary>A kind that is counted over a day (steps, water): the value of a day is the sum of its entries; of every other kind it is the last one.</summary>
    public bool PerDay => Key is Kinds.Steps or Kinds.Water;
    public string NameKey => "kind." + Key;
    public string UnitKey => "kind." + Key + ".unit";

    /// <summary>The series colour of a chart that looks like the category colour <see cref="Cat"/>: the chart's series colours (<c>--chart-n</c>) are in another order than the categories (<c>--cat-n</c>) up to 7.</summary>
    public int ChartColour => Cat switch { 1 => 5, 2 => 6, 3 => 2, 4 => 7, 5 => 4, 6 => 1, _ => Cat };
}

/// <summary>The fixed catalogue of the kinds (docs/PLAN.md, "Data": weight, sleep, resting pulse, blood pressure, steps, water, mood) and the reading of a typed value against it. Pure: nothing here asks a database.</summary>
public static class Kinds
{
    public const string Weight = "weight", Sleep = "sleep", Pulse = "pulse", BloodPressure = "bp", Steps = "steps", Water = "water", Mood = "mood";

    public static readonly IReadOnlyList<Kind> All =
    [
        new(Weight, 20m, 400m, 1, Ic.Activity, 1, "kg"),
        new(Sleep, 0m, 24m, 2, Ic.Moon, 6, "h", AsClock: true),
        new(Pulse, 20m, 250m, 0, "heart", 3, "bpm"),
        new(BloodPressure, 50m, 260m, 0, "drop", 8, "mmHg", Min2: 30m, Max2: 180m),
        new(Steps, 0m, 200000m, 0, Ic.Activity, 2, "steps"),
        new(Water, 0m, 20m, 1, "drop", 0, "l"),
        new(Mood, 1m, 5m, 0, Ic.Sun, 5, "1 to 5"),
    ];

    public static IReadOnlyList<string> Keys { get; } = [.. All.Select(k => k.Key)];

    public static Kind? Find(string? key) => All.FirstOrDefault(k => k.Key == key);

    /// <summary>
    /// Reads a typed number for one field against its range and places: a comma or a point is the decimal mark; a kind with <paramref name="clock"/> also takes <c>7:10</c> (hours and minutes). A value with more places than the kind keeps is rounded,
    /// except for a whole-number kind, where a fraction is not valid (a pulse of 58.5 is a typing mistake). The problem goes into <paramref name="v"/> under <paramref name="field"/> (FORM-02); the value returned is then only a placeholder.
    /// </summary>
    public static decimal Read(Validator v, string field, string? text, decimal min, decimal max, int decimals, bool clock = false)
    {
        var s = (text ?? "").Trim().Replace(',', '.');
        if (s.Length == 0) { v.Fail(field, Validator.Required); return min; }
        decimal n;
        if (clock && s.Contains(':'))
        {
            var parts = s.Split(':');
            if (parts.Length != 2 || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var h) || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var m) || m > 59) { v.Fail(field, Validator.NotValid); return min; }
            n = h + m / 60m;
        }
        else if (!decimal.TryParse(s, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out n)) { v.Fail(field, Validator.NotValid); return min; }
        if (decimals == 0 && n != decimal.Truncate(n)) { v.Fail(field, Validator.NotValid); return min; }
        n = Math.Round(n, decimals, MidpointRounding.AwayFromZero);
        if (n < min || n > max) { v.Fail(field, Validator.OutOfRange); return min; }
        return n;
    }

    /// <summary>Hours as <c>h:mm</c> (7.1667 is <c>7:10</c>), the way sleep is shown.</summary>
    public static string Clock(decimal hours)
    {
        var minutes = (int)Math.Round(hours * 60m, MidpointRounding.AwayFromZero);
        return (minutes / 60).ToString(CultureInfo.InvariantCulture) + ":" + (minutes % 60).ToString("00", CultureInfo.InvariantCulture);
    }
}
