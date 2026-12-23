using System.Globalization;
using System.IO.Compression;
using System.Text;

namespace Health.Tests;

/// <summary>
/// A made-up export of many days, in the shape of Apple's: per day steps of a watch and a phone, heart rate (which the app does not keep), the stages of a night, weight, resting pulse, water, every third day blood pressure as a
/// Correlation and again at the top level, and every fifth day a training. Nothing in it is anybody's.
/// </summary>
internal static class BigExport
{
    private const string Watch = "Made-up Watch", Phone = "Made-up iPhone";

    public static (int Records, long Bytes) Write(string path, int days)
    {
        var records = 0;
        long bytes = 0;
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        using var writer = new StreamWriter(zip.CreateEntry("apple_health_export/export.xml", CompressionLevel.Fastest).Open(), new UTF8Encoding(false));
        var random = new Random(1);
        var first = new DateTime(2020, 1, 1);

        void Line(string text) { bytes += text.Length + 1; writer.Write(text); writer.Write('\n'); }

        static string Time(DateTime at) => at.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + " +0100";

        string Record(string type, DateTime from, DateTime to, string value, string unit, string source)
        {
            records++;
            var model = source == Watch ? "Watch, hardware:Watch0,0" : "iPhone, hardware:iPhone0,0";
            return $" <Record type=\"{type}\" sourceName=\"{source}\" sourceVersion=\"1.0\" device=\"&lt;&lt;HKDevice: 0x0&gt;, name:Made-up, manufacturer:Made-up, model:{model}, software:1.0&gt;\" unit=\"{unit}\" creationDate=\"{Time(to)}\" startDate=\"{Time(from)}\" endDate=\"{Time(to)}\" value=\"{value}\"/>";
        }

        string Quantity(string type, DateTime from, DateTime to, double value, string unit, string source) =>
            Record("HKQuantityTypeIdentifier" + type, from, to, value.ToString("0.##", CultureInfo.InvariantCulture), unit, source);

        Line("<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<!DOCTYPE HealthData [\n<!ELEMENT HealthData ANY>\n]>\n<HealthData locale=\"de_DE\">");
        Line($" <ExportDate value=\"{Time(first.AddDays(days))}\"/>");
        for (var d = 0; d < days; d++)
        {
            var day = first.AddDays(d);
            for (var i = 0; i < 80; i++) Line(Quantity("StepCount", day.AddHours(7).AddMinutes(i * 10), day.AddHours(7).AddMinutes(i * 10 + 8), random.Next(5, 300), "count", Watch));
            for (var i = 0; i < 60; i++) Line(Quantity("StepCount", day.AddHours(7).AddMinutes(i * 13), day.AddHours(7).AddMinutes(i * 13 + 9), random.Next(5, 300), "count", Phone));
            for (var i = 0; i < 300; i++) Line(Quantity("HeartRate", day.AddMinutes(i * 4), day.AddMinutes(i * 4), random.Next(50, 160), "count/min", Watch));
            for (var i = 0; i < 24; i++)
                Line(Record("HKCategoryTypeIdentifierSleepAnalysis", day.AddHours(-1).AddMinutes(i * 18), day.AddHours(-1).AddMinutes(i * 18 + 18),
                    "HKCategoryValueSleepAnalysis" + (i % 7 == 0 ? "Awake" : i % 3 == 0 ? "AsleepDeep" : "AsleepCore"), "", Watch));
            Line(Quantity("BodyMass", day.AddHours(6), day.AddHours(6), 70 + random.NextDouble() * 5, "kg", Phone));
            Line(Quantity("RestingHeartRate", day, day.AddHours(23), random.Next(50, 70), "count/min", Watch));
            for (var i = 0; i < 5; i++) Line(Quantity("DietaryWater", day.AddHours(8 + i * 3), day.AddHours(8 + i * 3), 250, "mL", Phone));
            if (d % 3 == 0)
            {
                var at = day.AddHours(8);
                var (high, low) = (random.Next(105, 140), random.Next(65, 90));
                Line($" <Correlation type=\"HKCorrelationTypeIdentifierBloodPressure\" sourceName=\"{Phone}\" startDate=\"{Time(at)}\" endDate=\"{Time(at)}\">");
                Line(Quantity("BloodPressureSystolic", at, at, high, "mmHg", Phone));
                Line(Quantity("BloodPressureDiastolic", at, at, low, "mmHg", Phone));
                Line(" </Correlation>");
                Line(Quantity("BloodPressureSystolic", at, at, high, "mmHg", Phone));
                Line(Quantity("BloodPressureDiastolic", at, at, low, "mmHg", Phone));
            }
            if (d % 5 == 0)
            {
                var at = day.AddHours(18);
                Line($" <Workout workoutActivityType=\"HKWorkoutActivityTypeRunning\" duration=\"{random.Next(20, 60)}\" durationUnit=\"min\" sourceName=\"{Watch}\" startDate=\"{Time(at)}\" endDate=\"{Time(at.AddHours(1))}\">");
                Line("  <WorkoutStatistics type=\"HKQuantityTypeIdentifierDistanceWalkingRunning\" sum=\"5.2\" unit=\"km\"/>");
                Line(" </Workout>");
            }
        }
        Line("</HealthData>");
        return (records, bytes);
    }
}
