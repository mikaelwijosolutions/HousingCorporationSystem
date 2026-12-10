namespace Fjallsatern.Web.Services;

/// <summary>
/// Tells open pages (the menu badges) that an administrator inbox changed: a member sent an arrival answer or a
/// change request, or an administrator handled one. One per server; the app runs on a single server.
/// </summary>
public sealed class AdminInboxSignal
{
    public event Action? Changed;

    public void Notify()
    {
        try { Changed?.Invoke(); }
        catch (Exception) { /* a closed page must never break the sender */ }
    }
}
