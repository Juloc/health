using System.Globalization;
using Base.Ui;

namespace Health.Workouts;

/// <summary>Training in words and as a ring, for the pages of this app.</summary>
internal static class WorkoutText
{
    /// <summary>"45 min".</summary>
    public static void Minutes(ref Html h, int minutes)
    {
        h.Num(minutes);
        h.Text("\u00a0");
        h.T("workout.unit.min");
    }

    /// <summary>"5,2 km" in the person's number format.</summary>
    public static void Distance(ref Html h, int metres)
    {
        h.Text(ChartMath.Format(Math.Round(metres / 1000.0, 2), h.Texts.Language));
        h.Text("\u00a0");
        h.T("workout.unit.km");
    }

    /// <summary>The minutes of the week inside a ring that fills towards the goal; it turns to the colour of done when the goal is reached.</summary>
    public sealed class Dial(int week, int goal) : IComponent
    {
        public void Write(ref Html h) =>
            new Ring(week, goal)
            {
                State = week >= goal ? "ok" : "",
                Text = week.ToString(CultureInfo.InvariantCulture),
                Label = h.Plain("nav.training") + ": " + week.ToString(CultureInfo.InvariantCulture) + "\u00a0" + h.Plain("workout.unit.min"),
            }.Write(ref h);
    }

    /// <summary>"Training this week · of 30 min": what stands under the ring.</summary>
    public sealed class Under(int goal) : IComponent
    {
        public void Write(ref Html h)
        {
            h.T("workout.ring");
            h.Text(" · ");
            h.T("goal.ring.at_least", ("value", goal.ToString(CultureInfo.InvariantCulture) + "\u00a0" + h.Plain("workout.unit.min")));
        }
    }

    public sealed class Total(int minutes) : IComponent
    {
        public void Write(ref Html h) => Minutes(ref h, minutes);
    }
}
