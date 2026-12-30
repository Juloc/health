using System.Net;
using System.Text;
using System.Text.Json;
using Base.Accounts;
using Base.Data;
using Base.Service;
using Base.Ui;
using Base.Web.Notifications;
using Npgsql;

namespace Health.Medicines;

/// <summary>
/// One round of the reminders: for every active person, each time slot of their medicines that has come at most <see cref="Late"/> ago in their own zone and is still open for at least one medicine gets ONE notification of the base. The text is fixed and
/// the address is the page: never a name, a dose or a time (docs/PLAN.md, "Privacy"). The row of <c>intake_reminders</c> is written first and is the key of "once": a restart, a second round or a second worker sends nothing twice. Whoever was off for
/// longer sends nothing old. Quiet hours are the base's.
/// </summary>
public sealed class IntakeReminderRound(NpgsqlDataSource db, Notifier notifier, Zones zones, TextCatalog texts, ILogger<IntakeReminderRound> log)
{
    public static readonly TimeSpan Late = TimeSpan.FromMinutes(60);

    public const string Kind = "medication.intake", Link = "/medikamente", TitleKey = "medicine.reminder";

    private sealed record Row(Guid Person, Medicine Medicine, string? Zone, string? Device, string? Language);

    public async Task RunAsync(DateTimeOffset now, CancellationToken ct)
    {
        var rows = await db.QueryAsync($"""
            select {MedicineColumns.Schedule}, m.user_id,
              (select value::text from person_settings s where s.user_id = m.user_id and s.key = 'zone'),
              (select value::text from person_settings s where s.user_id = m.user_id and s.key = 'zone_device'),
              (select value::text from person_settings s where s.user_id = m.user_id and s.key = 'lang')
            from medicines m join (select id as uid from users where state = 'active' and hub_ended_at is null) u on u.uid = m.user_id
            where m.deleted_at is null and m.active
            """, static r => new Row(r.GetGuid(6), MedicineColumns.Scheduled(r), Value(r, 7), Value(r, 8), Value(r, 9)), ct);

        foreach (var person in rows.GroupBy(r => r.Person))
        {
            var first = person.First();
            var zone = zones.Of(first.Zone, first.Device);
            var local = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);
            var due = new Dictionary<(DateOnly Day, int Slot), List<Guid>>();
            foreach (var day in new[] { local.AddDays(-1), local })          // a slot just before midnight is still due just after it
                foreach (var row in person.Where(r => r.Medicine.DueOn(day)))
                    foreach (var slot in row.Medicine.Times)
                    {
                        var at = Slots.Moment(day, slot, zone);
                        if (at > now || now - at > Late) continue;
                        if (!due.TryGetValue((day, slot), out var list)) due[(day, slot)] = list = [];
                        list.Add(row.Medicine.Id);
                    }
            foreach (var ((day, slot), medicines) in due)
            {
                try { await SendAsync(person.Key, day, slot, medicines, first.Language, now, ct); }
                catch (Exception e) when (e is NpgsqlException or InvalidOperationException) { log.LogWarning("A reminder of an intake failed ({Type}).", e.GetType().Name); }          // never the message
            }
        }
        await db.ExecAsync("delete from intake_reminders where sent_at < $1", ct, now.AddDays(-30));
    }

    private async Task SendAsync(Guid person, DateOnly day, int slot, List<Guid> medicines, string? language, DateTimeOffset now, CancellationToken ct)
    {
        var claimed = await db.ExecAsync("""
            insert into intake_reminders (user_id, day, slot, sent_at)
            select $1, $2::date, $3, $4 where exists (
              select 1 from medicines m where m.id = any($5) and m.user_id = $1 and m.deleted_at is null and m.active
                and not exists (select 1 from intakes i where i.medicine_id = m.id and i.day = $2::date and i.slot = $3))
            on conflict do nothing
            """, ct, person, day, (short)slot, now, medicines.ToArray());
        if (claimed != 1) return;
        try
        {
            var title = WebUtility.HtmlDecode(Encoding.UTF8.GetString(texts.For(texts.Offers(language) ? language : texts.Fallback).Get(TitleKey)));
            // the key holds no time: a later reminder replaces the one before it in the bell
            await notifier.SendAsync(person, new NotificationDraft(Kind, title, "", Link, Key: "intake"), ct);
        }
        catch
        {
            await db.ExecAsync("delete from intake_reminders where user_id = $1 and day = $2::date and slot = $3", CancellationToken.None, person, day, (short)slot);          // the next round tries again
            throw;
        }
    }

    private static string? Value(NpgsqlDataReader r, int at)
    {
        if (r.IsDBNull(at)) return null;
        try { return JsonSerializer.Deserialize<string>(r.GetString(at)); }
        catch (JsonException) { return null; }
    }
}

/// <summary>A round every half minute. The round is a class of its own so a test runs one itself.</summary>
public sealed class IntakeReminderWorker(IntakeReminderRound round, TimeProvider time, ILogger<IntakeReminderWorker> log) : BackgroundService
{
    public static readonly TimeSpan Tick = TimeSpan.FromSeconds(30);

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        using var timer = new PeriodicTimer(Tick);
        try
        {
            do
            {
                try { await round.RunAsync(time.GetUtcNow(), stop); }
                catch (Exception e) when (e is not OperationCanceledException) { log.LogWarning("A round of intake reminders failed ({Type}).", e.GetType().Name); }
            } while (await timer.WaitForNextTickAsync(stop));
        }
        catch (OperationCanceledException) { /* the server stops */ }
    }
}
