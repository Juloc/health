using System.Globalization;
using Base.Core;
using Base.Service;

namespace Health.Entries;

/// <param name="Kind">The key of the kind (<see cref="Kinds"/>).</param>
/// <param name="After">The cursor of the previous page (its <c>next</c>); null, or a text that is no cursor, is the start of the list.</param>
/// <param name="Limit">How many entries at most; kept between 1 and <see cref="PageRequest.MaxLimit"/>.</param>
public sealed record KindQuery(string Kind, string? After = null, int Limit = PageRequest.DefaultLimit);

/// <summary>
/// The entries of one kind of the person, newest first, one bounded page by cursor (LIST-01): the rows after the last one seen, one more than asked, so the page knows whether there is a next one. Never a count. The cursor holds the moment and the id,
/// so no row is missed or shown twice. The statement names the owner (DATA-03). A kind that is not in the catalogue is an error, not an empty list.
/// </summary>
[NoTool("health's tools are a later slice")]
public sealed class ReadKindEntries : Service<KindQuery, Page<EntryRow>>
{
    public override ServiceInfo Info => new(Op.Read, Perms.Read);

    protected override Error? Validate(KindQuery input) => Kinds.Find(input.Kind) is null ? Error.Invalid("invalid", "This kind does not exist.") : null;

    protected override async ValueTask<Result<Page<EntryRow>>> Run(Call<KindQuery> c)
    {
        var limit = Math.Clamp(c.In.Limit, 1, PageRequest.MaxLimit);       // a limit is never trusted (LIST-01)
        var first = !TryAfter(c.In.After, out var at, out var id);
        var rows = await c.Sql.QueryAsync($"select {EntryColumns.List} from entries where user_id = $1 and kind = $2 and ($3::boolean or (at, id) < ($4::timestamptz, $5::uuid)) order by at desc, id desc limit $6",
            EntryColumns.Row, c.Ct, c.UserId, c.In.Kind, first, at, id, limit + 1);
        return Page<EntryRow>.From(rows, limit, r => Cursor.Encode(r.At.UtcTicks.ToString(CultureInfo.InvariantCulture), r.Id.ToString("N")));
    }

    private static bool TryAfter(string? after, out DateTimeOffset at, out Guid id)
    {
        (at, id) = (DateTimeOffset.UnixEpoch, Guid.Empty);
        if (!Cursor.TryDecode(after, 2, out var parts) || !long.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var ticks) || !Guid.TryParseExact(parts[1], "N", out id)) return false;
        if (ticks > DateTimeOffset.MaxValue.UtcTicks) return false;
        at = new DateTimeOffset(ticks, TimeSpan.Zero);
        return true;
    }
}
