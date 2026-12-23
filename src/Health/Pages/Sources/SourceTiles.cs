using Base.Ui;
using Health.Entries;
using Health.Workouts;

namespace Health.Sources;

/// <summary>One kind as "Quellen" shows it: a tile on a wide screen, a row on a phone.</summary>
internal sealed record SourceTile(string Key, string NameKey, string Href, string Icon, int Cat, string Value, string Sub, Badge? Badge, IReadOnlyList<double>? Spark);

/// <summary>The eight kinds with the newest value of each, when and where from and a small line of the last ones, written once for the tiles and the rows. A kind leads to its page.</summary>
internal static class SourceTiles
{
    /// <summary>A kind without a value says "comes with Google" when the app offers Google, the person has not connected it and Google brings that kind.</summary>
    public static bool Waits(string key, bool offered, bool connected) => offered && !connected && GoogleKinds.All.Contains(key);

    private static List<SourceTile> Of(in Html h, IReadOnlyList<KindToday> values, IReadOnlyList<Workout> trainings, GoogleStatus? google)
    {
        var all = new List<SourceTile>(Shapes.Order.Count);
        foreach (var key in Shapes.Order)
        {
            var kind = Kinds.Find(key);
            var (name, href, icon, cat) = kind is null ? ("nav.training", "/training", "flame", 3) : (kind.NameKey, "/kind/" + kind.Key, kind.Icon, kind.Cat);
            var none = new SourceTile(key, name, href, icon, cat, "–", h.Plain("sources.no_value"), null, null);
            if (Waits(key, google is not null, google?.State == GoogleStatus.Connected))
                none = none with { Sub = h.Plain("sources.comes_google"), Badge = new Badge("sources.waiting", BadgeKind.No) { IconName = Ic.Clock } };
            if (kind is null)
            {
                all.Add(trainings.Count == 0 ? none : none with
                {
                    Value = trainings[0].Unreadable ? h.Plain(Readings.Unreadable) : SourceText.Value(h, key, trainings[0].Minutes, null), Sub = h.StampText(trainings[0].At), Badge = SourceText.Source(trainings[0].Source),
                    Spark = Shapes.Close([.. trainings.Reverse().Where(t => !t.Unreadable).Select(t => (double)t.Minutes)]),
                });
                continue;
            }
            var mine = values.FirstOrDefault(v => v.Kind.Key == key);
            all.Add(mine is null ? none : none with
            {
                Value = mine.Latest.Unreadable ? h.Plain(Readings.Unreadable) : SourceText.Value(h, key, mine.Latest.Value, mine.Latest.Value2), Sub = h.StampText(mine.Latest.At), Badge = SourceText.Source(mine.Latest.Source),
                Spark = mine.Recent.Count == 0 ? null : Shapes.Close(mine.Recent),
            });
        }
        return all;
    }

    /// <summary>The tiles, on a wide screen.</summary>
    public sealed class Strip(IReadOnlyList<KindToday> values, IReadOnlyList<Workout> trainings, GoogleStatus? google) : IComponent
    {
        public void Write(ref Html h) =>
            new NumberStrip("sources.values", [.. Of(h, values, trainings, google).Select(t => new NumberBox(t.Icon, t.Value, t.NameKey, t.Href) { ShowIcon = true, Cat = t.Cat, Sub = t.Sub, Badge = t.Badge, Spark = t.Spark })])
            { Many = true, Raised = true }.Write(ref h);
    }

    /// <summary>The same as one card with a line per kind, on a phone.</summary>
    public sealed class Rows(IReadOnlyList<KindToday> values, IReadOnlyList<Workout> trainings, GoogleStatus? google) : IComponent
    {
        public void Write(ref Html h)
        {
            var rows = new List<IComponent>(Shapes.Order.Count);
            foreach (var t in Of(h, values, trainings, google))
                rows.Add(new ListRow(new Lead(t.Icon, "cat-" + t.Cat + " cat-soft"), new Text(h.Plain(t.NameKey) + " · " + t.Value), new Text(t.Sub), t.Badge is { } badge ? [badge] : []) { Href = t.Href });
            new Card("sources.your_values", new RowList(rows) { Variant = ListVariant.Rows }) { Flush = true }.Write(ref h);
        }
    }
}
