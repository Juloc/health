using System.Globalization;
using Base.Ui;

namespace Health.Routines;

/// <summary>The second line of a routine: its weekdays ("Mo, We, Fr", "Daily") or how often a week; with <c>done</c> the count of this week ("1 of 3 this week"); a paused one says so. Written once, for a list row and for the tick cell of Heute.</summary>
internal sealed class RoutineText(int[] days, int? perWeek, bool active = true, int? done = null) : IComponent
{
    public void Write(ref Html h) => h.Text(Plain(h, days, perWeek, active, done));

    public static string Plain(in Html h, int[] days, int? perWeek, bool active = true, int? done = null)
    {
        static string N(int n) => n.ToString(CultureInfo.InvariantCulture);
        string text;
        if (perWeek is { } times)
            text = done is { } count
                ? h.Plain("routine.week_count").Replace("{done}", N(count)).Replace("{of}", N(times))
                : h.Plain("routine.times").Replace("{n}", N(times));
        else if (days.Length == 7) text = h.Plain("routine.daily");
        else
        {
            var names = new string[days.Length];
            for (var i = 0; i < days.Length; i++) names[i] = h.Plain("wdays." + N(days[i]));
            text = string.Join(", ", names);
        }
        return active ? text : text + " · " + h.Plain("routine.paused");
    }
}
