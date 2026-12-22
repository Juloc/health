using Base.Ui;

namespace Health.Entries;

/// <summary>The quiet line of an edit dialog: when it was made, when it was changed (only if it was), and where it came from when the person did not type it (an import or an account; the app keeps no mark of what an AI wrote).</summary>
internal sealed class MadeLine(DateTimeOffset created, DateTimeOffset updated, string source = "hand") : IComponent
{
    public void Write(ref Html h) => new QuietLine(Ic.Info, new Words(created, updated, source)).Write(ref h);

    private sealed class Words(DateTimeOffset created, DateTimeOffset updated, string source) : IComponent
    {
        public void Write(ref Html h)
        {
            h.T("made.created", ("at", h.StampText(created)));
            if (updated > created) { h.Text(" · "); h.T("made.changed", ("at", h.StampText(updated))); }
            if (source != "hand") { h.Text(" · "); h.T(Readings.SourceKey(source)); }
        }
    }
}
