using Base.Core;
using Base.Service;
using Health.Entries;

namespace Health.Sources;

/// <summary>Where the person's values come from by themselves. Never the account.</summary>
/// <param name="Connected">Whether Google Health is connected.</param>
/// <param name="State"><c>none</c>, <c>connected</c> or <c>needs_reconnect</c>.</param>
/// <param name="Kinds">What is fetched when connected.</param>
/// <param name="LastRun">When it was last fetched.</param>
/// <param name="LastError">The code of what went wrong last, else null.</param>
/// <param name="ReadBackTo">The oldest day read so far.</param>
/// <param name="NextRun">When it is fetched again.</param>
/// <param name="NotRead">The kinds the last fetch could not read.</param>
public sealed record SourceState(bool Connected, string State, IReadOnlyList<string> Kinds, DateTimeOffset? LastRun, string? LastError, DateOnly? ReadBackTo, DateTimeOffset? NextRun, IReadOnlyList<string> NotRead);

/// <summary>Whether Google Health is connected, what it brings and when it was last fetched. The person's own only (DATA-03); no account, no token, no value.</summary>
[Tool]
public sealed class ReadSources(TimeProvider? clock = null) : Service<None, SourceState>
{
    public override ServiceInfo Info => new(Op.Read, Perms.Read);

    protected override async ValueTask<Result<SourceState>> Run(Call<None> c)
    {
        var batch = c.Sql.Batch();
        var read = GoogleState.Read(batch, c.UserId, null, (clock ?? TimeProvider.System).GetUtcNow());
        await batch.RunAsync(c.Ct);
        var google = read();
        var connected = google.State == GoogleStatus.Connected;
        return new SourceState(connected, google.State, connected ? google.Kinds : [], google.LastRunAt, google.LastError, google.BackTo, google.NextRunAt, connected ? google.Failed : []);
    }
}
