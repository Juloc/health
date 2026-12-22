using System.Text.Json;
using Base.Core;
using Base.Service;
using Base.Web.Settings;

namespace Health.Entries;

/// <summary>The kind the person chose last on "Verlauf", else the weight (a setting of the person; the id is the caller's, DATA-03).</summary>
[NoTool("only the menu's Verlauf needs it: a model names the kind itself")]
public sealed class ReadHistoryKind(SettingRules rules) : Service<None, string>
{
    public override ServiceInfo Info => new(Op.Read, Perms.Read);

    protected override async ValueTask<Result<string>> Run(Call<None> c)
    {
        var settings = await c.Sql.PersonAsync(rules, c.UserId, c.Ct);
        var key = settings.TryGetValue(HistoryPage.Setting, out var json) ? JsonSerializer.Deserialize<string>(json) : null;
        return Kinds.Find(key)?.Key ?? Kinds.Weight;
    }
}
