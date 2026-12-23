using Base.Ui;

namespace Health.Sources;

/// <summary>
/// The card "Google Health" in all its states: finishing a connect that came back from Google, not connected (with what is read said plainly BEFORE the button leads to Google), connect again, and connected (account, what is fetched, how far back,
/// the next fetch, the last three, the choice and disconnect; "fetch now" is the main action of the page). <paramref name="problem"/> is the code of a connect that did not work, from a fixed set of the app and the base.
/// </summary>
internal sealed class GoogleCard(GoogleStatus google, bool canWrite, string? problem) : IComponent
{
    public const string Action = "/quellen/google", Choice = "/quellen/google/auswahl", Disconnect = "/quellen/google/trennen", Privacy = "/quellen/datenschutz";

    private const string Connect = "/outside/google/connect";

    public void Write(ref Html h)
    {
        var connected = google.State == GoogleStatus.Connected;
        var again = google.State == GoogleStatus.NeedsReconnect;
        var parts = new List<IComponent>();
        if (problem is not null) parts.Add(Notice.Warn(new Problem(problem)));
        if (google.Waiting && canWrite)
        {
            parts.Add(new El(Tag.P, new T("google.finish_text")));
            parts.Add(new Form(Action, new HiddenField("do", "finish"), new Button("google.finish", ButtonKind.Primary)));
        }
        else if (connected) Connected(ref h, parts);
        else
        {
            if (again) parts.Add(Notice.Warn("google.ended"));
            else
            {
                if (google.LastError is { } error && problem is null) parts.Add(Notice.Warn(new Problem(error)));
                parts.Add(new El(Tag.P, new T("google.text")));
                parts.Add(new RowList(StepRow(Ic.Phone, "google.step1"), StepRow(Ic.Globe, "google.step2"), StepRow(Ic.Check, "google.step3")));
            }
            if (canWrite)
            {
                parts.Add(new El(Tag.P, new T("google.consent")));
                parts.Add(new El(Tag.P, new LinkButton(Privacy, "google.privacy", ButtonKind.Quiet) { IconName = Ic.Lock }));
                parts.Add(new Form(Connect, new Button(again ? "google.reconnect" : "google.connect", ButtonKind.Primary) { IconName = Ic.Globe }));
                if (again) parts.Add(new El(Tag.P, new LinkButton(Disconnect, "google.disconnect", ButtonKind.Quiet)));
            }
        }
        if (!connected && google.CanRestore && canWrite)
        {
            parts.Add(Notice.Info("google.binned"));
            parts.Add(new PostButton(Action, "google.restore") { Fields = [("do", "restore")], Mini = false, Kind = ButtonKind.Neutral, IconName = Ic.Refresh });
        }
        var badge = connected ? google.ReadingFirstYear ? Badge.Wait("google.reading") : Badge.Ok("google.connected") : again ? Badge.Gone("google.again") : new Badge("google.none", BadgeKind.No) { IconName = Ic.XCircle };
        new Card("google.title", new El(Tag.Div, [.. parts]).Class("stack")) { Action = badge }.Write(ref h);
    }

    private static ListRow StepRow(string icon, string key) => new(new Lead(icon), new T(key), new T(key + "_sub"));

    private void Connected(ref Html h, List<IComponent> parts)
    {
        var account = google.AccountEnd is { } end ? h.Plain("google.account").Replace("{end}", end, StringComparison.Ordinal) : h.Plain("google.title");
        var fetched = google.LastRunAt is { } at ? h.Plain("google.fetched").Replace("{when}", h.StampText(at), StringComparison.Ordinal) : h.Plain("google.not_yet");
        parts.Add(new RowList(new ListRow(new Lead(Ic.User), new Text(account), new Text(fetched))));
        if (google.Failed.Count > 0)
            parts.Add(Notice.Warn(new Text(h.Plain("google.kinds_failed").Replace("{kinds}", Names(ref h, google.Failed), StringComparison.Ordinal))));
        if (google.LastError is { } error) parts.Add(Notice.Warn(new Problem(error)));
        if (google.ReadingFirstYear)
            parts.Add(Notice.Info(new Text(h.Plain("google.reading_text").Replace("{date}", SourceText.Day(h, google.BackTo!.Value), StringComparison.Ordinal))));
        var names = Names(ref h, google.Kinds);
        var next = google.NextRunAt is { } due && due > h.Context.Now ? h.StampText(due) : h.Plain("google.soon");
        parts.Add(new Facts(
            ("google.brings", new Text(names.Length == 0 ? h.Plain("google.nothing_chosen") : names)),
            ("google.back_to", new Text(google.BackTo is { } back ? SourceText.Day(h, back) : "–")),
            ("google.next", new Text(next))));
        if (google.Runs.Count > 0)
        {
            var rows = new List<IComponent>(google.Runs.Count);
            foreach (var run in google.Runs) rows.Add(Run(ref h, run));
            parts.Add(new RowList(new RowGroup("google.runs", [.. rows])));
        }
        if (!canWrite) return;
        parts.Add(new El(Tag.Div,
            new LinkButton(Choice, "google.choose", ButtonKind.Neutral) { IconName = Ic.Sliders },
            new LinkButton(Disconnect, "google.disconnect", ButtonKind.Quiet)).Class("cluster"));
    }

    private static ListRow Run(ref Html h, GoogleRunLine run)
    {
        // a run that ended early did not work; one where single kinds failed still says what it brought
        var whole = run.Error is not null && run.Failed.Count == 0;
        var title = whole ? h.Plain("google.run_failed")
            : run.Added > 0 ? SourceText.Count(h, "google.run_new", run.Added)
            : run.Changed + run.Removed > 0 ? SourceText.Count(h, "google.run_changed", run.Changed + run.Removed)
            : h.Plain("google.run_nothing");
        var sub = h.StampText(run.At);
        if (run.Kinds.Count > 0) sub += " · " + Names(ref h, run.Kinds);
        if (run.Failed.Count > 0) sub += " · " + h.Plain("google.run_not_read").Replace("{kinds}", Names(ref h, run.Failed), StringComparison.Ordinal);
        IComponent second = run.Error is { } error ? new RunError(sub, error) : new Text(sub);
        return new ListRow(new Lead(run.Error is null ? Ic.Check : Ic.Alert, run.Error is null ? "c" : "d"), new Text(title), second);
    }

    private static string Names(ref Html h, IReadOnlyList<string> kinds)
    {
        var names = new List<string>(kinds.Count);
        foreach (var kind in GoogleKinds.All)
            if (kinds.Contains(kind)) names.Add(h.Plain(GoogleKinds.NameKey(kind)));
        return string.Join(", ", names);
    }

    private sealed class RunError(string when, string code) : IComponent
    {
        public void Write(ref Html h)
        {
            h.Text(when);
            h.Text(" · ");
            new Problem(code).Write(ref h);
        }
    }

    /// <summary>The sentence of a code, else that it did not work. A word of Google is never shown.</summary>
    internal sealed class Problem(string code) : IComponent
    {
        public void Write(ref Html h)
        {
            if (!h.TryT("err." + code)) h.T("err.google.failed");
        }
    }
}
