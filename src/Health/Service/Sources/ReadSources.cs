using Base.Core;
using Base.Service;
using Health.Entries;
using Health.Workouts;

namespace Health.Sources;

/// <summary>A value that came in: a body value or, with the kind <c>workout</c>, a training (its minutes are the value).</summary>
public sealed record Arrived(Guid Id, string Kind, string? Type, decimal Value, decimal? Value2, string Source, string? Device, DateTimeOffset At);

/// <summary>One run of an import as a line of the list. <see cref="Count"/> is what was taken.</summary>
public sealed record ImportLine(Guid Id, string State, string? Error, DateTimeOffset StartedAt, DateTimeOffset? TakenAt, DateOnly? From, DateOnly? To, int Count);

/// <summary>The newest values that came in, the last trainings (newest first) and the last imports (newest first, the dropped ones left out).</summary>
public sealed record SourcesView(IReadOnlyList<Arrived> Recent, IReadOnlyList<Workout> Trainings, IReadOnlyList<ImportLine> Imports);

/// <summary>What the page of the sources shows beside the newest value of each kind (<see cref="ReadToday"/>). Three statements, each names the owner (DATA-03).</summary>
[NoTool("the lists of one page; the values are read with list_entries and list_workouts")]
public sealed class ReadSources : Service<None, SourcesView>
{
    public const int Shown = 10, Trainings = 7, Imports = 3;

    public override ServiceInfo Info => new(Op.Read, Perms.Read);

    protected override async ValueTask<Result<SourcesView>> Run(Call<None> c)
    {
        var recent = await c.Sql.QueryAsync($"""
            select * from (
              (select id, kind, null::text, value, value2, source, source_name, at, created_at from entries where user_id = $1 and deleted_at is null order by created_at desc, at desc limit {Shown})
              union all
              (select id, 'workout', type, minutes::numeric, null::numeric, source, source_name, started_at, created_at from workouts where user_id = $1 and deleted_at is null order by created_at desc, started_at desc limit {Shown})
            ) x order by 9 desc, 8 desc limit {Shown}
            """, static r => new Arrived(r.GetGuid(0), r.GetString(1), r.IsDBNull(2) ? null : r.GetString(2), r.GetDecimal(3), r.IsDBNull(4) ? null : r.GetDecimal(4), r.GetString(5), r.IsDBNull(6) ? null : r.GetString(6), r.GetFieldValue<DateTimeOffset>(7)),
            c.Ct, c.UserId);
        var trainings = await c.Sql.QueryAsync($"select {WorkoutColumns.List} from workouts where user_id = $1 and deleted_at is null order by started_at desc limit {Trainings}", WorkoutColumns.Row, c.Ct, c.UserId);
        var imports = await c.Sql.QueryAsync($"""
            select id, state, error, started_at, taken_at, from_day, to_day, coalesce((select sum(v::int) from jsonb_each_text(counts) as t(k, v)), 0)::int
            from imports where user_id = $1 and state <> 'cancelled' order by started_at desc, id desc limit {Imports}
            """, static r => new ImportLine(r.GetGuid(0), r.GetString(1), r.IsDBNull(2) ? null : r.GetString(2), r.GetFieldValue<DateTimeOffset>(3), r.IsDBNull(4) ? null : r.GetFieldValue<DateTimeOffset>(4),
                r.IsDBNull(5) ? null : r.GetFieldValue<DateOnly>(5), r.IsDBNull(6) ? null : r.GetFieldValue<DateOnly>(6), r.GetInt32(7)), c.Ct, c.UserId);
        return new SourcesView(recent, trainings, imports);
    }
}
