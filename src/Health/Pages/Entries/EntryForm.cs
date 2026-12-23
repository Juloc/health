using Base.Ui;

namespace Health.Entries;

/// <summary>What the dialogs "New value" and "Change value" show, written once so both read alike: the value, the lower value (blood pressure only), the day and the time side by side and the note; a new value also offers the way to "New training".</summary>
internal static class EntryForm
{
    /// <summary>
    /// The fields. For a new value (<paramref name="kind"/> null) the kind is chosen in the form, so the lower value shows only while blood pressure is chosen (<see cref="ShownWhen"/>, no script) and is not required by the browser, which would block
    /// a hidden field; the server asks for it. For a change the kind is fixed and the lower value stands only for blood pressure. The cursor starts in the value.
    /// </summary>
    public static IEnumerable<IComponent> Fields(FormState f, Kind? kind, string start, string date, string time, string value = "", string value2 = "", string note = "")
    {
        if (kind is null)
        {
            yield return new ChoiceTiles("kind", "entry.field.kind", f, [.. Kinds.All.Select(k => new Tile(k.Key, k.NameKey) { Icon = k.Icon, Cat = k.Cat })], start);
            // training is not a value of the body and has its own dialog: a link there, beside the choice of the kinds
            yield return new LinkButton("/training/new?return=%2F", "workout.instead", ButtonKind.Quiet) { IconName = Ic.Activity, Dialog = true };
        }
        var two = kind?.HasTwo == true;
        yield return new FormControl("value", two ? "entry.field.value_upper" : "entry.field.value", f, maxLength: 12, start: value).Required().Autofocus().Hints("off", "decimal");
        // the hint under the value speaks only of the chosen kind: sleep may be typed as 7:10, blood pressure asks for the upper value here
        if (kind is null)
        {
            yield return new ShownWhen(f, "kind", [Kinds.Sleep], Hint("entry.hint.sleep"));
            yield return new ShownWhen(f, "kind", [Kinds.BloodPressure], Hint("entry.hint.bp"));
        }
        else if (kind.AsClock) yield return Hint("entry.hint.sleep");
        else if (two) yield return Hint("entry.hint.bp");
        if (kind is null) yield return new ShownWhen(f, "kind", [Kinds.BloodPressure], new FormControl("value2", "entry.field.value2", f, maxLength: 12).Hints("off", "numeric"));
        else if (two) yield return new FormControl("value2", "entry.field.value2", f, maxLength: 12, start: value2).Required().Hints("off", "numeric");
        yield return new FieldPair(new FormControl("date", "entry.field.date", f, ControlKind.Date, start: date).Required(),
            new FormControl("time", "entry.field.time", f, ControlKind.Time, start: time).Required());
        yield return new FormControl("note", "entry.field.note", f, ControlKind.Multiline, maxLength: EntryInput.NoteMax, start: note).Hint("entry.field.note_hint");
    }

    private static IComponent Hint(string key) => new QuietLine(Ic.Info, new T(key));
}
