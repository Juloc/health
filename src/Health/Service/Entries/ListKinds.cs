using Base.Core;
using Base.Service;

namespace Health.Entries;

/// <summary>One kind as a tool shows it: the id to give to the other tools, the unit, how many places it keeps, the allowed range, and whether it takes a second (lower) value.</summary>
public sealed record KindInfo(string Id, string Unit, int Decimals, decimal Min, decimal Max, bool HasSecondValue, decimal? Min2, decimal? Max2);

/// <summary>The kinds of body value the person can record: the fixed catalogue of the code (<see cref="Kinds"/>). Nothing of a person is read, so no statement names an owner.</summary>
[Tool]
public sealed class ListKinds : Service<None, IReadOnlyList<KindInfo>>
{
    public override ServiceInfo Info => new(Op.Read, Perms.Read);

    protected override ValueTask<Result<IReadOnlyList<KindInfo>>> Run(Call<None> c)
    {
        IReadOnlyList<KindInfo> list = [.. Kinds.All.Select(k => new KindInfo(k.Key, k.Unit, k.Decimals, k.Min, k.Max, k.HasTwo, k.Min2, k.Max2))];
        return ValueTask.FromResult<Result<IReadOnlyList<KindInfo>>>(list);
    }
}
