using System.Globalization;
using Base.Core;
using Base.Service;
using Health.Sealing;

namespace Health.Entries;

/// <param name="Kind">The id of the kind (<see cref="Kinds"/>).</param>
/// <param name="From">The first local day (yyyy-MM-dd) to include; left out: from the start.</param>
/// <param name="To">The last local day (yyyy-MM-dd) to include; left out: up to the newest.</param>
/// <param name="After">The cursor of the previous page (its <c>next</c>); null, or a text that is no cursor, is the start of the list.</param>
/// <param name="Limit">How many entries at most; kept between 1 and <see cref="PageRequest.MaxLimit"/>.</param>
public sealed record EntryQuery(string Kind, string? From = null, string? To = null, string? After = null, int Limit = PageRequest.DefaultLimit);

/// <summary>
/// The entries of one kind of the person in a range of days, newest first, one bounded page by cursor (LIST-01): the rows after the last one seen, one more than asked, so the page knows whether there is a next one. Never a count. The cursor holds
/// the moment and the id, so no row is missed or shown twice. The statement names the owner and leaves out the bin (DATA-03). A kind that is not in the catalogue, and a day that is no date, are errors, not an empty list.
/// </summary>
[Tool(Main = true)]
public sealed class ListEntries(RowSeal seal) : Service<EntryQuery, Page<EntryRow>>
{
    public override ServiceInfo Info => new(Op.Read, Perms.Read);

    protected override Error? Validate(EntryQuery input)
    {
        if (Kinds.Find(input.Kind) is null) return Error.Invalid("invalid", "This kind does not exist.");
        return Day(input.From) is null && !string.IsNullOrWhiteSpace(input.From) || Day(input.To) is null && !string.IsNullOrWhiteSpace(input.To) ? Error.Invalid("invalid", "A day is written yyyy-MM-dd.") : null;
    }

    protected override async ValueTask<Result<Page<EntryRow>>> Run(Call<EntryQuery> c)
    {
        var limit = Math.Clamp(c.In.Limit, 1, PageRequest.MaxLimit);       // a limit is never trusted (LIST-01)
        var first = !TryAfter(c.In.After, out var at, out var id);
        var rows = await c.Sql.QueryAsync($"select {EntryColumns.List} from entries e where user_id = $1 and kind = $2 and deleted_at is null and {DayRule.Counts("e")} and ($3::boolean or (at, id) < ($4::timestamptz, $5::uuid)) and ($7::date is null or day >= $7::date) and ($8::date is null or day <= $8::date) order by at desc, id desc limit $6",
            EntryColumns.Row(seal, c.UserId), c.Ct, c.UserId, c.In.Kind, first, at, id, limit + 1, Day(c.In.From), Day(c.In.To));
        seal.Report(rows.Count(r => r.Unreadable));
        return Page<EntryRow>.From(rows, limit, r => Cursor.Encode(r.At.UtcTicks.ToString(CultureInfo.InvariantCulture), r.Id.ToString("N")));
    }

    private static DateOnly? Day(string? text) =>
        DateOnly.TryParseExact((text ?? "").Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;

    private static bool TryAfter(string? after, out DateTimeOffset at, out Guid id)
    {
        (at, id) = (DateTimeOffset.UnixEpoch, Guid.Empty);
        if (!Cursor.TryDecode(after, 2, out var parts) || !long.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var ticks) || !Guid.TryParseExact(parts[1], "N", out id)) return false;
        if (ticks > DateTimeOffset.MaxValue.UtcTicks) return false;
        at = new DateTimeOffset(ticks, TimeSpan.Zero);
        return true;
    }
}
