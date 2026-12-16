using System.Security.Cryptography;
using Fjallsatern.Core.Data;
using Fjallsatern.Core.Domain;
using Fjallsatern.Core.Security;
using Fjallsatern.Core.Services;
using Microsoft.EntityFrameworkCore;

namespace Fjallsatern.Tests;

/// <summary>The board's duties from the bylaws (stadgar 2019): confirmations after transfers (§ 26) and kallelse (§ 17).</summary>
public class BylawsTests
{
    private static readonly AesGcmFieldProtector Protector = new(new FieldProtectorOptions
    {
        EncryptionKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
        LookupKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
    });

    private static readonly DateOnly Day = new(2027, 2, 1);

    [Fact]
    public async Task Transfer_waits_for_confirmation_to_seller_and_buyer_until_marked_sent()
    {
        using var t = new TestDb();
        ShareTransferResult result;
        using (var db = t.Factory.Create(DataScope.Staff))
            result = await ShareTransfers.TransferAsync(db, Protector, new ShareTransferRequest
            {
                ShareId = 101, LeavingMemberIds = [t.AnnaId], BuyerMemberId = t.BertilId, TransferredOn = Day,
                BoardApprovedOn = new DateOnly(2027, 1, 20), BoardApprovedBy = "Styrelsemöte 2027-01-20",
            }, "admin@example.com");
        Assert.True(result.Succeeded, string.Join(" ", result.Errors));
        var id = Assert.Single(result.Transfers);

        using var staff = t.Factory.Create(DataScope.Staff);
        var todo = await TransferConfirmations.PendingAsync(staff);
        Assert.Equal(new[] { (true, t.AnnaId), (false, t.BertilId) }, todo.Select(x => (x.ToSeller, x.MemberId)));
        Assert.Equal(2, await TransferConfirmations.CountPendingAsync(staff));

        var toSeller = await TransferConfirmations.LetterAsync(staff, id, toSeller: true);
        Assert.Contains(toSeller!.Paragraphs, p => p.Contains("avförts som bostadsrättshavare för andelen och som medlem"));
        Assert.Contains(toSeller.Paragraphs, p => p.Contains("2027-01-20"));
        Assert.Contains(toSeller.Paragraphs, p => p.Contains("medlems- och lägenhetsförteckning"));
        Assert.Equal("Anna A", toSeller.Name);

        Assert.True(await TransferConfirmations.MarkSentAsync(staff, id, true, TransferConfirmations.ByLetter));
        Assert.True(await TransferConfirmations.MarkSentAsync(staff, id, false, TransferConfirmations.ByEmail));
        Assert.Empty(await TransferConfirmations.PendingAsync(staff));
        var row = await staff.OwnershipTransfers.SingleAsync();
        Assert.Equal(("Brev", "E-post", "Styrelsemöte 2027-01-20"), (row.FromConfirmedVia, row.ToConfirmedVia, row.BoardApprovedBy));

        // Members never see the list.
        using var member = t.Factory.Create(DataScope.ForMember(t.AnnaId));
        Assert.Empty(await TransferConfirmations.PendingAsync(member));
    }

    [Fact]
    public async Task Seller_who_keeps_another_share_stays_member_in_the_letter()
    {
        using var t = new TestDb();
        using (var db = t.Factory.Create(DataScope.Staff))
        {
            db.Ownerships.Add(new Ownership { MemberId = t.AnnaId, ShareId = 102, SearchCode = "0102000000", Category = OwnerCategory.CoOwner });
            await db.SaveChangesAsync();
        }
        ShareTransferResult result;
        using (var db = t.Factory.Create(DataScope.Staff))
            result = await ShareTransfers.TransferAsync(db, Protector, new ShareTransferRequest
            {
                ShareId = 101, LeavingMemberIds = [t.AnnaId], BuyerMemberId = t.BertilId, TransferredOn = Day,
            }, "admin@example.com");
        Assert.True(result.Succeeded, string.Join(" ", result.Errors));
        using var staff = t.Factory.Create(DataScope.Staff);
        var letter = await TransferConfirmations.LetterAsync(staff, result.Transfers.Single(), toSeller: false);
        Assert.Contains(letter!.Paragraphs, p => p.Contains("fortfarande medlem"));
    }

    [Fact]
    public async Task Kallelse_goes_by_email_only_to_members_who_approved_it()
    {
        using var t = new TestDb();
        using (var db = t.Factory.Create(DataScope.Staff))
        {
            var anna = await db.Members.SingleAsync(m => m.Id == t.AnnaId);
            anna.Email = "anna@example.com";
            var bertil = await db.Members.SingleAsync(m => m.Id == t.BertilId);
            bertil.Email = "bertil@example.com";
            // A renter and a former member are not called.
            db.Members.Add(new Member { MemberCode = "hyrar", FirstName = "Hyr", LastName = "Gäst", IsTemporary = true });
            db.Members.Add(new Member { MemberCode = "tidig", FirstName = "Tidig", LastName = "Medlem", Status = MemberStatus.Former });
            await db.SaveChangesAsync();
        }

        // The member chooses on Mina sidor, in their own scope.
        using (var own = t.Factory.Create(DataScope.ForMember(t.AnnaId)))
            Assert.Null(await MeetingNotice.SetEmailConsentAsync(own, t.AnnaId, true));

        using var staff = t.Factory.Create(DataScope.Staff);
        var all = await MeetingNotice.RecipientsAsync(staff);
        Assert.Equal(new[] { ("Anna A", true), ("Bertil B", false) }, all.Select(r => (r.Name, r.ByEmail)));
        Assert.Contains(await staff.MemberChanges.ToListAsync(), c => c.Field == "Kallelse via e-post godkänd" && c.MemberId == t.AnnaId);

        // No e-mail address, no e-mail consent.
        var bertilRow = await staff.Members.SingleAsync(m => m.Id == t.BertilId);
        bertilRow.Email = null;
        await staff.SaveChangesAsync();
        Assert.NotNull(await MeetingNotice.SetEmailConsentAsync(staff, t.BertilId, true));

        Assert.Null(await MeetingNotice.SetEmailConsentAsync(staff, t.AnnaId, false));
        Assert.All(await MeetingNotice.RecipientsAsync(staff), r => Assert.False(r.ByEmail));
    }
}
