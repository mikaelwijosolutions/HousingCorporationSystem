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

    /// <summary>Final cleaning at check-out, ordered on the arrival form (kr). 0 = no price shown.</summary>
    public int CleaningPrice { get; init; }

    /// <summary>Cleaning must be ordered this many whole days before departure (Saturday), i.e. by the day before them…</summary>
    public int CleaningDeadlineDaysBefore { get; init; } = 2;

    /// <summary>…at the latest at this time (Swedish time). Default: Wednesday 23:59 for a Saturday departure.</summary>
    public TimeOnly CleaningDeadlineTime { get; init; } = new(23, 59);

    /// <summary>Whether guests who registered arrival but haven't ordered cleaning get a reminder by e-mail.</summary>
    public bool CleaningReminderEnabled { get; init; } = true;

    /// <summary>The reminder goes out this many days before the deadline day (never before arrival)…</summary>
    public int CleaningReminderDaysBefore { get; init; } = 1;

    /// <summary>…at this time (Swedish time).</summary>
    public TimeOnly CleaningReminderTime { get; init; } = new(10, 0);

    /// <summary>
    /// The address used in links in e-mail, e.g. app.fjallsatern.se, whatever address the site is actually hosted at.
    /// Empty = App:PublicHost in the server's configuration.
    /// </summary>
    public string? LinkHost { get; init; }

    /// <summary>Where arrival notices (ankomstanmälningar) are e-mailed. Several separated by comma. Empty = no e-mail.</summary>
    public string? ArrivalEmail { get; init; }

    /// <summary>Where check-out reports (utcheckningar) are e-mailed. Several separated by comma. Empty = no e-mail.</summary>
    public string? CheckOutEmail { get; init; }

    /// <summary>Where new rental requests (intresseanmälningar) are e-mailed. Several separated by comma. Empty = no e-mail.</summary>
    public string? RentalEmail { get; init; }

    /// <summary>Suggested rent for one week (kr), filled in when an administrator approves a rental.</summary>
    public int RentalWeekPrice { get; init; } = 5000;

    /// <summary>How to pay the rent, sent with an approval, e.g. "Betala till bankgiro 123-4567 senast 30 dagar före ankomst".</summary>
    public string? RentalPaymentInfo { get; init; }

    /// <summary>The association's contact address, shown in the footer.</summary>
    public string ContactEmail { get; init; } = "info@fjallsatern.se";

    /// <summary>Full name, e.g. "Brf Fjällsätern": menu, footer, login page.</summary>
    public string AssociationName { get; init; } = "Brf Fjällsätern";

    /// <summary>Short name, e.g. "Fjällsätern": top bar and start page.</summary>
    public string ShortName { get; init; } = "Fjällsätern";

    /// <summary>Where the association is, e.g. "Tänndalen", shown under the name.</summary>
    public string? Place { get; init; } = "Tänndalen";

    public string? StreetAddress { get; init; }
    /// <summary>Postal code and town.</summary>
    public string? PostalAddress { get; init; }
    public string? Phone { get; init; }
    public string? OrganisationNumber { get; init; }
    public string? Website { get; init; } = "https://fjallsatern.se/";

    /// <summary>Version (ticks) of an uploaded logo, or null for the built-in one. Not saved by <see cref="SystemSettings.SaveAsync"/>.</summary>
    public long? LogoVersion { get; init; }
    /// <summary>Version (ticks) of an uploaded tab icon, or null for the built-in one.</summary>
    public long? FaviconVersion { get; init; }

    /// <summary>"Brf Fjällsätern · Tänndalen", or just the name.</summary>
    public string NameAndPlace(string separator = " · ") =>
        string.IsNullOrWhiteSpace(Place) ? AssociationName : AssociationName + separator + Place;

    /// <summary>The menu logo: the uploaded one, or the lynx.</summary>
    public string LogoUrl => LogoVersion is long v ? $"branding/{SystemSettings.LogoKey}?v={v}" : "img/lodjuret.webp";

    /// <summary>The tab icon, or null to use the built-in ones.</summary>
    public string? FaviconUrl => FaviconVersion is long v ? $"branding/{SystemSettings.FaviconKey}?v={v}" : null;

    /// <summary>The addresses in <see cref="ArrivalEmail"/>.</summary>
    public IReadOnlyList<string> ArrivalRecipients => SystemSettings.SplitEmails(ArrivalEmail);

    /// <summary>The addresses in <see cref="RentalEmail"/>.</summary>
    public IReadOnlyList<string> RentalRecipients => SystemSettings.SplitEmails(RentalEmail);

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
    private const string RentalEmailKey = "Rental.NotifyEmail";
    private const string RentalPriceKey = "Rental.WeekPrice";
    private const string RentalPaymentKey = "Rental.PaymentInfo";
    private const string CleaningPriceKey = "Cleaning.Price";
    private const string CleaningDeadlineDaysKey = "Cleaning.DeadlineDaysBefore";
    private const string CleaningDeadlineTimeKey = "Cleaning.DeadlineTime";
    private const string CleaningReminderKey = "Cleaning.ReminderEnabled";
    private const string CleaningReminderDaysKey = "Cleaning.ReminderDaysBefore";
    private const string CleaningReminderTimeKey = "Cleaning.ReminderTime";
    private const string LinkHostKey = "Mail.LinkHost";
    private const string ContactEmailKey = "Association.ContactEmail";
    private const string NameKey = "Association.Name";
    private const string ShortNameKey = "Association.ShortName";
    private const string PlaceKey = "Association.Place";
    private const string StreetKey = "Association.StreetAddress";
    private const string PostalKey = "Association.PostalAddress";
    private const string PhoneKey = "Association.Phone";
    private const string OrgNoKey = "Association.OrganisationNumber";
    private const string WebsiteKey = "Association.Website";

    public const string LogoKey = "logo";
    public const string FaviconKey = "favicon";
    public static readonly string[] FileKeys = [LogoKey, FaviconKey];

    /// <summary>Largest image that can be uploaded.</summary>
    public const int MaxFileBytes = 1_000_000;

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
            RentalEmail = rows.TryGetValue(RentalEmailKey, out var re) ? re : defaults.RentalEmail,
            RentalWeekPrice = Int(rows, RentalPriceKey) ?? defaults.RentalWeekPrice,
            RentalPaymentInfo = Text(rows, RentalPaymentKey, defaults.RentalPaymentInfo),
            CleaningPrice = Int(rows, CleaningPriceKey) ?? defaults.CleaningPrice,
            CleaningDeadlineDaysBefore = Int(rows, CleaningDeadlineDaysKey) ?? defaults.CleaningDeadlineDaysBefore,
            CleaningDeadlineTime = Time(rows, CleaningDeadlineTimeKey) ?? defaults.CleaningDeadlineTime,
            CleaningReminderEnabled = rows.GetValueOrDefault(CleaningReminderKey) is { } cr ? cr == "true" : defaults.CleaningReminderEnabled,
            CleaningReminderDaysBefore = Int(rows, CleaningReminderDaysKey) ?? defaults.CleaningReminderDaysBefore,
            CleaningReminderTime = Time(rows, CleaningReminderTimeKey) ?? defaults.CleaningReminderTime,
            LinkHost = Text(rows, LinkHostKey, defaults.LinkHost),
            ContactEmail = rows.GetValueOrDefault(ContactEmailKey) is { Length: > 0 } ce ? ce : defaults.ContactEmail,
            AssociationName = rows.GetValueOrDefault(NameKey) is { Length: > 0 } name ? name : defaults.AssociationName,
            ShortName = rows.GetValueOrDefault(ShortNameKey) is { Length: > 0 } sn ? sn : defaults.ShortName,
            Place = Text(rows, PlaceKey, defaults.Place),
            StreetAddress = Text(rows, StreetKey, defaults.StreetAddress),
            PostalAddress = Text(rows, PostalKey, defaults.PostalAddress),
            Phone = Text(rows, PhoneKey, defaults.Phone),
            OrganisationNumber = Text(rows, OrgNoKey, defaults.OrganisationNumber),
            Website = Text(rows, WebsiteKey, defaults.Website),
        };
        var files = await db.AppFiles.AsNoTracking().Select(f => new { f.Key, f.UpdatedAtUtc }).ToListAsync(ct);
        c = c with
        {
            LogoVersion = files.FirstOrDefault(f => f.Key == LogoKey)?.UpdatedAtUtc.Ticks,
            FaviconVersion = files.FirstOrDefault(f => f.Key == FaviconKey)?.UpdatedAtUtc.Ticks,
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
        CheckEmails(errors, "Intresseanmälningar skickas till", v.RentalEmail);
        if (v.RentalWeekPrice is < 0 or > 1_000_000) errors.Add("Hyran per vecka ska vara mellan 0 och 1 000 000 kr.");
        if (v.RentalPaymentInfo?.Trim().Length > 1000) errors.Add("Betalningsuppgifterna får vara högst 1000 tecken.");
        if (v.CleaningPrice is < 0 or > 100_000) errors.Add("Priset för städning ska vara mellan 0 och 100 000 kr.");
        if (v.CleaningDeadlineDaysBefore is < 0 or > 5) errors.Add("Sista dag att beställa städning ska vara 0–5 hela dagar före avresa.");
        if (v.CleaningReminderDaysBefore is < 0 or > 6) errors.Add("Påminnelsen om städning ska skickas 0–6 dagar före sista dagen.");
        if (!string.IsNullOrWhiteSpace(v.LinkHost) && NormalizeHost(v.LinkHost) is null)
            errors.Add("Adressen i länkar ska vara ett värdnamn, t.ex. app.fjallsatern.se.");
        if (string.IsNullOrWhiteSpace(v.ContactEmail)) errors.Add("Ange föreningens e-postadress.");
        else CheckEmails(errors, "Föreningens e-post", v.ContactEmail);
        if (string.IsNullOrWhiteSpace(v.AssociationName)) errors.Add("Ange föreningens namn.");
        if (string.IsNullOrWhiteSpace(v.ShortName)) errors.Add("Ange ett kort namn.");
        foreach (var (label, value, max) in new[]
                 {
                     ("Namn", v.AssociationName, 100), ("Kort namn", v.ShortName, 40), ("Ort", v.Place, 60),
                     ("Gatuadress", v.StreetAddress, 100), ("Postnummer och ort", v.PostalAddress, 100),
                     ("Telefon", v.Phone, 40), ("Organisationsnummer", v.OrganisationNumber, 20), ("Webbplats", v.Website, 200),
                 })
            if (value?.Trim().Length > max) errors.Add($"{label} får vara högst {max} tecken.");
        if (!string.IsNullOrWhiteSpace(v.Website)
            && !(Uri.TryCreate(v.Website.Trim(), UriKind.Absolute, out var site) && site.Scheme is "https" or "http"))
            errors.Add("Webbplatsen ska vara en hel adress, t.ex. https://fjallsatern.se/.");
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
        Set(RentalEmailKey, JoinEmails(v.RentalEmail));
        Set(RentalPriceKey, v.RentalWeekPrice.ToString(CultureInfo.InvariantCulture));
        Set(RentalPaymentKey, Clean(v.RentalPaymentInfo));
        Set(CleaningPriceKey, v.CleaningPrice.ToString(CultureInfo.InvariantCulture));
        Set(CleaningDeadlineDaysKey, v.CleaningDeadlineDaysBefore.ToString(CultureInfo.InvariantCulture));
        Set(CleaningDeadlineTimeKey, v.CleaningDeadlineTime.ToString("HH:mm", CultureInfo.InvariantCulture));
        Set(CleaningReminderKey, v.CleaningReminderEnabled ? "true" : "false");
        Set(CleaningReminderDaysKey, v.CleaningReminderDaysBefore.ToString(CultureInfo.InvariantCulture));
        Set(CleaningReminderTimeKey, v.CleaningReminderTime.ToString("HH:mm", CultureInfo.InvariantCulture));
        Set(LinkHostKey, string.IsNullOrWhiteSpace(v.LinkHost) ? null : NormalizeHost(v.LinkHost));
        Set(ContactEmailKey, v.ContactEmail.Trim());
        Set(NameKey, v.AssociationName.Trim());
        Set(ShortNameKey, v.ShortName.Trim());
        Set(PlaceKey, Clean(v.Place));
        Set(StreetKey, Clean(v.StreetAddress));
        Set(PostalKey, Clean(v.PostalAddress));
        Set(PhoneKey, Clean(v.Phone));
        Set(OrgNoKey, Clean(v.OrganisationNumber));
        Set(WebsiteKey, Clean(v.Website));
        await db.SaveChangesAsync(ct);
        _cached = null;
        Changed?.Invoke();
        return [];
    }

    /// <summary>An uploaded image, or null if none (the built-in one is used).</summary>
    public async Task<AppFile?> GetFileAsync(string key, CancellationToken ct = default)
    {
        if (!FileKeys.Contains(key)) return null;
        await using var db = await factory.CreateDbContextAsync(ct);
        return await db.AppFiles.AsNoTracking().SingleOrDefaultAsync(f => f.Key == key, ct);
    }

    /// <summary>
    /// Stores the logo or tab icon. Only PNG, JPEG, GIF, WebP and ICO are accepted, recognised by their content
    /// (not the file name), so nothing else can be served from the app as an image. Returns an error or null.
    /// </summary>
    public async Task<string?> SaveFileAsync(string key, byte[] data, string? updatedBy, CancellationToken ct = default)
    {
        if (!FileKeys.Contains(key)) return "Okänd bild.";
        if (data.Length == 0) return "Filen är tom.";
        if (data.Length > MaxFileBytes) return "Bilden får vara högst 1 MB.";
        var type = ImageType(data);
        if (type is null) return "Bilden ska vara PNG, JPG, GIF, WebP eller ICO.";

        await using (var db = await factory.CreateDbContextAsync(ct))
        {
            var row = await db.AppFiles.SingleOrDefaultAsync(f => f.Key == key, ct);
            if (row is null) db.AppFiles.Add(row = new AppFile { Key = key });
            row.ContentType = type;
            row.Data = data;
            row.UpdatedAtUtc = DateTime.UtcNow;
            row.UpdatedBy = updatedBy is { Length: > 256 } ? updatedBy[..256] : updatedBy;
            await db.SaveChangesAsync(ct);
        }
        _cached = null;
        Changed?.Invoke();
        return null;
    }

    /// <summary>Goes back to the built-in image.</summary>
    public async Task RemoveFileAsync(string key, CancellationToken ct = default)
    {
        await using (var db = await factory.CreateDbContextAsync(ct))
        {
            var row = await db.AppFiles.SingleOrDefaultAsync(f => f.Key == key, ct);
            if (row is null) return;
            db.AppFiles.Remove(row);
            await db.SaveChangesAsync(ct);
        }
        _cached = null;
        Changed?.Invoke();
    }

    /// <summary>The image type from the file's first bytes, or null if it isn't one we accept.</summary>
    public static string? ImageType(ReadOnlySpan<byte> d)
    {
        if (d.StartsWith((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A])) return "image/png";
        if (d.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF])) return "image/jpeg";
        if (d.StartsWith("GIF87a"u8) || d.StartsWith("GIF89a"u8)) return "image/gif";
        if (d.Length >= 12 && d.StartsWith("RIFF"u8) && d[8..12].SequenceEqual("WEBP"u8)) return "image/webp";
        if (d.StartsWith((ReadOnlySpan<byte>)[0x00, 0x00, 0x01, 0x00])) return "image/x-icon";
        return null;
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

    private static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    /// <summary>A saved text setting; saved empty means empty, never saved means the default.</summary>
    private static string? Text(Dictionary<string, string?> rows, string key, string? fallback) =>
        rows.TryGetValue(key, out var v) ? v : fallback;

    private static string? JoinEmails(string? value) => SplitEmails(value) is { Count: > 0 } list ? string.Join(", ", list) : null;

    private static void CheckEmails(List<string> errors, string label, string? value)
    {
        var list = SplitEmails(value);
        if (list.Count > 10) errors.Add($"{label}: högst 10 adresser.");
        foreach (var e in list.Where(e => !System.Net.Mail.MailAddress.TryCreate(e, out var a) || a.Address != e))
            errors.Add($"{label}: {e} är inte en giltig e-postadress.");
        if (JoinEmails(value) is { Length: > 2000 }) errors.Add($"{label}: för lång.");
    }

    /// <summary>
    /// "https://app.fjallsatern.se/" or "app.fjallsatern.se" → "app.fjallsatern.se" (a port is kept). Null if it isn't a host name.
    /// </summary>
    public static string? NormalizeHost(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var v = value.Trim();
        if (!v.Contains("://")) v = "https://" + v;
        if (!Uri.TryCreate(v, UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http")
            || uri.HostNameType != UriHostNameType.Dns || !uri.Host.Contains('.')
            || uri.AbsolutePath != "/" || uri.Query.Length > 0 || uri.UserInfo.Length > 0) return null;
        return uri.IsDefaultPort ? uri.Host : $"{uri.Host}:{uri.Port}";
    }

    private static TimeOnly? Time(Dictionary<string, string?> rows, string key) =>
        rows.TryGetValue(key, out var s) && TimeOnly.TryParseExact(s, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var t) ? t : null;

    private static int? Int(Dictionary<string, string?> rows, string key) =>
        rows.TryGetValue(key, out var s) && int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var i) ? i : null;
}
