using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Fjallsatern.Core.Services;

namespace Fjallsatern.Core.Integrations;

/// <summary>
/// Writes a member's changed contact details onto a customer read from Spiris, before it is sent back with PUT.
/// Only fields that changed in the member register are touched, so anything typed only in Spiris is kept.
/// </summary>
public static partial class SpirisCustomerUpdate
{
    // Field lengths in the Spiris customer model.
    private const int NameMax = 50, AddressMax = 50, CityMax = 50, PostalCodeMax = 10, PhoneMax = 50, EmailMax = 255;

    /// <summary>
    /// Sets the fields that differ between <paramref name="before"/> and <paramref name="after"/> on the customer.
    /// Returns the Swedish labels of the fields that were set; empty when nothing for Spiris changed.
    /// </summary>
    public static List<string> Apply(JsonObject customer, ContactDetails before, ContactDetails after)
    {
        before = before.Cleaned();
        after = after.Cleaned();
        var changed = new List<string>();

        if (before.FirstName != after.FirstName || before.LastName != after.LastName)
        {
            // Keep the order the customer is named in: "Efternamn Förnamn" if that is how it was written.
            var current = Str(customer, "Name");
            var lastFirst = Join(before.LastName, before.FirstName);
            var name = Same(current, lastFirst) && !Same(lastFirst, Join(before.FirstName, before.LastName))
                ? Join(after.LastName, after.FirstName)
                : Join(after.FirstName, after.LastName);
            if (!string.IsNullOrEmpty(name))
            {
                customer["Name"] = Cut(name, NameMax);
                changed.Add("Namn");
            }
        }
        if (before.StreetAddress != after.StreetAddress)
        {
            customer["InvoiceAddress1"] = Cut(after.StreetAddress, AddressMax);
            changed.Add("Adress");
        }
        if (before.PostalAddress != after.PostalAddress && SplitPostalAddress(after.PostalAddress) is var (code, city))
        {
            // Spiris requires postnummer and ort, so an empty or unreadable value leaves them as they are.
            customer["InvoicePostalCode"] = Cut(code, PostalCodeMax);
            customer["InvoiceCity"] = Cut(city, CityMax);
            changed.Add("Postnummer och ort");
        }
        if (before.Email != after.Email)
        {
            customer["EmailAddress"] = Cut(after.Email, EmailMax);
            changed.Add("E-post");
        }
        if (before.Phone != after.Phone)
        {
            customer["Telephone"] = Cut(after.Phone, PhoneMax);
            changed.Add("Telefon");
        }
        if (before.MobilePhone != after.MobilePhone)
        {
            customer["MobilePhone"] = Cut(after.MobilePhone, PhoneMax);
            changed.Add("Mobil");
        }
        return changed;
    }

    /// <summary>"123 45 Ort" (also "12345 Ort", "SE-123 45 Ort") as postnummer "123 45" and ort; null if it can't be read.</summary>
    public static (string PostalCode, string City)? SplitPostalAddress(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var m = PostalRegex().Match(value.Trim());
        if (!m.Success) return null;
        return ($"{m.Groups[1].Value} {m.Groups[2].Value}", m.Groups[3].Value.Trim());
    }

    [GeneratedRegex(@"^(?:SE-?\s*)?(\d{3})\s?(\d{2})\s*,?\s+(.+)$", RegexOptions.IgnoreCase)]
    private static partial Regex PostalRegex();

    private static string? Str(JsonObject o, string name) =>
        o.TryGetPropertyValue(name, out var v) && v is JsonValue jv && jv.TryGetValue<string>(out var s) ? s : null;

    private static string Join(string? a, string? b) => $"{a} {b}".Trim();

    private static bool Same(string? a, string? b) =>
        string.Equals(Normalise(a), Normalise(b), StringComparison.OrdinalIgnoreCase);

    private static string Normalise(string? s) => string.Join(' ', (s ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries));

    private static string? Cut(string? s, int max) => s is null || s.Length <= max ? s : s[..max];
}
