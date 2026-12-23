using System.Globalization;
using System.Xml;
using Health.Entries;
using Health.Import;
using Health.Workouts;

namespace Health.AppleHealth;

/// <summary>One record of the file that the app keeps, in the units of the app. <see cref="Kind"/> is a kind of body value, <c>sys</c>/<c>dia</c> (the two halves of blood pressure), <c>sleep</c> (a segment asleep) or <c>workout</c>.</summary>
internal sealed record Record(string Kind, DateTimeOffset At, DateTimeOffset Until, decimal Value, decimal? Value2, int Rank, string? Source, string? Type = null);

/// <summary>
/// Reads the XML of an export from front to end and gives each record the app keeps; everything else is skipped. The unit comes from the file. A record that cannot be read or lies outside the range of its kind is left out.
/// </summary>
internal static class ExportReader
{
    private const string Quantity = "HKQuantityTypeIdentifier", Sleep = "HKCategoryTypeIdentifierSleepAnalysis", Activity = "HKWorkoutActivityType";
    private const int SourceMax = 100, DepthMax = 16;

    /// <summary>Returns the moment the export was made, when the file says it.</summary>
    public static DateTimeOffset? Read(XmlReader xml, Action<Record> take, CancellationToken ct)
    {
        DateTimeOffset? exported = null;
        Record? workout = null;
        var nodes = 0;
        while (xml.Read())
        {
            if ((++nodes & 0x3FF) == 0) ct.ThrowIfCancellationRequested();
            if (xml.Depth > DepthMax) throw new ImportRefused(ImportRefused.Broken);
            if (xml.NodeType == XmlNodeType.EndElement && xml.Name == "Workout") { Give(ref workout, take); continue; }
            if (xml.NodeType != XmlNodeType.Element) continue;
            switch (xml.Name)
            {
                case "ExportDate":
                    if (Moment(xml.GetAttribute("value")) is { } made) exported = made;
                    break;
                case "Record":
                    if (ReadRecord(xml) is { } record) take(record);
                    break;
                case "Workout":
                    var empty = xml.IsEmptyElement;
                    workout = ReadWorkout(xml);
                    if (empty) Give(ref workout, take);
                    break;
                // newer exports write the distance as a child of the training
                case "WorkoutStatistics" when workout is { Value2: null } && xml.GetAttribute("type")?.StartsWith(Quantity + "Distance", StringComparison.Ordinal) == true:
                    workout = workout with { Value2 = Metres(xml.GetAttribute("sum"), xml.GetAttribute("unit")) };
                    break;
            }
        }
        return exported;
    }

    private static void Give(ref Record? workout, Action<Record> take)
    {
        if (workout is not null) take(workout);
        workout = null;
    }

    private static Record? ReadRecord(XmlReader xml)
    {
        var type = xml.GetAttribute("type");
        var kind = type switch
        {
            Quantity + "BodyMass" => Kinds.Weight,
            Quantity + "RestingHeartRate" => Kinds.Pulse,
            Quantity + "BloodPressureSystolic" => "sys",
            Quantity + "BloodPressureDiastolic" => "dia",
            Quantity + "StepCount" => Kinds.Steps,
            Quantity + "DietaryWater" => Kinds.Water,
            Sleep => Kinds.Sleep,
            _ => null,
        };
        if (kind is null || Moment(xml.GetAttribute("startDate")) is not { } at) return null;
        var until = Moment(xml.GetAttribute("endDate")) ?? at;
        if (until < at || until - at > TimeSpan.FromDays(2)) return null;
        var text = xml.GetAttribute("value");
        decimal value = 0;
        if (kind == Kinds.Sleep)
        {
            // only time asleep: not "in bed", not "awake"
            if (text?.StartsWith("HKCategoryValueSleepAnalysisAsleep", StringComparison.Ordinal) != true) return null;
        }
        else
        {
            if (Number(text) is not { } n || Convert(kind, n, xml.GetAttribute("unit")) is not { } converted) return null;
            value = converted;
        }
        var source = Name(xml.GetAttribute("sourceName"));
        return new Record(kind, at, until, value, null, Rank(source, xml.GetAttribute("device")), source);
    }

    /// <summary>The number in the unit of the app, null for a unit that is not known or a number outside the range.</summary>
    private static decimal? Convert(string kind, decimal n, string? unit)
    {
        if (n < 0 || n > 1_000_000) return null;
        decimal? value = (kind, unit) switch
        {
            (Kinds.Weight, "kg") => n,
            (Kinds.Weight, "lb") => n * 0.45359237m,
            (Kinds.Pulse, "count/min") or ("sys" or "dia", "mmHg") or (Kinds.Steps, "count") => n,
            (Kinds.Water, "mL" or "ml") => n / 1000m,
            (Kinds.Water, "L" or "l") => n,
            (Kinds.Water, "fl_oz_us") => n * 0.0295735295625m,
            (Kinds.Water, "fl_oz_imp") => n * 0.0284130625m,
            _ => null,
        };
        if (value is not { } v) return null;
        var pressure = Kinds.Find(Kinds.BloodPressure)!;
        if (kind is "sys" or "dia")
        {
            v = Math.Round(v, 0, MidpointRounding.AwayFromZero);
            return kind == "sys" ? (v >= pressure.Min && v <= pressure.Max ? v : null) : (v >= pressure.Min2 && v <= pressure.Max2 ? v : null);
        }
        var k = Kinds.Find(kind)!;
        // steps and water are summed first and rounded as a day
        if (k.PerDay) return v <= k.Max ? v : null;
        v = Math.Round(v, k.Decimals, MidpointRounding.AwayFromZero);
        return v >= k.Min && v <= k.Max ? v : null;
    }

    private static Record? ReadWorkout(XmlReader xml)
    {
        if (Moment(xml.GetAttribute("startDate")) is not { } at) return null;
        var until = Moment(xml.GetAttribute("endDate")) ?? at;
        var minutes = Number(xml.GetAttribute("duration")) is { } d and >= 0 and < 10_000_000
            ? xml.GetAttribute("durationUnit") switch { "min" => d, "hr" or "h" => d * 60m, "s" => d / 60m, _ => (decimal)(until - at).TotalMinutes }
            : (decimal)(until - at).TotalMinutes;
        minutes = Math.Round(minutes, 0, MidpointRounding.AwayFromZero);
        if (minutes is < WorkoutInput.MinutesMin or > WorkoutInput.MinutesMax) return null;
        var type = xml.GetAttribute("workoutActivityType") switch
        {
            Activity + "Running" => "run",
            Activity + "Walking" or Activity + "Hiking" => "walk",       // the same type as a hike from Google, so one hike never stands twice
            Activity + "Cycling" => "bike",
            Activity + "TraditionalStrengthTraining" or Activity + "FunctionalStrengthTraining" => "strength",
            Activity + "Swimming" => "swim",
            Activity + "Yoga" => "yoga",
            _ => "other",
        };
        var source = Name(xml.GetAttribute("sourceName"));
        return new Record("workout", at, until, minutes, Metres(xml.GetAttribute("totalDistance"), xml.GetAttribute("totalDistanceUnit")), Rank(source, xml.GetAttribute("device")), source, type);
    }

    private static decimal? Metres(string? text, string? unit)
    {
        if (Number(text) is not { } n || n <= 0 || n > 1_000_000) return null;
        decimal? metres = unit switch { "km" => n * 1000m, "mi" => n * 1609.344m, "m" => n, "yd" => n * 0.9144m, _ => null };
        return metres is >= 1m and <= 1_000_000m ? Math.Floor(metres.Value) : null;
    }

    // whose numbers count where devices overlap: the watch, then the phone, then other apps
    private static int Rank(string? source, string? device)
    {
        bool Is(string model) => device?.Contains("model:" + model, StringComparison.Ordinal) == true || (device is null && source?.Contains(model, StringComparison.Ordinal) == true);
        return Is("Watch") ? 0 : Is("iPhone") ? 1 : 2;
    }

    private static decimal? Number(string? text) => decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) ? n : null;

    private static DateTimeOffset? Moment(string? text) =>
        DateTimeOffset.TryParseExact(text, "yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture, DateTimeStyles.None, out var at) && at.Year is >= 1900 and <= 2999 ? at : null;

    private static string? Name(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var clean = new string([.. text.Trim().Take(SourceMax).Select(c => char.IsControl(c) || char.IsWhiteSpace(c) ? ' ' : c)]);
        return char.IsHighSurrogate(clean[^1]) ? clean[..^1] : clean;
    }
}
