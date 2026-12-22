using System.Globalization;
using Base.Ui;

namespace Health.Medicines;

/// <summary>The words of a medicine and of its intakes, written once for the page and for the card of Heute.</summary>
internal static class MedicineText
{
    /// <summary>"Daily" or "Mo, We".</summary>
    public static string Days(in Html h, int[] days)
    {
        if (days.Length == 7) return h.Plain("routine.daily");
        var names = new string[days.Length];
        for (var i = 0; i < days.Length; i++) names[i] = h.Plain("wdays." + days[i].ToString(CultureInfo.InvariantCulture));
        return string.Join(", ", names);
    }
}

/// <summary>The second line of a medicine in the list: dose, times, days and whether it is paused.</summary>
internal sealed class MedicineLine(MedicationView medicine) : IComponent
{
    public void Write(ref Html h)
    {
        var parts = new List<string>(4);
        if (medicine.Dose.Length > 0) parts.Add(medicine.Dose);
        parts.Add(string.Join(", ", medicine.Times));
        parts.Add(MedicineText.Days(h, medicine.Days));
        if (!medicine.Active) parts.Add(h.Plain("medicine.paused"));
        h.Text(string.Join(" · ", parts));
    }
}
