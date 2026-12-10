using Fjallsatern.Core.Data;
using Fjallsatern.Core.Domain;
using Fjallsatern.Core.Security;
using Microsoft.EntityFrameworkCore;

namespace Fjallsatern.Core.Services;

/// <summary>The editable fields of a member, as shown in the edit form.</summary>
public sealed class MemberEdit
{
    public string MemberCode { get; set; } = "";
    public string FirstName { get; set; } = "";
    public string LastName { get; set; } = "";
    public string? CareOf { get; set; }
    public string? StreetAddress { get; set; }
    public string? PostalAddress { get; set; }
    public string? Email { get; set; }
    public string? Phone { get; set; }
    public string? WorkPhone { get; set; }
    public string? MobilePhone { get; set; }
    public bool IsBoardMember { get; set; }
    public bool IsFormer { get; set; }

    /// <summary>Plain personnummer and bank account. Only used when <see cref="IncludeSensitive"/> is true.</summary>
    public string? PersonalNumber { get; set; }
    public string? BankAccount { get; set; }
    public bool IncludeSensitive { get; set; }

    public static MemberEdit From(Member m, IFieldProtector? protector = null) => new()
    {
        MemberCode = m.MemberCode,
        FirstName = m.FirstName,
        LastName = m.LastName,
        CareOf = m.CareOf,
        StreetAddress = m.StreetAddress,
        PostalAddress = m.PostalAddress,
        Email = m.Email,
        Phone = m.Phone,
        WorkPhone = m.WorkPhone,
        MobilePhone = m.MobilePhone,
        IsBoardMember = m.IsBoardMember,
        IsFormer = m.Status == MemberStatus.Former,
        IncludeSensitive = protector is not null,
        PersonalNumber = protector?.DecryptForDisplay(m.PersonalNumberEncrypted),
        BankAccount = protector?.DecryptForDisplay(m.BankAccountEncrypted),
    };
}

/// <summary>Validates and saves changes to a member. Personnummer and bank account are stored encrypted.</summary>
public static class MemberEditing
{
    /// <summary>Saves the changes, or returns the error messages (in Swedish) and saves nothing.</summary>
    public static async Task<IReadOnlyList<string>> SaveAsync(AppDbContext db, IFieldProtector protector, int memberId,
                                                              MemberEdit edit, CancellationToken ct = default)
    {
        var errors = new List<string>();
        var code = edit.MemberCode.Trim();
        if (code.Length == 0) errors.Add("Ägar-id måste anges.");
        else if (code.Length > 20) errors.Add("Ägar-id får vara högst 20 tecken.");
        if (string.IsNullOrWhiteSpace(edit.FirstName) && string.IsNullOrWhiteSpace(edit.LastName))
            errors.Add("Ange förnamn eller efternamn.");
        CheckLength(errors, "Förnamn", edit.FirstName, 60);
        CheckLength(errors, "Efternamn", edit.LastName, 60);
        CheckLength(errors, "c/o", edit.CareOf, 60);
        CheckLength(errors, "Adress", edit.StreetAddress, 60);
        CheckLength(errors, "Postadress", edit.PostalAddress, 60);
        CheckLength(errors, "E-post", edit.Email, 100);
        CheckLength(errors, "Telefon", edit.Phone, 30);
        CheckLength(errors, "Arbete", edit.WorkPhone, 30);
        CheckLength(errors, "Mobil", edit.MobilePhone, 30);
        if (!string.IsNullOrWhiteSpace(edit.Email) && !System.Net.Mail.MailAddress.TryCreate(edit.Email.Trim(), out _))
            errors.Add("E-postadressen är inte giltig.");
        if (edit.IncludeSensitive)
        {
            if (!string.IsNullOrWhiteSpace(edit.PersonalNumber) && edit.PersonalNumber != FieldProtectorExtensions.Unreadable
                && PersonalNumber.Normalise(edit.PersonalNumber) is null)
                errors.Add("Personnumret ska ha 10 eller 12 siffror, t.ex. 680202-0575.");
            CheckLength(errors, "Konto", edit.BankAccount, 100);
        }

        var member = await db.Members.SingleOrDefaultAsync(m => m.Id == memberId, ct);
        if (member is null) return ["Medlemmen finns inte."];
        if (code.Length > 0 && code != member.MemberCode
            && await db.Members.IgnoreQueryFilters().AnyAsync(m => m.MemberCode == code && m.Id != memberId, ct))
            errors.Add($"Ägar-id {code} används redan av en annan medlem.");
        if (errors.Count > 0) return errors;

        member.MemberCode = code;
        member.FirstName = edit.FirstName?.Trim() ?? "";
        member.LastName = edit.LastName?.Trim() ?? "";
        member.CareOf = Clean(edit.CareOf);
        member.StreetAddress = Clean(edit.StreetAddress);
        member.PostalAddress = Clean(edit.PostalAddress);
        member.Email = Clean(edit.Email);
        member.Phone = Clean(edit.Phone);
        member.WorkPhone = Clean(edit.WorkPhone);
        member.MobilePhone = Clean(edit.MobilePhone);
        member.IsBoardMember = edit.IsBoardMember;
        member.Status = edit.IsFormer ? MemberStatus.Former : MemberStatus.Active;
        if (edit.IncludeSensitive)
        {
            var pn = Clean(edit.PersonalNumber);
            if (pn != FieldProtectorExtensions.Unreadable && pn != protector.DecryptForDisplay(member.PersonalNumberEncrypted))
            {
                member.PersonalNumberEncrypted = protector.Encrypt(pn);
                member.PersonalNumberLookup = protector.PersonalNumberLookup(pn);
            }
            var account = Clean(edit.BankAccount);
            if (account != FieldProtectorExtensions.Unreadable && account != protector.DecryptForDisplay(member.BankAccountEncrypted))
                member.BankAccountEncrypted = protector.Encrypt(account);
        }
        await db.SaveChangesAsync(ct);
        return [];
    }

    private static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    private static void CheckLength(List<string> errors, string label, string? value, int max)
    {
        if (value is not null && value.Trim().Length > max) errors.Add($"{label} får vara högst {max} tecken.");
    }
}
