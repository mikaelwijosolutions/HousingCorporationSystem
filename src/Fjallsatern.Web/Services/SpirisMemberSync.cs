using Fjallsatern.Core.Domain;
using Fjallsatern.Core.Integrations;
using Fjallsatern.Core.Services;

namespace Fjallsatern.Web.Services;

/// <summary>Why a member's details are sent to Spiris; each has its own switch on Integrationer.</summary>
public enum SpirisPushReason { MemberEdit, ChangeRequest }

/// <summary>What happened when a member's details were sent to Spiris, to show the administrator.</summary>
public sealed record SpirisPushOutcome(SpirisPushStatus Status, string Message)
{
    public MudBlazor.Severity Severity => Status switch
    {
        SpirisPushStatus.Updated => MudBlazor.Severity.Success,
        SpirisPushStatus.NotLinked => MudBlazor.Severity.Info,
        _ => MudBlazor.Severity.Warning,
    };
}

public enum SpirisPushStatus { Updated, NotLinked, Failed }

/// <summary>
/// Sends a member's changed contact details to the linked customer in Spiris, after the change is saved here,
/// when the matching switch on Integrationer is on (all off by default). A Spiris error never undoes the local
/// save: it is logged, written to the member log and on Integrationer, and returned to be shown.
/// </summary>
public class SpirisMemberSync(OAuth2Service oauth, SpirisClient spiris, MemberData data, ILogger<SpirisMemberSync> logger)
{
    private const string LogField = "Spiris";

    /// <summary>
    /// Sends the fields that differ between <paramref name="before"/> and <paramref name="after"/>. Returns null when
    /// nothing is to be sent (switch off, not connected, or no field for Spiris changed).
    /// </summary>
    public async Task<SpirisPushOutcome?> PushAsync(int memberId, ContactDetails before, ContactDetails after, SpirisPushReason reason,
                                                    CancellationToken ct = default)
    {
        IntegrationConnection conn;
        try { conn = await oauth.GetOrDefaultAsync(Providers.Spiris, ct); }
        catch (Exception ex)
        {
            logger.LogError(ex, "Could not read the Spiris settings");
            return null;
        }
        var on = reason == SpirisPushReason.MemberEdit ? conn.PushMemberEdits : conn.PushApprovedChangeRequests;
        if (!on || !conn.Enabled || !conn.IsConnected) return null;
        if (ContactDetails.Diff(before.Cleaned(), after.Cleaned()).Count == 0) return null;

        Member? member;
        await using (var db = await data.OpenAsync(ct))
            member = await db.Members.FindAsync([memberId], ct);
        if (member is null) return null;
        if (member.SpirisCustomerId is not { } customerId)
            return new(SpirisPushStatus.NotLinked, "Medlemmen är inte kopplad till någon kund i Spiris, så Spiris uppdaterades inte.");

        try
        {
            var customer = await spiris.GetCustomerAsync(customerId, ct);
            var fields = SpirisCustomerUpdate.Apply(customer, before, after);
            if (fields.Count == 0) return null;
            await spiris.UpdateCustomerAsync(customerId, customer, ct);
            var text = string.Join(", ", fields);
            await LogAsync(member, $"Kund {member.SpirisCustomerNumber} uppdaterad: {text}", ct);
            logger.LogInformation("Updated Spiris customer {Customer} for member {MemberId}: {Fields}", customerId, memberId, text);
            return new(SpirisPushStatus.Updated, $"Kunden i Spiris är uppdaterad ({text}).");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            var reasonText = ex is IntegrationException ? ex.Message : "Oväntat fel.";
            logger.LogError(ex, "Could not update Spiris customer {Customer} for member {MemberId}", customerId, memberId);
            await LogAsync(member, $"Kunde inte uppdatera kund {member.SpirisCustomerNumber}: {reasonText}", ct);
            try { await oauth.RecordTestAsync(Providers.Spiris, null, $"Uppdatering av kund {member.SpirisCustomerNumber}: {reasonText}", ct); }
            catch (Exception inner) { logger.LogError(inner, "Could not record the Spiris error"); }
            return new(SpirisPushStatus.Failed, $"Ändringen är sparad här, men kunden i Spiris kunde inte uppdateras: {reasonText}");
        }
    }

    /// <summary>One row in the member log, so the member page shows that (or why not) Spiris was updated.</summary>
    private async Task LogAsync(Member m, string text, CancellationToken ct)
    {
        try
        {
            await using var db = await data.OpenAsync(ct);
            db.MemberChanges.Add(new MemberChange
            {
                MemberId = m.Id,
                MemberName = Cut(m.FullName, 130),
                Field = LogField,
                NewValue = Cut(text, 300),
                Actor = Cut(db.Actor, 256),
                AtUtc = DateTime.UtcNow,
            });
            await db.SaveChangesAsync(ct);
        }
        catch (Exception ex) { logger.LogError(ex, "Could not write the Spiris row to the member log"); }
    }

    private static string? Cut(string? s, int max) => s is null || s.Length <= max ? s : s[..max];
}
