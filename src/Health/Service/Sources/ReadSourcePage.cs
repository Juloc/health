using Base.Accounts;
using Base.Core;
using Base.Service;
using Base.Web;
using Health.Entries;
using Health.Sealing;
using Health.Workouts;

namespace Health.Sources;

/// <summary>A value that came in: a body value or, with the kind <c>workout</c>, a training (its minutes are the value). One that cannot be opened says so; its value is then no number at all.</summary>
public sealed record Arrived(Guid Id, string Kind, string? Type, decimal Value, decimal? Value2, string Source, string? Device, DateTimeOffset At)
{
    public bool Unreadable { get; init; }
}

/// <summary>One run of an import as a line of the list. <see cref="Count"/> is what was taken.</summary>
public sealed record ImportLine(Guid Id, string State, string? Error, DateTimeOffset StartedAt, DateTimeOffset? TakenAt, DateOnly? From, DateOnly? To, int Count);

/// <summary>The newest values that came in, the last trainings (newest first) and the last imports (newest first, the dropped ones left out).</summary>
public sealed record SourcesView(IReadOnlyList<Arrived> Recent, IReadOnlyList<Workout> Trainings, IReadOnlyList<ImportLine> Imports)
{
    /// <summary>The person's Google connection; null when the app names no such provider.</summary>
    public GoogleStatus? Google { get; init; }
}

/// <summary>What the page of the sources shows beside the newest value of each kind (<see cref="ReadToday"/>): the three lists and the Google connection in one trip, each statement names the owner (DATA-03).</summary>
[NoTool("the lists of one page; the values are read with list_entries and list_workouts")]
public sealed class ReadSourcePage(RowSeal seal, OutsideRegistry outside, TimeProvider? clock = null) : Service<None, SourcesView>
{
    public const int Shown = 10, Trainings = 7, Imports = 3;

    public override ServiceInfo Info => new(Op.Read, Perms.Read);

    protected override async ValueTask<Result<SourcesView>> Run(Call<None> c)
    {
        var person = c.UserId;
        var batch = c.Sql.Batch();
        var recent = batch.Add($"""
            select * from (
              (select id, kind, null::text as type, value, value2, null::int as distance, source, source_name, at, created_at, sealed from entries where user_id = $1 and deleted_at is null order by created_at desc, at desc limit {Shown})
              union all
              (select id, 'workout', type, minutes::numeric, null::numeric, distance_m, source, source_name, started_at, created_at, sealed from workouts where user_id = $1 and deleted_at is null order by created_at desc, started_at desc limit {Shown})
            ) x order by created_at desc, at desc limit {Shown}
            """, r =>
        {
            var (id, kind) = (r.GetGuid(0), r.GetString(1));
            var type = r.IsDBNull(2) ? null : r.GetString(2);
            var (value, value2, device, readable) = (0m, (decimal?)null, (string?)null, true);
            if (kind == Health.Import.Item.Workout)
            {
                var part = seal.Read(r, 10, Bindings.Workout(person, id), static r => new WorkoutPart((int)r.GetDecimal(3), Source: r.IsDBNull(7) ? null : r.GetString(7)));
                (value, device, readable) = (part?.Minutes ?? 0, part?.Source, part is not null);
            }
            else
            {
                var part = seal.Read(r, 10, Bindings.Entry(person, id), static r => new EntryPart(r.GetDecimal(3), r.IsDBNull(4) ? null : r.GetDecimal(4), Source: r.IsDBNull(7) ? null : r.GetString(7)));
                (value, value2, device, readable) = (part?.Value ?? 0, part?.Value2, part?.Source, part is not null);
            }
            return new Arrived(id, kind, type, value, value2, r.GetString(6), device, r.GetFieldValue<DateTimeOffset>(8)) { Unreadable = !readable };
        }, person);
        var trainings = batch.Add($"select {WorkoutColumns.List} from workouts where user_id = $1 and deleted_at is null order by started_at desc limit {Trainings}", WorkoutColumns.Row(seal, person), person);
        var imports = batch.Add($"""
            select id, state, error, started_at, taken_at, from_day, to_day, coalesce((select sum(v::int) from jsonb_each_text(counts) as t(k, v)), 0)::int
            from imports where user_id = $1 and state <> 'cancelled' order by started_at desc, id desc limit {Imports}
            """, static r => new ImportLine(r.GetGuid(0), r.GetString(1), r.IsDBNull(2) ? null : r.GetString(2), r.GetFieldValue<DateTimeOffset>(3), r.IsDBNull(4) ? null : r.GetFieldValue<DateTimeOffset>(4),
                r.IsDBNull(5) ? null : r.GetFieldValue<DateOnly>(5), r.IsDBNull(6) ? null : r.GetFieldValue<DateOnly>(6), r.GetInt32(7)), person);
        var google = outside.Find(GoogleState.Provider) is null ? null : GoogleState.Read(batch, person, OutsideRules.SessionHash(c.Caller.SessionId), (clock ?? TimeProvider.System).GetUtcNow());
        await batch.RunAsync(c.Ct);
        seal.Report(recent.Items.Count(a => a.Unreadable) + trainings.Items.Count(w => w.Unreadable));
        return new SourcesView(recent.Items, trainings.Items, imports.Items) { Google = google?.Invoke() };
    }
}
