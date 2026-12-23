using Base.Ui;
using Health.Entries;
using Health.Workouts;

namespace Health.Sources;

/// <summary>The eight kinds as tiles: the newest value of each, when, where from and a small line of the last ones. A tile leads to the kind's page.</summary>
internal sealed class SourceTiles(IReadOnlyList<KindToday> values, IReadOnlyList<Workout> trainings) : IComponent
{
    public void Write(ref Html h)
    {
        var boxes = new List<NumberBox>(Kinds.All.Count + 1);
        foreach (var kind in Kinds.All)
        {
            var mine = values.FirstOrDefault(v => v.Kind.Key == kind.Key);
            boxes.Add(mine is null
                ? new NumberBox(kind.Icon, "–", kind.NameKey, "/kind/" + kind.Key) { ShowIcon = true, Sub = h.Plain("sources.no_value") }
                : new NumberBox(kind.Icon, mine.Latest.Unreadable ? h.Plain(Readings.Unreadable) : SourceText.Value(h, kind.Key, mine.Latest.Value, mine.Latest.Value2), kind.NameKey, "/kind/" + kind.Key)
                {
                    ShowIcon = true, Sub = h.StampText(mine.Latest.At), Badge = SourceText.Source(mine.Latest.Source), Spark = mine.Recent.Count == 0 ? null : mine.Recent,
                });
        }
        var last = trainings.Count > 0 ? trainings[0] : null;
        boxes.Add(last is null
            ? new NumberBox(Ic.Activity, "–", "nav.training", "/training") { ShowIcon = true, Sub = h.Plain("sources.no_value") }
            : new NumberBox(Ic.Activity, last.Unreadable ? h.Plain(Readings.Unreadable) : SourceText.Value(h, "workout", last.Minutes, null), "nav.training", "/training")
            {
                ShowIcon = true, Sub = h.StampText(last.At), Badge = SourceText.Source(last.Source), Spark = [.. trainings.Reverse().Where(t => !t.Unreadable).Select(t => (double)t.Minutes)],
            });
        new NumberStrip("sources.values", [.. boxes]) { Many = true, Raised = true }.Write(ref h);
    }
}
