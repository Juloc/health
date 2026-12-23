using Base.Ui;

namespace Health.Entries;

/// <summary>The quiet line of an edit dialog: when it was made, when it was changed (only if it was). Where a value came from stands above (<see cref="Readings.From"/>).</summary>
internal sealed class MadeLine(DateTimeOffset created, DateTimeOffset updated) : IComponent
{
    public void Write(ref Html h) => new QuietLine(Ic.Info, new Words(created, updated)).Write(ref h);

    private sealed class Words(DateTimeOffset created, DateTimeOffset updated) : IComponent
    {
        public void Write(ref Html h)
        {
            h.T("made.created", ("at", h.StampText(created)));
            if (updated > created) { h.Text(" · "); h.T("made.changed", ("at", h.StampText(updated))); }
        }
    }
}
