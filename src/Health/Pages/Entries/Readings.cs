using Base.Ui;

namespace Health.Entries;

/// <summary>How a value of the body is written and where it came from, for the pages of this app (Heute and the list of a kind): one place, so both read alike.</summary>
internal static class Readings
{
    /// <summary>The words of the source of a value, as a key of the texts: by hand, a file of Apple Health, or Google.</summary>
    public static string SourceKey(string source) => source switch { "apple" => "source.apple", "google" => "source.google", _ => "source.hand" };

    /// <summary>"Apple file · Watch": where a value came from, with the device or app where it is known.</summary>
    public static void Source(ref Html h, string source, string? device)
    {
        h.T(SourceKey(source));
        if (device is { Length: > 0 }) { h.Text(" · "); h.Text(device); }
    }

    /// <summary>The same as a part of a page.</summary>
    public sealed class From(string source, string? device) : IComponent
    {
        public void Write(ref Html h) => Source(ref h, source, device);
    }

    /// <summary>"Today 07:10 · by hand": when and where from, the second line of a row.</summary>
    public static IComponent Sub(EntryRow e) => new El(Tag.Span, new Moment(e.At), new Text(" · "), new From(e.Source, e.SourceName));

    /// <summary>The value in the person's number format, in the unit of its kind: <c>78,4</c>, <c>7:10</c> for sleep, <c>121/79</c> for blood pressure.</summary>
    public static void Number(ref Html h, Kind kind, decimal value, decimal? value2)
    {
        if (kind.AsClock) { h.Text(Kinds.Clock(value)); return; }
        h.Num((double)value, kind.Decimals);
        if (value2 is { } second) { h.Text("/"); h.Num((double)second, kind.Decimals); }
    }

    /// <summary>What stands where a value cannot be opened.</summary>
    public const string Unreadable = "value.unreadable";

    /// <summary>The one line of a page that says some values are not in its sums.</summary>
    public static IComponent UnreadableNote => new QuietLine(Ic.Info, new T("value.unreadable_note"));

    /// <summary>A stored number as the form takes it back: a point, no trailing zeros (<c>78.4</c>); the field accepts it in every language.</summary>
    public static string Plain(decimal v) => v.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>The value big, the unit small under it (HeutePage.css): the right end of a row, narrow enough to stay there on a phone for every kind.</summary>
    public sealed class Value(Kind kind, EntryRow e) : IComponent
    {
        public void Write(ref Html h)
        {
            h.Open(Tag.Span); h.Class("hv"u8);
            h.Open(Tag.Strong); if (e.Unreadable) h.T(Unreadable); else Number(ref h, kind, e.Value, e.Value2); h.Close(Tag.Strong);
            if (!e.Unreadable) { h.Open(Tag.Span); h.Class("hv-unit"u8); h.T(kind.UnitKey); h.Close(Tag.Span); }
            h.Close(Tag.Span);
        }
    }

    /// <summary>The blank (which never breaks a line) and the unit of the kind, after a number.</summary>
    public static void Unit(ref Html h, Kind kind)
    {
        h.Text("\u00a0");
        h.T(kind.UnitKey);
    }

    /// <summary>The square tile of a kind with its icon on the colour of the kind.</summary>
    public static IComponent Tile(Kind kind) => new Avatar { IconName = kind.Icon, Cat = kind.Cat, Square = true };
}
