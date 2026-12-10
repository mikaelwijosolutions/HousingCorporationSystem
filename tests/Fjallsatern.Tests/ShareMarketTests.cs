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

        var (_, interested) = await market.MineAsync(t.BertilId);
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
        Assert.Equal(ShareMarket.RecordedBy, (await check.OwnershipTransfers.SingleAsync()).RecordedBy);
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
        Ok(await market.ConfirmAsync(t.AnnaId, interestId));
        Ok(await market.ConfirmAsync(t.BertilId, interestId));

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
}
