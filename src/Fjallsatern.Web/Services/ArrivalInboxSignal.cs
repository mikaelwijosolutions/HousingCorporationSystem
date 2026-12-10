namespace Fjallsatern.Web.Services;

/// <summary>
/// Tells open pages (the menu's inbox badge) that the arrival inbox changed: a member sent an answer or an
/// administrator ticked one off. One per server; the app runs on a single server.
/// </summary>
public sealed class ArrivalInboxSignal
{
    public event Action? Changed;

    public void Notify()
    {
        try { Changed?.Invoke(); }
        catch (Exception) { /* a closed page must never break the sender */ }
    }
}
