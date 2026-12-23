using Base.Accounts;
using Base.Core;
using Base.Data;

namespace Health.Sources;

/// <summary>The app's own row of a person's Google connection: read for the card and the tool, and set when the connection begins. The account and its tokens are the base's and are never read here (DATA-03: every statement names the owner).</summary>
internal static class GoogleState
{
    public const string Provider = "google";

    /// <summary>The runs the card lists.</summary>
    public const int RunsShown = 3;

    /// <summary>What a disconnect moved to the bin can be brought back this long (as long as the bin keeps it).</summary>
    public static readonly TimeSpan Restorable = Bin.Keep;

    private sealed record Sync(string[] Kinds, DateOnly? FirstDay, DateOnly? BackTo, DateTimeOffset? LastRunAt, string? LastError, DateTimeOffset NextRunAt, DateTimeOffset? BinnedAt);

    /// <summary>
    /// The person's connection as they may see it: its statements go into <paramref name="batch"/> (one trip with whatever else is in it), and the answer is read after the batch ran. <paramref name="sessionHash"/>: the session that asks, for a
    /// connect that waits to be finished (none for a tool).
    /// </summary>
    public static Func<GoogleStatus> Read(SqlBatch batch, Guid person, string? sessionHash, DateTimeOffset now)
    {
        var account = batch.Add(OutsideStore.ViewSql, OutsideStore.ReadView, person, Provider);
        var sync = batch.Add("select kinds, first_day, back_to, last_run_at, last_error, next_run_at, binned_at from google_sync where user_id = $1",
            static r => new Sync(r.GetFieldValue<string[]>(0), r.IsDBNull(1) ? null : r.GetFieldValue<DateOnly>(1), r.IsDBNull(2) ? null : r.GetFieldValue<DateOnly>(2), r.IsDBNull(3) ? null : r.GetFieldValue<DateTimeOffset>(3),
                r.IsDBNull(4) ? null : r.GetString(4), r.GetFieldValue<DateTimeOffset>(5), r.IsDBNull(6) ? null : r.GetFieldValue<DateTimeOffset>(6)), person);
        var runs = batch.Add($"select at, added, changed, removed, kinds, error from google_runs where user_id = $1 order by at desc, id desc limit {RunsShown}",
            static r => new GoogleRunLine(r.GetFieldValue<DateTimeOffset>(0), r.GetInt32(1), r.GetInt32(2), r.GetInt32(3), r.GetFieldValue<string[]>(4), r.IsDBNull(5) ? null : r.GetString(5)), person);
        var flow = batch.Add("select 1 from outside_flows where user_id = $1 and provider = $2 and session_hash = $3 and code_sealed is not null and expires_at > $4", static _ => 1, person, Provider, sessionHash ?? "", now);
        return () =>
        {
            var view = account.Items.Count > 0 ? account.Items[0] : null;
            var row = sync.Items.Count > 0 ? sync.Items[0] : null;
            var state = view is null ? GoogleStatus.None : view.State == GoogleStatus.Connected ? GoogleStatus.Connected : GoogleStatus.NeedsReconnect;
            var end = view?.Label is { Length: > 0 } label ? label[Math.Max(0, label.Length - 4)..] : null;
            return new GoogleStatus(state, end, view?.HubClient ?? false, flow.Items.Count > 0, row?.Kinds ?? [.. GoogleKinds.All], row?.FirstDay, row?.BackTo, row?.LastRunAt, row?.LastError,
                state == GoogleStatus.Connected ? row?.NextRunAt ?? now : null, [.. runs.Items], row?.BinnedAt is { } binned && binned > now - Restorable);
        };
    }

    /// <summary>
    /// After a connect was finished: the person's row is there, due now, with the error and the notification of an earlier connection forgotten. A connect of another account reads the first year again.
    /// </summary>
    public static Task ConnectedAsync(Npgsql.NpgsqlDataSource db, Guid person, bool otherAccount, DateTimeOffset now, CancellationToken ct) => db.ExecAsync("""
        insert into google_sync (user_id, next_run_at) values ($1, $2)
        on conflict (user_id) do update set next_run_at = $2, lease = null, lease_until = null, last_error = null, fail_streak = 0, told_reconnect = false,
            first_day = case when $3 then null else google_sync.first_day end, back_to = case when $3 then null else google_sync.back_to end, last_ok_at = case when $3 then null else google_sync.last_ok_at end
        """, ct, person, now, otherAccount);

    /// <summary>A connect that did not happen, with the code the card says (the person never set up the app "Google Health").</summary>
    public static Task NoteAsync(Npgsql.NpgsqlDataSource db, Guid person, string code, DateTimeOffset now, CancellationToken ct) => db.ExecAsync("""
        insert into google_sync (user_id, next_run_at, last_error) values ($1, $2, $3)
        on conflict (user_id) do update set last_error = $3
        """, ct, person, now, code);
}
