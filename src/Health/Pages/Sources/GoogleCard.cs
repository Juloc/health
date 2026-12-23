using Base.Accounts;
using Base.Ui;

namespace Health.Sources;

/// <summary>
/// The card "Google Health", shown only when the app names the Google provider (it does not yet). Three states of the base's account: none, connected, connect again. The button posts to the base's own connect door.
/// </summary>
internal sealed class GoogleCard(OutsideAccountView account) : IComponent
{
    private const string Connect = "/outside/google/connect";

    public void Write(ref Html h)
    {
        var again = account.State == "needs_reconnect";
        var connected = account.Connected && !again;
        IComponent state = connected ? Badge.Ok("google.connected") : again ? Badge.Gone("google.again") : Badge.No("google.none");
        var parts = new List<IComponent> { state, new El(Tag.P, new T("google.text")) };
        if (account.Label is { } label) parts.Add(new El(Tag.P, new Text(label)));
        if (!connected)
        {
            parts.Add(new TextSteps(new T("google.step1"), new T("google.step2"), new T("google.step3")));
            parts.Add(new Form(Connect, new Button(again ? "google.reconnect" : "google.connect", ButtonKind.Primary)));
        }
        new Card("google.title", [.. parts]).Write(ref h);
    }
}
