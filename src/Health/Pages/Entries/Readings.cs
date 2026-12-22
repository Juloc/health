using Base.Ui;

namespace Health.Entries;

/// <summary>How a value of the body is written and where it came from, for the pages of this app (Heute and the list of a kind): one place, so both read alike.</summary>
internal static class Readings
{
    /// <summary>The words of the source of an entry, as a key of the texts: by hand, an import, or an account.</summary>
    public static string SourceKey(string source)
    {
        if (source == "hand") return "source.hand";
        if (source.StartsWith("import", StringComparison.Ordinal)) return "source.import";
        return "source.account";
    }

    /// <summary>"Today 07:10 · by hand": when and where from, the second line of a row.</summary>
    public static IComponent Sub(EntryRow e) => new El(Tag.Span, new Moment(e.At), new Text(" · "), new T(SourceKey(e.Source)));

    /// <summary>The value in the person's number format, in the unit of its kind: <c>78,4</c>, <c>7:10</c> for sleep, <c>121/79</c> for blood pressure.</summary>
    public static void Number(ref Html h, Kind kind, decimal value, decimal? value2)
    {
        if (kind.AsClock) { h.Text(Kinds.Clock(value)); return; }
        h.Num((double)value, kind.Decimals);
        if (value2 is { } second) { h.Text("/"); h.Num((double)second, kind.Decimals); }
    }

    /// <summary>A stored number as the form takes it back: a point, no trailing zeros (<c>78.4</c>); the field accepts it in every language.</summary>
    public static string Plain(decimal v) => v.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>The value with its unit after a blank that never breaks (<c>81,2 kg</c>): the right side of a row.</summary>
    public sealed class Value(Kind kind, EntryRow e) : IComponent
    {
        public void Write(ref Html h)
        {
            h.Open(Tag.Strong);
            Number(ref h, kind, e.Value, e.Value2);
            Unit(ref h, kind);
            h.Close(Tag.Strong);
        }
    }

    /// <summary>The blank (which never breaks a line) and the unit of the kind, after a number.</summary>
    public static void Unit(ref Html h, Kind kind)
    {
        h.Text("\u00a0");
        h.T(kind.UnitKey);
    }

    /// <summary>The round-cornered tile of a kind in the colour of the kind (the kit's <c>cat-mark</c> in <c>cat-n</c>), with its icon.</summary>
    public static IComponent Tile(Kind kind) => new El(Tag.Span, new Icon(kind.Icon)).Class("cat-mark").Class("cat-" + kind.Cat.ToString(System.Globalization.CultureInfo.InvariantCulture)).Class("cat-soft");
}
