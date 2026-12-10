using System.Globalization;
using Fjallsatern.Core.Data;
using Fjallsatern.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace Fjallsatern.Core.Services;

/// <summary>The system settings as one typed value (Systeminställningar).</summary>
public sealed record SettingsValues
{
    /// <summary>One linen set: sheets, pillowcase and towels (kr).</summary>
    public int LinenSetPrice { get; init; } = 200;

    /// <summary>One carton of firewood (kr).</summary>
    public int FirewoodCartonPrice { get; init; } = 120;

    /// <summary>Where arrival notices (ankomstanmälningar) are e-mailed. Several separated by comma. Empty = no e-mail.</summary>
    public string? ArrivalEmail { get; init; }

    /// <summary>Where check-out reports (utcheckningar) are e-mailed. Several separated by comma. Empty = no e-mail.</summary>
    public string? CheckOutEmail { get; init; }

    /// <summary>The association's contact address, shown in the footer.</summary>
    public string ContactEmail { get; init; } = "info@fjallsatern.se";

    /// <summary>The addresses in <see cref="ArrivalEmail"/>.</summary>
    public IReadOnlyList<string> ArrivalRecipients => SystemSettings.SplitEmails(ArrivalEmail);

    /// <summary>The addresses in <see cref="CheckOutEmail"/>.</summary>
    public IReadOnlyList<string> CheckOutRecipients => SystemSettings.SplitEmails(CheckOutEmail);
}

/// <summary>
/// Reads and saves <see cref="SettingsValues"/> in the AppSettings table. Values are cached in memory and the
/// cache is dropped on save; a setting never saved gets its default (from appsettings "Stay" for the prices).
/// </summary>
public class SystemSettings(IDbContextFactory<AppDbContext> factory, SettingsValues defaults)
{
    private const string LinenKey = "Arrival.LinenSetPrice";
    private const string FirewoodKey = "Arrival.FirewoodCartonPrice";
    private const string ArrivalEmailKey = "Arrival.NotifyEmail";
    private const string CheckOutEmailKey = "CheckOut.NotifyEmail";
    private const string ContactEmailKey = "Association.ContactEmail";

    private volatile SettingsValues? _cached;

    /// <summary>Raised after the settings are saved.</summary>
    public event Action? Changed;

    public async Task<SettingsValues> GetAsync(CancellationToken ct = default)
    {
        if (_cached is { } c) return c;
        await using var db = await factory.CreateDbContextAsync(ct);
        var rows = await db.AppSettings.AsNoTracking().ToDictionaryAsync(s => s.Key, s => s.Value, ct);
        c = new SettingsValues
        {
            LinenSetPrice = Int(rows, LinenKey) ?? defaults.LinenSetPrice,
            FirewoodCartonPrice = Int(rows, FirewoodKey) ?? defaults.FirewoodCartonPrice,
            ArrivalEmail = rows.TryGetValue(ArrivalEmailKey, out var a) ? a : defaults.ArrivalEmail,
            CheckOutEmail = rows.TryGetValue(CheckOutEmailKey, out var o) ? o : defaults.CheckOutEmail,
            ContactEmail = rows.GetValueOrDefault(ContactEmailKey) is { Length: > 0 } ce ? ce : defaults.ContactEmail,
        };
        _cached = c;
        return c;
    }

    /// <summary>The cached values if loaded, otherwise the defaults. For places that can't wait, like the footer.</summary>
    public SettingsValues Current => _cached ?? defaults;

    /// <summary>Checks and saves the settings. Returns the problems (in Swedish) and saves nothing if there are any.</summary>
    public async Task<IReadOnlyList<string>> SaveAsync(SettingsValues v, string? updatedBy, CancellationToken ct = default)
    {
        var errors = new List<string>();
        if (v.LinenSetPrice is < 0 or > 100_000) errors.Add("Priset för linneset ska vara mellan 0 och 100 000 kr.");
        if (v.FirewoodCartonPrice is < 0 or > 100_000) errors.Add("Priset för en kartong ved ska vara mellan 0 och 100 000 kr.");
        CheckEmails(errors, "Ankomstanmälningar skickas till", v.ArrivalEmail);
        CheckEmails(errors, "Utcheckningar skickas till", v.CheckOutEmail);
        if (string.IsNullOrWhiteSpace(v.ContactEmail)) errors.Add("Ange föreningens e-postadress.");
        else CheckEmails(errors, "Föreningens e-post", v.ContactEmail);
        if (errors.Count > 0) return errors;

        await using var db = await factory.CreateDbContextAsync(ct);
        var rows = await db.AppSettings.ToDictionaryAsync(s => s.Key, ct);
        var now = DateTime.UtcNow;
        void Set(string key, string? value)
        {
            if (!rows.TryGetValue(key, out var row))
            {
                row = new AppSetting { Key = key };
                db.AppSettings.Add(row);
            }
            else if (row.Value == value) return;
            row.Value = value;
            row.UpdatedAtUtc = now;
            row.UpdatedBy = updatedBy is { Length: > 256 } ? updatedBy[..256] : updatedBy;
        }
        Set(LinenKey, v.LinenSetPrice.ToString(CultureInfo.InvariantCulture));
        Set(FirewoodKey, v.FirewoodCartonPrice.ToString(CultureInfo.InvariantCulture));
        Set(ArrivalEmailKey, JoinEmails(v.ArrivalEmail));
        Set(CheckOutEmailKey, JoinEmails(v.CheckOutEmail));
        Set(ContactEmailKey, v.ContactEmail.Trim());
        await db.SaveChangesAsync(ct);
        _cached = null;
        Changed?.Invoke();
        return [];
    }

    /// <summary>When and by whom the settings were last changed, or null if never.</summary>
    public async Task<(DateTime AtUtc, string? By)?> LastChangeAsync(CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var last = await db.AppSettings.AsNoTracking().OrderByDescending(s => s.UpdatedAtUtc).FirstOrDefaultAsync(ct);
        return last is null ? null : (last.UpdatedAtUtc, last.UpdatedBy);
    }

    public static IReadOnlyList<string> SplitEmails(string? value) =>
        string.IsNullOrWhiteSpace(value) ? [] :
        value.Split(new[] { ',', ';', ' ', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
             .Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    private static string? JoinEmails(string? value) => SplitEmails(value) is { Count: > 0 } list ? string.Join(", ", list) : null;

    private static void CheckEmails(List<string> errors, string label, string? value)
    {
        var list = SplitEmails(value);
        if (list.Count > 10) errors.Add($"{label}: högst 10 adresser.");
        foreach (var e in list.Where(e => !System.Net.Mail.MailAddress.TryCreate(e, out var a) || a.Address != e))
            errors.Add($"{label}: {e} är inte en giltig e-postadress.");
        if (JoinEmails(value) is { Length: > 2000 }) errors.Add($"{label}: för lång.");
    }

    private static int? Int(Dictionary<string, string?> rows, string key) =>
        rows.TryGetValue(key, out var s) && int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var i) ? i : null;
}
