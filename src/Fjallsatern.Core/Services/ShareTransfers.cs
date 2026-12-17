using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Fjallsatern.Core.Data;
using Fjallsatern.Core.Domain;
using Fjallsatern.Core.Security;
using Microsoft.EntityFrameworkCore;

namespace Fjallsatern.Core.Services;

/// <summary>What the admin fills in to sell or transfer a share (with all its weeks) to a new owner.</summary>
public sealed class ShareTransferRequest
{
    public int ShareId { get; set; }

    /// <summary>The owners who leave the share: the seller, and the co-owners who sell together with them.</summary>
    public HashSet<int> LeavingMemberIds { get; set; } = [];

    /// <summary>Set to give the share to an existing member; leave null to create a new member from the fields below.</summary>
    public int? BuyerMemberId { get; set; }

    public string FirstName { get; set; } = "";
    public string LastName { get; set; } = "";
    public string? PersonalNumber { get; set; }
    public string? CareOf { get; set; }
    public string? StreetAddress { get; set; }
    public string? PostalAddress { get; set; }
    public string? Email { get; set; }
    public string? Phone { get; set; }
    public string? MobilePhone { get; set; }

    /// <summary>Tillträdesdag.</summary>
    public DateOnly? TransferredOn { get; set; }
    /// <summary>Price as typed, e.g. "150 000" or "gåva". Stored as text like in Access, and as a number when it is one.</summary>
    public string? PriceText { get; set; }
    public string? Note { get; set; }

    /// <summary>11 (huvudägare, invoiced) unless the buyer joins as medägare.</summary>
    public OwnerCategory BuyerCategory { get; set; } = OwnerCategory.Invoiced;

    /// <summary>Mark an owner who has no shares left as Tidigare medlem.</summary>
    public bool MarkFormerWhenNoShares { get; set; } = true;

    /// <summary>When the board approved the transfer and the buyer (stadgar § 5, § 27).</summary>
    public DateOnly? BoardApprovedOn { get; set; }
    /// <summary>Who approved: a board member's login, or what the administrator typed.</summary>
    public string? BoardApprovedBy { get; set; }
}

/// <summary>An unpaid annual fee on a share, which the buyer becomes jointly liable for (stadgar § 25).</summary>
public sealed record UnpaidFee(int Year, decimal Amount, DateOnly DueDate, string MemberName);

/// <summary>Result: the buyer's member id, or the reasons (in Swedish) nothing was saved.</summary>
public sealed record ShareTransferResult(int? BuyerMemberId, IReadOnlyList<string> Errors, IReadOnlyList<string> MarkedFormer,
    IReadOnlyList<int>? TransferIds = null)
{
    /// <summary>The <see cref="OwnershipTransfer"/> rows written, one per owner who left; confirmations are sent for these.</summary>
    public IReadOnlyList<int> Transfers => TransferIds ?? [];
    public bool Succeeded => Errors.Count == 0;
    public static ShareTransferResult Fail(params string[] errors) => new(null, errors, []);
}

/// <summary>
/// Sells or transfers a share to a new owner, as the Access application did by changing the Ägarid on the
/// Ägare row and filling in Andel köpt, Säljare and Pris. The share moves with all its weeks. The seller's
/// ownership row is handed over to the buyer (so earlier invoices stay on the seller, who they were sent to),
/// co-owners who sell along leave the share, and every owner who leaves gets a row in
/// <see cref="OwnershipTransfer"/> so the history is kept.
/// </summary>
public static partial class ShareTransfers
{
    public static readonly OwnerCategory[] BuyerCategories = [OwnerCategory.Invoiced, OwnerCategory.CoOwner, OwnerCategory.Arrival];

    /// <summary>
    /// Unpaid annual fees on the share's current owner rows. The buyer becomes jointly liable with the seller for
    /// them (stadgar § 25), so they are shown before a transfer is approved or carried out.
    /// </summary>
    public static async Task<List<UnpaidFee>> UnpaidFeesAsync(AppDbContext db, int shareId, CancellationToken ct = default)
    {
        if (!db.Scope.IsStaff) return [];
        return (await db.Invoices.AsNoTracking()
                .Where(i => i.PaidOn == null && i.Ownership!.ShareId == shareId)
                .Select(i => new { i.Year, i.Amount, i.DueDate, i.Member!.FirstName, i.Member.LastName })
                .ToListAsync(ct))
            .OrderBy(i => i.Year)
            .Select(i => new UnpaidFee(i.Year, i.Amount, i.DueDate, $"{i.FirstName} {i.LastName}".Trim()))
            .ToList();
    }

    public static async Task<ShareTransferResult> TransferAsync(AppDbContext db, IFieldProtector protector,
        ShareTransferRequest req, string? recordedBy, ShareActor? actor = null, CancellationToken ct = default)
    {
        if (!db.Scope.IsStaff) return ShareTransferResult.Fail("Kräver administratör.");

        var share = await db.Shares.Include(s => s.Ownerships).ThenInclude(o => o.Member)
            .SingleOrDefaultAsync(s => s.Id == req.ShareId, ct);
        if (share is null) return ShareTransferResult.Fail("Andelen finns inte.");

        var errors = new List<string>();
        if (req.TransferredOn is null) errors.Add("Ange datum för tillträdet.");
        if (!BuyerCategories.Contains(req.BuyerCategory)) errors.Add("Välj kategori 11, 12 eller 22 för den nya ägaren.");
        Check(errors, "Pris", req.PriceText, 60);
        Check(errors, "Anmärkning", req.Note, 200);

        var leavingRows = share.Ownerships.Where(o => req.LeavingMemberIds.Contains(o.MemberId)).ToList();
        if (leavingRows.Count == 0) errors.Add("Välj vem som säljer andelen.");
        if (req.LeavingMemberIds.Any(id => leavingRows.All(o => o.MemberId != id)))
            errors.Add("Någon av säljarna äger inte andelen.");

        Member? buyer = null;
        string? newPn = null, newLookup = null;
        if (req.BuyerMemberId is int buyerId)
        {
            if (req.LeavingMemberIds.Contains(buyerId)) errors.Add("Köparen kan inte vara en av säljarna.");
            buyer = await db.Members.SingleOrDefaultAsync(m => m.Id == buyerId, ct);
            if (buyer is null) errors.Add("Köparen finns inte bland medlemmarna.");
        }
        else
        {
            if (string.IsNullOrWhiteSpace(req.FirstName) && string.IsNullOrWhiteSpace(req.LastName))
                errors.Add("Ange förnamn eller efternamn på den nya ägaren.");
            Check(errors, "Förnamn", req.FirstName, 60);
            Check(errors, "Efternamn", req.LastName, 60);
            Check(errors, "c/o", req.CareOf, 60);
            Check(errors, "Adress", req.StreetAddress, 60);
            Check(errors, "Postadress", req.PostalAddress, 60);
            Check(errors, "E-post", req.Email, 100);
            Check(errors, "Telefon", req.Phone, 30);
            Check(errors, "Mobil", req.MobilePhone, 30);
            if (!string.IsNullOrWhiteSpace(req.Email) && !System.Net.Mail.MailAddress.TryCreate(req.Email.Trim(), out _))
                errors.Add("E-postadressen är inte giltig.");
            newPn = Clean(req.PersonalNumber);
            if (newPn is not null)
            {
                newLookup = protector.PersonalNumberLookup(newPn);
                if (newLookup is null) errors.Add("Personnumret ska ha 10 eller 12 siffror, t.ex. 680202-0575.");
                else if (await db.Members.IgnoreQueryFilters().AnyAsync(m => m.PersonalNumberLookup == newLookup, ct))
                    errors.Add("Det finns redan en medlem med det personnumret. Välj Befintlig medlem i stället.");
            }
        }
        if (errors.Count > 0) return new(null, errors, []);

        // One row is kept and handed to the buyer (keeping its id and invoice history): preferably the
        // huvudägare's row. The other rows of the sellers, and the buyer's own earlier rows on the share, go away.
        List<Ownership> buyerRows = buyer is null ? [] : share.Ownerships.Where(o => o.MemberId == buyer.Id).ToList();
        var involved = leavingRows.Concat(buyerRows).ToList();
        var remaining = share.Ownerships.Where(o => !involved.Contains(o)).ToList();
        var involvedIds = involved.Select(o => o.Id).ToList();
        var invoiced = (await db.Invoices.Where(i => involvedIds.Contains(i.OwnershipId))
            .Select(i => i.OwnershipId).Distinct().ToListAsync(ct)).ToHashSet();
        var candidates = leavingRows.OrderBy(o => o.Category == OwnerCategory.Invoiced ? 0 : 1).ThenBy(o => o.Id)
            .Concat(buyerRows.OrderBy(o => o.Category == OwnerCategory.Invoiced ? 0 : 1).ThenBy(o => o.Id));
        var mainRow = candidates.FirstOrDefault(c => involved.All(o => o == c || !invoiced.Contains(o.Id)));
        if (mainRow is null)
            errors.Add("Flera av ägarraderna har fakturor, så de kan inte slås ihop. Rätta fakturorna först.");
        var removedRows = involved.Where(o => o != mainRow).ToList();

        var otherMain = remaining.FirstOrDefault(o => o.Category == OwnerCategory.Invoiced);
        if (req.BuyerCategory == OwnerCategory.Invoiced && otherMain is not null)
            errors.Add($"{otherMain.Member?.FullName} står kvar som huvudägare (11). Ge den nya ägaren kategori 12, eller låt {otherMain.Member?.FullName} sälja också.");
        if (req.BuyerCategory != OwnerCategory.Invoiced && otherMain is null
            && share.Ownerships.Any(o => o.Category == OwnerCategory.Invoiced))
            errors.Add("Andelen får ingen huvudägare (11) som faktureras. Ge den nya ägaren kategori 11.");
        if (errors.Count > 0 || mainRow is null) return new(null, errors, []);

        // A swap runs two transfers in one transaction; otherwise this is its own.
        await using var tx = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(ct) : null;

        if (buyer is null)
        {
            buyer = new Member
            {
                MemberCode = await NewMemberCodeAsync(db, req.FirstName, req.LastName, ct),
                FirstName = req.FirstName.Trim(),
                LastName = req.LastName.Trim(),
                PersonalNumberEncrypted = newPn is null ? null : protector.Encrypt(newPn),
                PersonalNumberLookup = newLookup,
                CareOf = Clean(req.CareOf),
                StreetAddress = Clean(req.StreetAddress),
                PostalAddress = Clean(req.PostalAddress),
                Email = Clean(req.Email),
                Phone = Clean(req.Phone),
                MobilePhone = Clean(req.MobilePhone),
            };
            db.Members.Add(buyer);
            await db.SaveChangesAsync(ct);
        }
        buyer.Status = MemberStatus.Active;
        buyer.IsTemporary = false; // a renter who buys a share is a real member now

        var date = req.TransferredOn!.Value;
        var priceText = Clean(req.PriceText);
        var price = ParsePrice(priceText);
        var note = Clean(req.Note);
        var now = DateTime.UtcNow;
        var boardBy = Clean(req.BoardApprovedBy);
        var written = new List<OwnershipTransfer>();
        var leavers = leavingRows
            .GroupBy(o => o.MemberId)
            .Select(g => g.OrderBy(o => o.Category == OwnerCategory.Invoiced ? 0 : 1).First())
            // Copied now: the main row's Member is about to become the buyer.
            .Select(o => (o.MemberId, o.Member, o.Category))
            .ToList();
        foreach (var row in leavers)
        {
            var t = new OwnershipTransfer
            {
                ShareId = share.Id,
                SearchCode = share.SearchCode,
                FromMemberId = row.MemberId,
                FromName = Truncate(row.Member?.FullName ?? "", 130),
                FromCategory = row.Category,
                ToMemberId = buyer.Id,
                ToName = Truncate(buyer.FullName, 130),
                ToCategory = req.BuyerCategory,
                TransferredOn = date,
                PriceText = priceText,
                Price = price,
                Note = note,
                RecordedAtUtc = now,
                RecordedBy = recordedBy is null ? null : Truncate(recordedBy, 256),
                BoardApprovedOn = req.BoardApprovedOn,
                BoardApprovedBy = boardBy is null ? null : Truncate(boardBy, 256),
                ConfirmationRequired = true,
            };
            db.OwnershipTransfers.Add(t);
            written.Add(t);
        }

        var sellerCodes = string.Join(", ", leavers.Select(o => o.Member?.MemberCode).Where(c => !string.IsNullOrEmpty(c)));
        mainRow.Member = buyer;
        mainRow.MemberId = buyer.Id;
        mainRow.Category = req.BuyerCategory;
        mainRow.PurchasedOn = date;
        mainRow.Seller = sellerCodes.Length == 0 ? null : Truncate(sellerCodes, 60);
        mainRow.PriceText = priceText;
        mainRow.Price = price;
        mainRow.IsPledged = false;
        mainRow.PledgeHolder = null;
        mainRow.Note = note;
        mainRow.UnderInvestigation = false;
        mainRow.NeedsReview = false;
        db.Ownerships.RemoveRange(removedRows);

        var ownersAfter = remaining.Append(mainRow).ToList();
        var count = ownersAfter.Select(o => o.MemberId).Distinct().Count();
        foreach (var o in ownersAfter) o.OwnerCount = count;

        var markedFormer = new List<string>();
        if (req.MarkFormerWhenNoShares)
        {
            var leaverIds = leavers.Select(o => o.MemberId).ToList();
            var stillOwning = await db.Ownerships
                .Where(o => leaverIds.Contains(o.MemberId) && o.ShareId != share.Id)
                .Select(o => o.MemberId).Distinct().ToListAsync(ct);
            foreach (var row in leavers)
            {
                if (stillOwning.Contains(row.MemberId) || row.Member is null) continue;
                row.Member.Status = MemberStatus.Former;
                markedFormer.Add(row.Member.FullName);
            }
        }

        // Open rental offers were the old owner's: take them down. Approved rentals stay with the renter.
        var withdrawn = await RentalService.WithdrawOffersOnTransferAsync(db, share.Id, ct);
        if (withdrawn.Count > 0)
            await ShareLog.AddAsync(db, actor ?? new ShareActor(recordedBy, true), share.Id, "rental.withdrawn",
                $"Uthyrningsuppdrag borttagna vid överlåtelsen: {string.Join(", ", withdrawn)}", buyer.Id, ct: ct);
        await ShareLog.AddAsync(db, actor ?? new ShareActor(recordedBy, true), share.Id, "transfer",
            $"Överläts från {string.Join(", ", leavers.Select(o => o.Member?.FullName))} till {buyer.FullName}"
            + $" ({(int)req.BuyerCategory}), tillträde {date:yyyy-MM-dd}, pris: {priceText ?? "ej angivet"}", buyer.Id, ct: ct);
        await db.SaveChangesAsync(ct);
        if (tx is not null) await tx.CommitAsync(ct);
        return new(buyer.Id, [], markedFormer, written.Select(t => t.Id).ToList());
    }

    /// <summary>
    /// An Ägar-id in the Access style: three letters of the surname and two of the first name, lower case,
    /// without accents (Erik Andersson gives "ander"), with a number added when it is taken.
    /// </summary>
    public static async Task<string> NewMemberCodeAsync(AppDbContext db, string firstName, string lastName, CancellationToken ct = default)
    {
        var stem = (Letters(lastName, 3) + Letters(firstName, 2)) is { Length: > 0 } s ? s : "medl";
        var taken = (await db.Members.IgnoreQueryFilters().Where(m => m.MemberCode.StartsWith(stem))
            .Select(m => m.MemberCode).ToListAsync(ct)).ToHashSet(StringComparer.Ordinal);
        if (!taken.Contains(stem)) return stem;
        for (var i = 2; ; i++)
            if (!taken.Contains(stem + i)) return stem + i;
    }

    /// <summary>"150 000:-" or "150 000 kr" gives 150000; "gåva" gives null.</summary>
    public static decimal? ParsePrice(string? text)
    {
        if (text is null) return null;
        var m = PriceRegex().Match(text);
        if (!m.Success) return null;
        var digits = new string(m.Groups[1].Value.Where(char.IsAsciiDigit).ToArray());
        return decimal.TryParse(digits, CultureInfo.InvariantCulture, out var d) ? d : null;
    }

    [GeneratedRegex(@"^\s*(\d[\d\s .]*)(?:[:,]-?)?\s*(kr)?\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex PriceRegex();

    private static string Letters(string? s, int count)
    {
        var plain = new StringBuilder();
        foreach (var c in (s ?? "").Normalize(NormalizationForm.FormD))
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark && char.IsAsciiLetter(c))
                plain.Append(char.ToLowerInvariant(c));
        return plain.Length <= count ? plain.ToString() : plain.ToString(0, count);
    }

    private static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max];

    private static void Check(List<string> errors, string label, string? value, int max)
    {
        if (value is not null && value.Trim().Length > max) errors.Add($"{label} får vara högst {max} tecken.");
    }
}
