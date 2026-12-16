using System.Security.Cryptography;
using Fjallsatern.Core.Data;
using Fjallsatern.Core.Domain;
using Fjallsatern.Core.Security;
using Fjallsatern.Core.Services;
using Microsoft.EntityFrameworkCore;

namespace Fjallsatern.Tests;

public class ShareMarketTests
{
    private static readonly AesGcmFieldProtector Protector = new(new FieldProtectorOptions
    {
        EncryptionKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
        LookupKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
    });

    private static readonly ShareActor Board = new("Styrelseledamot (styrelsen)", false);

    private static void Ok(MarketResult r) => Assert.True(r.Succeeded, string.Join(" ", r.Errors));

    [Fact]
    public async Task Sale_is_transferred_only_when_both_have_confirmed()
    {
        using var t = new TestDb();
        var market = new ShareMarket(t.Factory, Protector);

        Ok(await market.CreateListingAsync(t.AnnaId, 101, ListingKind.Sale, "150 000 kr", "Fin vecka"));
        var listing = Assert.Single(await market.ListingsAsync(t.BertilId));
        Assert.False(listing.IsMine);
        Assert.Null(listing.SellerContact); // who sells is not shown before a deal

        var reg = await market.RegisterInterestAsync(t.BertilId, listing.Id, null, "140 000", "Hej!");
        Ok(reg);
        Assert.Equal(new[] { t.AnnaId }, reg.Event!.NotifyMemberIds);

        var (mine, _) = await market.MineAsync(t.AnnaId);
        var interest = Assert.Single(Assert.Single(mine).Interests);
        Assert.Null(interest.Contact);
        Ok(await market.AcceptInterestAsync(t.AnnaId, interest.Id));

        // The board must approve the transfer before the parties can confirm it (stadgar § 27).
        Assert.False((await market.ConfirmAsync(t.BertilId, interest.Id)).Succeeded);
        var pending = Assert.Single(await market.BoardPendingAsync());
        Assert.Equal((t.BertilId, true), (pending.BuyerMemberId, pending.BuyerOwnsShares));
        var approved = await market.BoardApproveAsync(interest.Id, Board);
        Ok(approved);
        Assert.Equal(MarketEventKind.BoardApproved, approved.Event!.Kind);
        Assert.Empty(await market.BoardPendingAsync());

        var (_, interested) = await market.MineAsync(t.BertilId);
        Assert.True(interested[0].MyInterest!.BoardApproved);
        Assert.Equal("Anna A", Assert.Single(interested).SellerContact?.Name);
        Assert.Equal("140 000", interested[0].MyInterest!.AgreedPriceText);

        var first = await market.ConfirmAsync(t.BertilId, interest.Id);
        Ok(first);
        Assert.Equal(MarketEventKind.Confirmed, first.Event!.Kind);
        using (var db = t.Factory.Create(DataScope.Staff))
            Assert.Equal(t.AnnaId, (await db.Ownerships.SingleAsync(o => o.ShareId == 101)).MemberId);

        var done = await market.ConfirmAsync(t.AnnaId, interest.Id);
        Ok(done);
        Assert.Equal(MarketEventKind.Completed, done.Event!.Kind);

        using var check = t.Factory.Create(DataScope.Staff);
        var row = await check.Ownerships.SingleAsync(o => o.ShareId == 101);
        Assert.Equal((t.BertilId, "140 000", 140000m), (row.MemberId, row.PriceText, row.Price));
        Assert.Equal(ListingStatus.Completed, (await check.ShareListings.SingleAsync()).Status);
        var transfer = await check.OwnershipTransfers.SingleAsync();
        Assert.Equal(ShareMarket.RecordedBy, transfer.RecordedBy);
        Assert.Equal("Styrelseledamot (styrelsen)", transfer.BoardApprovedBy);
        Assert.NotNull(transfer.BoardApprovedOn);
        Assert.True(transfer.ConfirmationRequired);
        Assert.Equal(new[] { transfer.Id }, done.Event.TransferIds);
        Assert.Equal(MemberStatus.Former, (await check.Members.SingleAsync(m => m.Id == t.AnnaId)).Status);
        Assert.Empty(await market.ListingsAsync(t.BertilId));
    }

    [Fact]
    public async Task Swap_moves_both_shares()
    {
        using var t = new TestDb();
        var market = new ShareMarket(t.Factory, Protector);
        Ok(await market.CreateListingAsync(t.AnnaId, 101, ListingKind.Swap, "Ingen", "Vill ha vecka 2"));
        var listingId = (await market.ListingsAsync(t.BertilId, ListingKind.Swap)).Single().Id;

        Assert.False((await market.RegisterInterestAsync(t.BertilId, listingId, null, null, null)).Succeeded);
        Assert.False((await market.RegisterInterestAsync(t.BertilId, listingId, 101, null, null)).Succeeded);
        Ok(await market.RegisterInterestAsync(t.BertilId, listingId, 102, "Jag betalar 5 000", null));

        var interestId = (await market.MineAsync(t.AnnaId)).Mine.Single().Interests.Single().Id;
        Ok(await market.AcceptInterestAsync(t.AnnaId, interestId));
        Ok(await market.BoardApproveAsync(interestId, Board));
        Ok(await market.ConfirmAsync(t.AnnaId, interestId));
        var swapDone = await market.ConfirmAsync(t.BertilId, interestId);
        Ok(swapDone);
        Assert.Equal(2, swapDone.Event!.TransferIds!.Count);

        using var check = t.Factory.Create(DataScope.Staff);
        Assert.Equal(t.BertilId, (await check.Ownerships.SingleAsync(o => o.ShareId == 101)).MemberId);
        Assert.Equal(t.AnnaId, (await check.Ownerships.SingleAsync(o => o.ShareId == 102)).MemberId);
        Assert.Equal(2, await check.OwnershipTransfers.CountAsync());
        Assert.True(await check.Members.AllAsync(m => m.Status == MemberStatus.Active));
    }

    [Fact]
    public async Task Only_the_owner_manages_the_listing()
    {
        using var t = new TestDb();
        var market = new ShareMarket(t.Factory, Protector);

        Assert.False((await market.CreateListingAsync(t.BertilId, 101, ListingKind.Sale, null, null)).Succeeded);
        Ok(await market.CreateListingAsync(t.AnnaId, 101, ListingKind.Sale, null, null));
        Assert.False((await market.CreateListingAsync(t.AnnaId, 101, ListingKind.Sale, null, null)).Succeeded);
        var listingId = (await market.ListingsAsync(t.AnnaId)).Single().Id;

        Assert.False((await market.RegisterInterestAsync(t.AnnaId, listingId, null, null, null)).Succeeded);
        Ok(await market.RegisterInterestAsync(t.BertilId, listingId, null, null, null));
        Assert.False((await market.RegisterInterestAsync(t.BertilId, listingId, null, null, null)).Succeeded);

        var interestId = (await market.MineAsync(t.AnnaId)).Mine.Single().Interests.Single().Id;
        Assert.False((await market.AcceptInterestAsync(t.BertilId, interestId)).Succeeded);
        Assert.False((await market.WithdrawListingAsync(t.BertilId, listingId)).Succeeded);
        Assert.False((await market.ConfirmAsync(t.BertilId, interestId)).Succeeded); // not accepted yet

        var withdrawn = await market.WithdrawListingAsync(t.AnnaId, listingId);
        Ok(withdrawn);
        Assert.Equal(new[] { t.BertilId }, withdrawn.Event!.NotifyMemberIds);

        using var check = t.Factory.Create(DataScope.Staff);
        Assert.Equal(InterestStatus.Cancelled, (await check.ShareInterests.SingleAsync()).Status);
        Assert.Equal(t.AnnaId, (await check.Ownerships.SingleAsync(o => o.ShareId == 101)).MemberId);
    }

    [Fact]
    public async Task Members_see_listings_but_only_their_own_interests()
    {
        using var t = new TestDb();
        var market = new ShareMarket(t.Factory, Protector);
        Ok(await market.CreateListingAsync(t.AnnaId, 101, ListingKind.Sale, null, null));
        var listingId = (await market.ListingsAsync(t.AnnaId)).Single().Id;
        Ok(await market.RegisterInterestAsync(t.BertilId, listingId, null, null, null));

        using var none = t.Factory.Create(DataScope.None);
        Assert.Empty(await none.ShareListings.ToListAsync());
        using var other = t.Factory.Create(DataScope.ForMember(999));
        Assert.Single(await other.ShareListings.ToListAsync());
        Assert.Empty(await other.ShareInterests.ToListAsync());
        using var seller = t.Factory.Create(DataScope.ForMember(t.AnnaId));
        Assert.Single(await seller.ShareInterests.ToListAsync());
    }

    [Fact]
    public async Task Everything_is_logged_with_who_did_it()
    {
        using var t = new TestDb();
        var market = new ShareMarket(t.Factory, Protector);
        var admin = new ShareActor("admin@example.com", true);
        Ok(await market.CreateListingAsync(t.AnnaId, 101, ListingKind.Sale, "100 000", null, admin));
        var listingId = (await market.ListingsAsync(t.AnnaId)).Single().Id;
        Ok(await market.RegisterInterestAsync(t.BertilId, listingId, null, null, null, new ShareActor("bertil", false)));
        var interestId = (await market.MineAsync(t.AnnaId)).Mine.Single().Interests.Single().Id;
        Ok(await market.AcceptInterestAsync(t.AnnaId, interestId, admin));
        Ok(await market.BoardApproveAsync(interestId, Board));
        Ok(await market.ConfirmAsync(t.AnnaId, interestId, admin));
        Ok(await market.ConfirmAsync(t.BertilId, interestId, new ShareActor("bertil", false)));

        using var db = t.Factory.Create(DataScope.Staff);
        var log = await db.ShareEvents.OrderBy(e => e.Id).ToListAsync();
        Assert.Equal(new[] { "listing.created", "interest.registered", "interest.accepted", "board.approved", "deal.confirmed", "deal.confirmed", "transfer", "deal.completed" },
                     log.Select(e => e.Action));
        Assert.All(log, e => Assert.Equal((int?)101, e.ShareId));
        var created = log[0];
        Assert.Equal(("admin@example.com", true, t.AnnaId, "Anna A", "0101000000"),
                     (created.Actor, created.ByAdministrator, created.MemberId!.Value, created.MemberName, created.SearchCode));
        Assert.False(log[1].ByAdministrator);
        Assert.Equal("Styrelseledamot (styrelsen)", log[3].Actor);
        Assert.Equal(ShareMarket.RecordedBy, log[6].Actor);

        // Members never see the log.
        using var member = t.Factory.Create(DataScope.ForMember(t.BertilId));
        Assert.Empty(await member.ShareEvents.ToListAsync());
    }

    [Fact]
    public async Task Several_shares_are_listed_together_or_not_at_all()
    {
        using var t = new TestDb();
        using (var db = t.Factory.Create(DataScope.Staff))
        {
            db.Ownerships.Add(new Ownership { MemberId = t.AnnaId, ShareId = 102, SearchCode = "0102000000", Category = OwnerCategory.Invoiced });
            db.Ownerships.Remove(await db.Ownerships.SingleAsync(o => o.MemberId == t.BertilId));
            await db.SaveChangesAsync();
        }
        var market = new ShareMarket(t.Factory, Protector);
        Assert.Equal(2, (await market.OwnSharesAsync(t.AnnaId)).Count);

        // Bertil owns neither: nothing is listed.
        Assert.False((await market.CreateListingsAsync(t.BertilId, [(101, "1"), (102, "1")], ListingKind.Sale, null)).Succeeded);

        Ok(await market.CreateListingsAsync(t.AnnaId, [(101, "120 000"), (102, "120 000")], ListingKind.Sale, "Säljer båda"));
        var listed = await market.ListingsAsync(t.BertilId);
        Assert.Equal(2, listed.Count);
        Assert.All(listed, l => Assert.Equal("120 000", l.PriceText));

        // Listing them again fails as a whole.
        Assert.False((await market.CreateListingsAsync(t.AnnaId, [(101, null)], ListingKind.Sale, null)).Succeeded);
        using var check = t.Factory.Create(DataScope.Staff);
        Assert.Equal(2, await check.ShareEvents.CountAsync(e => e.Action == "listing.created"));
    }

    [Fact]
    public void Member_filter_can_show_only_the_board()
    {
        var f = new MemberFilter(OnlyBoard: true);
        Assert.True(f.Matches("A", "a", null, false, false, null, board: true));
        Assert.False(f.Matches("A", "a", null, false, false, null, board: false));
    }

    [Fact]
    public async Task The_association_sells_its_own_weeks_but_not_cleaning_weeks()
    {
        using var t = new TestDb();
        int brffs;
        using (var db = t.Factory.Create(DataScope.Staff))
        {
            var assoc = new Member { MemberCode = "brffs", FirstName = "BRF", LastName = "Fjällsätern" };
            db.Members.Add(assoc);
            var own = await db.Ownerships.SingleAsync(o => o.ShareId == 102);
            own.Member = assoc; own.Category = OwnerCategory.Arrival;        // 22: the association's own week
            var anna = await db.Ownerships.SingleAsync(o => o.ShareId == 101);
            anna.Member = assoc; anna.Category = OwnerCategory.Excluded;     // 10: städvecka
            await db.SaveChangesAsync();
            brffs = assoc.Id;
        }
        var market = new ShareMarket(t.Factory, Protector);
        Assert.Equal(new[] { 102 }, (await market.OwnSharesAsync(brffs)).Select(s => s.ShareId));
        Assert.False((await market.CreateListingAsync(brffs, 101, ListingKind.Sale, null, null)).Succeeded);
        Ok(await market.CreateListingAsync(brffs, 102, ListingKind.Sale, "90 000", null));

        var listingId = (await market.ListingsAsync(t.AnnaId)).Single().Id;
        Ok(await market.RegisterInterestAsync(t.AnnaId, listingId, null, null, null));
        var interestId = (await market.MineAsync(brffs)).Mine.Single().Interests.Single().Id;
        Ok(await market.AcceptInterestAsync(brffs, interestId));
        Ok(await market.BoardApproveAsync(interestId, Board));
        Ok(await market.ConfirmAsync(brffs, interestId));
        Ok(await market.ConfirmAsync(t.AnnaId, interestId));

        using var check = t.Factory.Create(DataScope.Staff);
        var row = await check.Ownerships.SingleAsync(o => o.ShareId == 102);
        Assert.Equal((t.AnnaId, OwnerCategory.Invoiced), (row.MemberId, row.Category));
        Assert.Equal(brffs, (await check.Ownerships.SingleAsync(o => o.ShareId == 101)).MemberId);
    }

    [Fact]
    public async Task Board_can_decline_with_a_reason_and_the_listing_opens_again()
    {
        using var t = new TestDb();
        var market = new ShareMarket(t.Factory, Protector);
        Ok(await market.CreateListingAsync(t.AnnaId, 101, ListingKind.Sale, "100 000", null));
        var listingId = (await market.ListingsAsync(t.BertilId)).Single().Id;
        Ok(await market.RegisterInterestAsync(t.BertilId, listingId, null, null, null));
        var interestId = (await market.MineAsync(t.AnnaId)).Mine.Single().Interests.Single().Id;
        Ok(await market.AcceptInterestAsync(t.AnnaId, interestId));

        Assert.False((await market.BoardDeclineAsync(interestId, "  ", Board)).Succeeded); // a reason is required
        var declined = await market.BoardDeclineAsync(interestId, "Köparen har obetalda skulder till föreningen", Board);
        Ok(declined);
        Assert.Equal(MarketEventKind.BoardDeclined, declined.Event!.Kind);
        Assert.Equal(new[] { t.BertilId, t.AnnaId }, declined.Event.NotifyMemberIds);
        Assert.Equal("Köparen har obetalda skulder till föreningen", declined.Event.Reason);

        var (_, interested) = await market.MineAsync(t.BertilId);
        Assert.Equal(InterestStatus.BoardDeclined, interested.Single().MyInterest!.Status);
        Assert.Equal(ListingStatus.Open, interested.Single().Status);
        Assert.False((await market.ConfirmAsync(t.BertilId, interestId)).Succeeded);
        Assert.False((await market.BoardApproveAsync(interestId, Board)).Succeeded);
        using var db = t.Factory.Create(DataScope.Staff);
        Assert.Equal(0, await ShareMarket.CountBoardPendingAsync(db));
        Assert.Equal(t.AnnaId, (await db.Ownerships.SingleAsync(o => o.ShareId == 101)).MemberId);
    }

    [Fact]
    public async Task Parties_and_board_see_unpaid_fees_on_the_share()
    {
        using var t = new TestDb();
        var market = new ShareMarket(t.Factory, Protector);
        using (var db = t.Factory.Create(DataScope.Staff))
        {
            var o = await db.Ownerships.SingleAsync(x => x.ShareId == 101);
            db.Invoices.Add(new Invoice { OwnershipId = o.Id, MemberId = o.MemberId, Year = 2026, Weeks = 1, Amount = 2700, DueDate = new DateOnly(2026, 1, 31) });
            await db.SaveChangesAsync();
        }
        Ok(await market.CreateListingAsync(t.AnnaId, 101, ListingKind.Sale, "100 000", null));
        var listingId = (await market.ListingsAsync(t.BertilId)).Single().Id;
        Assert.False((await market.ListingsAsync(t.BertilId)).Single().HasUnpaidFees); // not before a deal
        Ok(await market.RegisterInterestAsync(t.BertilId, listingId, null, null, null));
        var interestId = (await market.MineAsync(t.AnnaId)).Mine.Single().Interests.Single().Id;
        Ok(await market.AcceptInterestAsync(t.AnnaId, interestId));

        Assert.True((await market.MineAsync(t.BertilId)).Interested.Single().HasUnpaidFees);
        Assert.True((await market.MineAsync(t.AnnaId)).Mine.Single().HasUnpaidFees);
        var fee = Assert.Single(Assert.Single(await market.BoardPendingAsync()).UnpaidFees);
        Assert.Equal((2026, 2700m, "Anna A"), (fee.Year, fee.Amount, fee.MemberName));
    }
}
