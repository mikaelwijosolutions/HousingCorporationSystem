using System.Security.Cryptography;
using Fjallsatern.Core.Data;
using Fjallsatern.Core.Domain;
using Fjallsatern.Core.Security;
using Fjallsatern.Core.Services;
using Microsoft.EntityFrameworkCore;

namespace Fjallsatern.Tests;

public class ShareTransferTests
{
    private static readonly AesGcmFieldProtector Protector = new(new FieldProtectorOptions
    {
        EncryptionKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
        LookupKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
    });

    private static readonly DateOnly Day = new(2026, 12, 15);

    [Fact]
    public async Task Sells_share_to_new_member_and_keeps_history_and_invoices()
    {
        using var t = new TestDb();
        int ownershipId;
        using (var db = t.Factory.Create(DataScope.Staff))
        {
            ownershipId = (await db.Ownerships.SingleAsync(o => o.MemberId == t.AnnaId)).Id;
            db.Invoices.Add(new Invoice { OwnershipId = ownershipId, MemberId = t.AnnaId, Year = 2026, Weeks = 1, Amount = 2700, DueDate = Day });
            await db.SaveChangesAsync();
        }

        ShareTransferResult result;
        using (var db = t.Factory.Create(DataScope.Staff))
            result = await ShareTransfers.TransferAsync(db, Protector, new ShareTransferRequest
            {
                ShareId = 101,
                LeavingMemberIds = [t.AnnaId],
                FirstName = "Erik",
                LastName = "Ändersson",
                PersonalNumber = "680202-0575",
                TransferredOn = Day,
                PriceText = "150 000 kr",
            }, "admin@example.com");

        Assert.True(result.Succeeded, string.Join(" ", result.Errors));
        Assert.Equal(new[] { "Anna A" }, result.MarkedFormer);

        using var check = t.Factory.Create(DataScope.Staff);
        var buyer = await check.Members.SingleAsync(m => m.Id == result.BuyerMemberId);
        Assert.Equal("ander", buyer.MemberCode);
        Assert.Equal(MemberStatus.Active, buyer.Status);
        Assert.NotNull(buyer.PersonalNumberLookup);

        var row = await check.Ownerships.SingleAsync(o => o.ShareId == 101);
        Assert.Equal(ownershipId, row.Id);
        Assert.Equal(buyer.Id, row.MemberId);
        Assert.Equal(OwnerCategory.Invoiced, row.Category);
        Assert.Equal(Day, row.PurchasedOn);
        Assert.Equal("annaa", row.Seller);
        Assert.Equal(150000m, row.Price);
        Assert.Equal(1, row.OwnerCount);

        // The invoice already sent stays with the seller.
        Assert.Equal(t.AnnaId, (await check.Invoices.SingleAsync()).MemberId);
        Assert.Equal(MemberStatus.Former, (await check.Members.SingleAsync(m => m.Id == t.AnnaId)).Status);

        var log = await check.OwnershipTransfers.SingleAsync();
        Assert.Equal((t.AnnaId, buyer.Id, "0101000000", "150 000 kr"), (log.FromMemberId, log.ToMemberId, log.SearchCode, log.PriceText));
        Assert.Equal("admin@example.com", log.RecordedBy);
    }

    [Fact]
    public async Task Seller_with_co_owner_both_leave_and_seller_with_other_share_stays_active()
    {
        using var t = new TestDb();
        int carlId;
        using (var db = t.Factory.Create(DataScope.Staff))
        {
            var carl = new Member { MemberCode = "carcc", FirstName = "Carl", LastName = "C" };
            db.Members.Add(carl);
            db.Ownerships.Add(new Ownership { Member = carl, ShareId = 101, SearchCode = "0101000000", Category = OwnerCategory.CoOwner });
            // Anna also owns the other share, so she stays a member.
            db.Ownerships.Add(new Ownership { MemberId = t.AnnaId, ShareId = 102, SearchCode = "0102000000", Category = OwnerCategory.CoOwner });
            await db.SaveChangesAsync();
            carlId = carl.Id;
        }

        using (var db = t.Factory.Create(DataScope.Staff))
        {
            var r = await ShareTransfers.TransferAsync(db, Protector, new ShareTransferRequest
            {
                ShareId = 101, LeavingMemberIds = [t.AnnaId, carlId], BuyerMemberId = t.BertilId,
                TransferredOn = Day, PriceText = "gåva",
            }, null);
            Assert.True(r.Succeeded, string.Join(" ", r.Errors));
            Assert.Equal(new[] { "Carl C" }, r.MarkedFormer);
        }

        using var check = t.Factory.Create(DataScope.Staff);
        var rows = await check.Ownerships.Where(o => o.ShareId == 101).ToListAsync();
        var row = Assert.Single(rows);
        Assert.Equal((t.BertilId, OwnerCategory.Invoiced, (decimal?)null), (row.MemberId, row.Category, row.Price));
        Assert.Equal(2, await check.OwnershipTransfers.CountAsync());
        Assert.Equal(MemberStatus.Active, (await check.Members.SingleAsync(m => m.Id == t.AnnaId)).Status);
    }

    [Fact]
    public async Task Refuses_two_huvudagare_and_members()
    {
        using var t = new TestDb();
        int carlId;
        using (var db = t.Factory.Create(DataScope.Staff))
        {
            var carl = new Member { MemberCode = "carcc", FirstName = "Carl", LastName = "C" };
            db.Members.Add(carl);
            db.Ownerships.Add(new Ownership { Member = carl, ShareId = 101, SearchCode = "0101000000", Category = OwnerCategory.CoOwner });
            await db.SaveChangesAsync();
            carlId = carl.Id;
        }

        // Carl (12) sells but Anna (11) stays: the buyer cannot also be 11.
        using (var db = t.Factory.Create(DataScope.Staff))
        {
            var r = await ShareTransfers.TransferAsync(db, Protector, new ShareTransferRequest
            {
                ShareId = 101, LeavingMemberIds = [carlId], BuyerMemberId = t.BertilId, TransferredOn = Day,
                BuyerCategory = OwnerCategory.Invoiced,
            }, null);
            Assert.False(r.Succeeded);
        }

        using (var db = t.Factory.Create(DataScope.ForMember(t.BertilId)))
        {
            var r = await ShareTransfers.TransferAsync(db, Protector, new ShareTransferRequest
            {
                ShareId = 101, LeavingMemberIds = [t.AnnaId], BuyerMemberId = t.BertilId, TransferredOn = Day,
            }, null);
            Assert.False(r.Succeeded);
        }

        using var check = t.Factory.Create(DataScope.Staff);
        Assert.Equal(0, await check.OwnershipTransfers.CountAsync());
        Assert.Equal(t.AnnaId, (await check.Ownerships.SingleAsync(o => o.ShareId == 101 && o.Category == OwnerCategory.Invoiced)).MemberId);
    }

    [Fact]
    public async Task Co_owner_takes_over_main_share()
    {
        using var t = new TestDb();
        int carlId;
        using (var db = t.Factory.Create(DataScope.Staff))
        {
            var carl = new Member { MemberCode = "carcc", FirstName = "Carl", LastName = "C" };
            db.Members.Add(carl);
            db.Ownerships.Add(new Ownership { Member = carl, ShareId = 101, SearchCode = "0101000000", Category = OwnerCategory.CoOwner });
            await db.SaveChangesAsync();
            carlId = carl.Id;
        }

        using (var db = t.Factory.Create(DataScope.Staff))
        {
            var r = await ShareTransfers.TransferAsync(db, Protector, new ShareTransferRequest
            {
                ShareId = 101, LeavingMemberIds = [t.AnnaId], BuyerMemberId = carlId, TransferredOn = Day,
            }, null);
            Assert.True(r.Succeeded, string.Join(" ", r.Errors));
        }

        using var check = t.Factory.Create(DataScope.Staff);
        var row = Assert.Single(await check.Ownerships.Where(o => o.ShareId == 101).ToListAsync());
        Assert.Equal((carlId, OwnerCategory.Invoiced), (row.MemberId, row.Category));
    }

    [Fact]
    public void Parses_prices()
    {
        Assert.Equal(15000m, ShareTransfers.ParsePrice("15 000:-"));
        Assert.Equal(150000m, ShareTransfers.ParsePrice("150000"));
        Assert.Null(ShareTransfers.ParsePrice("gåva"));
    }
}
