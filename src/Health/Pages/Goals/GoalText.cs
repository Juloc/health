using Base.Ui;
using Health.Entries;

namespace Health.Goals;

/// <summary>A goal in words and as a ring, for the pages of this app. A number is written the way the chart writes it, in the person's language.</summary>
internal static class GoalText
{
    private static string Number(in Html h, Kind kind, decimal value) => kind.AsClock ? Kinds.Clock(value) : ChartMath.Format((double)value, h.Texts.Language);

    private static string Amount(in Html h, Kind kind, decimal value, decimal? value2) =>
        Number(h, kind, value) + (value2 is { } second ? "/" + Number(h, kind, second) : "") + "\u00a0" + h.Plain(kind.UnitKey);

    /// <summary>"Goal: at most 80 kg", with "per day" for steps and water.</summary>
    public sealed class Line(Kind kind, Goal goal) : IComponent
    {
        public void Write(ref Html h) => h.T("goal." + goal.Direction + (kind.PerDay ? ".day" : ""), ("value", goal.Unreadable ? h.Plain(Readings.Unreadable) : Amount(h, kind, goal.Target, goal.Target2)));
    }

    /// <summary>Today's sum inside a ring that fills towards the goal; only "at least" turns to the colour of done when it is reached.</summary>
    public sealed class Dial(Kind kind, GoalToday goal) : IComponent
    {
        public void Write(ref Html h)
        {
            if (goal.Unreadable) { h.T(Readings.Unreadable); return; }
            var today = goal.Today ?? 0m;
            var scale = kind.Decimals == 0 ? 1m : 10m;       // the ring takes whole numbers: water counts in tenths
            var sum = Number(h, kind, today);
            new Ring((int)Math.Round(today * scale), (int)Math.Round(goal.Target * scale))
            {
                State = goal.Direction == Directions.AtLeast && today >= goal.Target ? "ok" : "",
                Text = sum,
                Label = h.Plain(kind.NameKey) + ": " + sum + "\u00a0" + h.Plain(kind.UnitKey),
            }.Write(ref h);
        }
    }

    /// <summary>"Steps · of 8,000 steps": what stands under a ring.</summary>
    public sealed class Under(Kind kind, GoalToday goal) : IComponent
    {
        public void Write(ref Html h)
        {
            h.T(kind.NameKey);
            if (goal.Unreadable) return;
            h.Text(" · ");
            h.T("goal.ring." + goal.Direction, ("value", Amount(h, kind, goal.Target, null)));
        }
    }
}
