using System.Security.Cryptography;
using Fjallsatern.Core.Data;
using Fjallsatern.Core.Domain;
using Fjallsatern.Core.Security;
using Fjallsatern.Core.Services;
using Microsoft.EntityFrameworkCore;

namespace Fjallsatern.Tests;

public class RentalTests
{
    private static readonly DateOnly Today = new(2026, 12, 10); // week 50

    private static readonly AesGcmFieldProtector Protector = new(new FieldProtectorOptions
    {
        EncryptionKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
        LookupKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
    });

    /// <summary>
    /// Anna's share 101 has week 2 in house 1. The association (category 22) owns share 103 with week 2 and
    /// week 3 in house 3.
    /// </summary>
    private static async Task<(int Anna2, int Assoc2, int Assoc3)> SeedAsync(TestDb t)
    {
        await using var db = await t.Factory.CreateAsync(DataScope.Staff);
        db.Weeks.Add(new Week { Number = 3, ValuePoints = 10 });
        var s3 = new Share { Id = 103, House = 3, SearchCode = "0302030000", SharePercent = 2m, WeekCount = 2 };
        db.Shares.Add(s3);
        var brf = new Member { MemberCode = "brffs", FirstName = "Brf", LastName = "Fjällsätern" };
        db.Members.Add(brf);
        db.Ownerships.Add(new Ownership { Member = brf, Share = s3, SearchCode = s3.SearchCode, Category = OwnerCategory.Arrival });
        var a = new ShareWeek { ShareId = 101, House = 1, WeekNumber = 2 };
        var b = new ShareWeek { ShareId = 103, House = 3, WeekNumber = 2 };
        var c = new ShareWeek { ShareId = 103, House = 3, WeekNumber = 3 };
        db.ShareWeeks.AddRange(a, b, c);
        // Anna has a personnummer and e-mail in the register.
        var anna = await db.Members.SingleAsync(m => m.Id == t.AnnaId);
        anna.PersonalNumberEncrypted = Protector.Encrypt("19680202-0575");
        anna.PersonalNumberLookup = Protector.PersonalNumberLookup("19680202-0575");
        anna.Email = "anna@example.se";
        await db.SaveChangesAsync();
        // Only weeks put out for rental are public: put the association's out for 2027.
        // The preview shown in the confirmation dialog lists exactly the weeks that are then put out.
        var preview = await RentalService.AssociationWeeksToOfferAsync(db, 2027, Today);
        Assert.Equal([b.Id, c.Id], preview.Select(w => w.Id));
        Assert.Equal(2, await RentalService.OfferAssociationWeeksAsync(db, 2027, "admin", Today));
        Assert.Empty(await RentalService.AssociationWeeksToOfferAsync(db, 2027, Today));
        return (a.Id, b.Id, c.Id);
    }

    private static RentalApplication Application(string pn, string email, params string[] keys) => new()
    {
        FirstName = "Cecilia", LastName = "Hyrgäst", PersonalNumber = pn, StreetAddress = "Storgatan 1",
        PostalAddress = "123 45 Staden", Email = email, MobilePhone = "070-123 45 67", GdprAccepted = true,
        WeekKeys = [.. keys],
    };

    [Fact]
    public async Task Public_list_has_only_weeks_put_out_for_rental()
    {
        using var t = new TestDb();
        var (anna2, assoc2, assoc3) = await SeedAsync(t);
        await using var staff = await t.Factory.CreateAsync(DataScope.Staff);

        var available = await RentalService.GetAvailableAsync(staff, Today);
        var keys = available.Select(w => w.Key).ToList();
        Assert.Equal([$"{assoc2}:2027", $"{assoc3}:2027"], keys);
        Assert.All(available, w => Assert.True(w.AssociationWeek));
        // The association's weeks of 2028 are not put out, so they are not shown (they are within the horizon).
        Assert.DoesNotContain(keys, k => k.EndsWith(":2028"));
        // Putting them out again adds nothing.
        Assert.Equal(0, await RentalService.OfferAssociationWeeksAsync(staff, 2027, "admin", Today));
        Assert.DoesNotContain(keys, k => k.StartsWith($"{anna2}:"));

        // Anna puts her week out; then it is listed, and gone again when she takes it back.
        int offerId;
        await using (var m = await t.Factory.CreateAsync(DataScope.ForMember(t.AnnaId)))
            offerId = await RentalService.OfferAsync(m, anna2, 2027, "Vi åker inte i år", "Anna A", Today);
        var offered = Assert.Single(await RentalService.GetAvailableAsync(staff, Today), w => w.ShareWeekId == anna2);
        Assert.False(offered.AssociationWeek);
        Assert.Equal(new DateOnly(2027, 1, 9), offered.Start);

        await using (var m = await t.Factory.CreateAsync(DataScope.ForMember(t.AnnaId)))
            await RentalService.WithdrawOfferAsync(m, offerId);
        Assert.DoesNotContain(await RentalService.GetAvailableAsync(staff, Today), w => w.ShareWeekId == anna2);
    }

    [Fact]
    public async Task Administrator_puts_an_owners_week_out_for_them()
    {
        using var t = new TestDb();
        var (anna2, _, _) = await SeedAsync(t);
        await using (var staff = await t.Factory.CreateAsync(DataScope.Staff))
            await RentalService.OfferAsync(staff, anna2, 2027, null, "Anna A (via admin@x.se)", Today, forMemberId: t.AnnaId);

        // Anna sees it on Mina sidor as hers, and can take it back herself.
        await using var anna = await t.Factory.CreateAsync(DataScope.ForMember(t.AnnaId));
        var week = Assert.Single(await new ArrivalService().GetMyWeeksAsync(anna, Today), w => w.ShareWeekId == anna2);
        Assert.Equal(WeekRental.OfferedOut, week.Rental);
        Assert.Equal(t.AnnaId, (await anna.RentalOffers.SingleAsync()).OfferedByMemberId);
        await RentalService.WithdrawOfferAsync(anna, week.OfferId!.Value);
    }

    [Fact]
    public async Task Association_weeks_can_be_put_out_for_a_period()
    {
        using var t = new TestDb();
        var (_, assoc2, assoc3) = await SeedAsync(t); // puts out 2027
        await using var staff = await t.Factory.CreateAsync(DataScope.Staff);

        // One week: only weeks whose stay starts in the period, here week 2 of 2028 (Saturday 2028-01-08).
        var week = ArrivalService.DatesOf(2028, 2).Start;
        var preview = await RentalService.AssociationWeeksToOfferAsync(staff, week, week, Today);
        Assert.Equal((assoc2, 2028), (Assert.Single(preview).Week.Id, preview[0].Year));
        Assert.Equal(1, await RentalService.OfferAssociationWeeksAsync(staff, week, week, "admin", Today));

        // A month covering both weeks: week 2 is already out, so only week 3 is added.
        Assert.Equal(1, await RentalService.OfferAssociationWeeksAsync(staff, new DateOnly(2028, 1, 1), new DateOnly(2028, 1, 31), "admin", Today));
        Assert.True(await staff.RentalOffers.AnyAsync(o => o.ShareWeekId == assoc3 && o.Year == 2028 && o.Status == RentalOfferStatus.Open));
        // Periods already passed give nothing.
        Assert.Empty(await RentalService.AssociationWeeksToOfferAsync(staff, new DateOnly(2026, 1, 1), new DateOnly(2026, 12, 1), Today));
    }

    [Fact]
    public async Task Search_lists_weeks_and_puts_out_the_chosen_ones()
    {
        using var t = new TestDb();
        var (anna2, assoc2, assoc3) = await SeedAsync(t); // association's 2027 weeks are out
        await using var staff = await t.Factory.CreateAsync(DataScope.Staff);
        var jan2027 = new OfferSearch(new DateOnly(2027, 1, 1), new DateOnly(2027, 1, 31), Owners: OfferSearchOwners.All);

        // Everything in January 2027 is found; the association's weeks are already out and can't be chosen.
        var found = await RentalService.SearchWeeksAsync(staff, jan2027, Today);
        Assert.Equal(new[] { anna2, assoc2, assoc3 }.Order(), found.Select(f => f.ShareWeekId).Order());
        Assert.All(found.Where(f => f.AssociationWeek), f => Assert.Equal("Redan utlagd", f.Blocked));
        var annas = Assert.Single(found, f => f.CanOffer);
        Assert.Equal((anna2, t.AnnaId, "Anna A"), (annas.ShareWeekId, annas.OwnerMemberId, annas.Owners));

        // Filters: owner text, cabin, only the association's.
        Assert.Single(await RentalService.SearchWeeksAsync(staff, jan2027 with { Owner = "ANNA" }, Today));
        Assert.Empty(await RentalService.SearchWeeksAsync(staff, jan2027 with { House = 2 }, Today));
        Assert.Equal(2, (await RentalService.SearchWeeksAsync(staff, jan2027 with { Owners = OfferSearchOwners.Association }, Today)).Count);
        Assert.Single(await RentalService.SearchWeeksAsync(staff, jan2027 with { Owners = OfferSearchOwners.Members }, Today));

        // Putting out the chosen week keeps it as Anna's; blocked rows are skipped.
        Assert.Equal(1, await RentalService.OfferWeeksAsync(staff, found, "admin@x.se", Today));
        var offer = await staff.RentalOffers.SingleAsync(o => o.ShareWeekId == anna2);
        Assert.Equal((t.AnnaId, "Anna A (via admin@x.se)"), (offer.OfferedByMemberId, offer.OfferedBy));
        Assert.DoesNotContain(await RentalService.SearchWeeksAsync(staff, jan2027, Today), f => f.CanOffer);
        // Doing it again adds nothing.
        Assert.Equal(0, await RentalService.OfferWeeksAsync(staff, [annas], "admin@x.se", Today));
    }

    [Fact]
    public async Task Transfer_takes_down_open_offers_but_keeps_rentals()
    {
        using var t = new TestDb();
        var (anna2, assoc2, assoc3) = await SeedAsync(t);
        await using (var m = await t.Factory.CreateAsync(DataScope.ForMember(t.AnnaId)))
            await RentalService.OfferAsync(m, anna2, 2027, null, "Anna A", Today);
        await using var staff = await t.Factory.CreateAsync(DataScope.Staff);
        var sent = await RentalService.SubmitAsync(staff, Protector, Application("19900101-1234", "c@example.se", $"{assoc2}:2027"), Today);
        var req = await staff.RentalRequests.Include(r => r.Weeks).SingleAsync();
        Assert.Empty(await RentalService.ApproveAsync(staff, req.Id, [req.Weeks[0].Id], 5000, null, "admin"));

        var info = await RentalService.ForTransferAsync(staff, 103, Today);
        Assert.Equal(["stuga 3, vecka 3 2027"], info.OffersToRemove);
        Assert.Single(info.BookingsKept);

        var brffs = await staff.Members.Where(x => x.MemberCode == "brffs").Select(x => x.Id).SingleAsync();
        foreach (var (shareId, seller) in new[] { (101, t.AnnaId), (103, brffs) })
        {
            var r = await ShareTransfers.TransferAsync(staff, Protector, new ShareTransferRequest
            {
                ShareId = shareId, LeavingMemberIds = [seller], BuyerMemberId = t.BertilId,
                BuyerCategory = OwnerCategory.Invoiced, TransferredOn = Today,
            }, "admin");
            Assert.True(r.Succeeded, string.Join(", ", r.Errors));
        }

        var offers = await staff.RentalOffers.AsNoTracking().ToListAsync();
        Assert.Equal(RentalOfferStatus.Withdrawn, offers.Single(o => o.ShareWeekId == anna2).Status);
        Assert.Equal(RentalOfferStatus.Withdrawn, offers.Single(o => o.ShareWeekId == assoc3).Status);
        Assert.Equal(RentalOfferStatus.Rented, offers.Single(o => o.ShareWeekId == assoc2).Status);
        Assert.Empty(await RentalService.GetAvailableAsync(staff, Today));
        Assert.True(await RentalService.IsRentedAsync(staff, assoc2, 2027));
        Assert.Contains(await staff.ShareEvents.ToListAsync(), e => e.Action == "rental.withdrawn" && e.ShareId == 101);

        // The renter still has the week; the new owner sees it as rented out.
        await using var renter = await t.Factory.CreateAsync(DataScope.ForMember(sent.MemberId!.Value));
        Assert.Equal(WeekRental.Rented, Assert.Single(await new ArrivalService().GetMyWeeksAsync(renter, Today)).Rental);
        await using var bertil = await t.Factory.CreateAsync(DataScope.ForMember(t.BertilId));
        Assert.Equal(WeekRental.RentedOut,
            (await new ArrivalService().GetMyWeeksAsync(bertil, Today)).Single(w => w.ShareWeekId == assoc2).Rental);
    }

    [Fact]
    public async Task Only_owners_can_put_a_week_out()
    {
        using var t = new TestDb();
        var (anna2, _, _) = await SeedAsync(t);
        await using var bertil = await t.Factory.CreateAsync(DataScope.ForMember(t.BertilId));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => RentalService.OfferAsync(bertil, anna2, 2027, null, "Bertil", Today));
        // Nor a week that has already started.
        await using var anna = await t.Factory.CreateAsync(DataScope.ForMember(t.AnnaId));
        await Assert.ThrowsAsync<InvalidOperationException>(() => RentalService.OfferAsync(anna, anna2, 2026, null, "Anna", Today));
    }

    [Fact]
    public async Task New_person_becomes_temporary_member_with_a_pending_request()
    {
        using var t = new TestDb();
        var (_, assoc2, assoc3) = await SeedAsync(t);
        await using var staff = await t.Factory.CreateAsync(DataScope.Staff);

        var result = await RentalService.SubmitAsync(staff, Protector,
            Application("19900101-1234", "cecilia@example.se", $"{assoc2}:2027", $"{assoc3}:2027"), Today);

        Assert.True(result.Succeeded, string.Join(", ", result.Errors));
        Assert.True(result.LoginReady);
        var member = await staff.Members.SingleAsync(m => m.Id == result.MemberId);
        Assert.True(member.IsTemporary);
        Assert.Equal(MemberStatus.Active, member.Status);
        Assert.Equal("cecilia@example.se", member.Email);
        Assert.Equal(Protector.PersonalNumberLookup("9001011234"), member.PersonalNumberLookup);
        var request = await staff.RentalRequests.Include(r => r.Weeks).SingleAsync();
        Assert.Equal(RentalRequestStatus.Pending, request.Status);
        Assert.True(request.CreatedMember);
        Assert.Equal(RentalService.GdprVersion, request.GdprVersion);
        Assert.All(request.Weeks, w => Assert.Equal(member.Id, w.MemberId));
        Assert.Equal(2, request.Weeks.Count);
    }

    [Fact]
    public async Task Form_is_checked_and_only_available_weeks_can_be_asked_for()
    {
        using var t = new TestDb();
        var (anna2, assoc2, _) = await SeedAsync(t);
        await using var staff = await t.Factory.CreateAsync(DataScope.Staff);

        var noGdpr = Application("19900101-1234", "c@example.se", $"{assoc2}:2027");
        noGdpr.GdprAccepted = false;
        noGdpr.MobilePhone = "";
        var r1 = await RentalService.SubmitAsync(staff, Protector, noGdpr, Today);
        Assert.Contains(r1.Errors, e => e.Contains("personuppgifter"));
        Assert.Contains(r1.Errors, e => e.Contains("mobilnummer"));

        // Anna's week is not out for rental.
        var r2 = await RentalService.SubmitAsync(staff, Protector, Application("19900101-1234", "c@example.se", $"{anna2}:2027"), Today);
        Assert.False(r2.Succeeded);
        Assert.Empty(await staff.RentalRequests.ToListAsync());
        Assert.False(await staff.Members.AnyAsync(m => m.IsTemporary));
    }

    [Fact]
    public async Task Known_personnummer_is_linked_but_never_changes_the_register_or_gets_a_login_for_another_email()
    {
        using var t = new TestDb();
        var (_, assoc2, _) = await SeedAsync(t);
        await using var staff = await t.Factory.CreateAsync(DataScope.Staff);

        var result = await RentalService.SubmitAsync(staff, Protector, Application("680202-0575", "someone@else.se", $"{assoc2}:2027"), Today);

        Assert.True(result.Succeeded);
        Assert.Equal(t.AnnaId, result.MemberId);
        Assert.False(result.LoginReady);
        var anna = await staff.Members.SingleAsync(m => m.Id == t.AnnaId);
        Assert.Equal("anna@example.se", anna.Email);
        Assert.Equal("Anna", anna.FirstName);
        Assert.False(anna.IsTemporary);
        var request = await staff.RentalRequests.SingleAsync();
        Assert.False(request.CreatedMember);
        Assert.NotNull(request.Remark);
        Assert.Equal("someone@else.se", request.Email);

        // With the register's own e-mail a login may be made.
        var again = await RentalService.SubmitAsync(staff, Protector, Application("680202-0575", "ANNA@example.se", $"{assoc2}:2027"), Today);
        Assert.True(again.LoginReady);
    }

    [Fact]
    public async Task Approved_week_is_the_renters_on_mina_sidor_and_closed_to_others()
    {
        using var t = new TestDb();
        var (anna2, _, _) = await SeedAsync(t);
        await using (var m = await t.Factory.CreateAsync(DataScope.ForMember(t.AnnaId)))
            await RentalService.OfferAsync(m, anna2, 2027, null, "Anna A", Today);
        await using var staff = await t.Factory.CreateAsync(DataScope.Staff);
        var sent = await RentalService.SubmitAsync(staff, Protector, Application("19900101-1234", "c@example.se", $"{anna2}:2027"), Today);
        var other = await RentalService.SubmitAsync(staff, Protector, Application("19850505-5555", "d@example.se", $"{anna2}:2027"), Today);
        var request = await staff.RentalRequests.Include(r => r.Weeks).SingleAsync(r => r.Id == sent.RequestId);

        Assert.Empty(await RentalService.ApproveAsync(staff, request.Id, [request.Weeks[0].Id], 4500, "Välkommen!", "admin@x.se"));

        var renterId = sent.MemberId!.Value;
        await using (var renter = await t.Factory.CreateAsync(DataScope.ForMember(renterId)))
        {
            var week = Assert.Single(await new ArrivalService().GetMyWeeksAsync(renter, Today));
            Assert.Equal(WeekRental.Rented, week.Rental);
            Assert.Equal((1, 2, 2027), (week.House, week.WeekNumber, week.Year));
            await new ArrivalService().RegisterArrivalAsync(renter, anna2, 2027,
                new ArrivalDetails("Cecilia", null, "0701234567", 4, null, false, 0, 0, null), "Cecilia Hyrgäst", Today);
            Assert.Equal(ArrivalStatus.Coming, Assert.Single(await renter.ArrivalNotices.ToListAsync()).Status);
            var mine = Assert.Single(await renter.RentalRequests.ToListAsync());
            Assert.Equal(4500m, mine.Fee);
        }

        // The owner sees the week as rented out, without the renter's arrival details, and can't answer for it.
        await using (var anna = await t.Factory.CreateAsync(DataScope.ForMember(t.AnnaId)))
        {
            var week = Assert.Single(await new ArrivalService().GetMyWeeksAsync(anna, Today), w => w.ShareWeekId == anna2);
            Assert.Equal(WeekRental.RentedOut, week.Rental);
            Assert.Null(week.Notice);
            Assert.False(week.IsMine);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                new ArrivalService().SetAsync(anna, anna2, 2027, ArrivalStatus.Coming, null, "Anna", Today));
            Assert.Empty(await anna.RentalRequests.ToListAsync());
        }

        Assert.Equal(RentalOfferStatus.Rented, (await staff.RentalOffers.SingleAsync(o => o.ShareWeekId == anna2)).Status);
        Assert.DoesNotContain(await RentalService.GetAvailableAsync(staff, Today), w => w.ShareWeekId == anna2);

        // The second request for the same week can't be approved, and the list says why.
        var row = Assert.Single(await RentalService.ListAsync(staff, false));
        Assert.Equal(other.RequestId, row.Request.Id);
        Assert.NotNull(Assert.Single(row.Weeks).Conflict);
        Assert.NotEmpty(await RentalService.ApproveAsync(staff, row.Request.Id, [row.Weeks[0].Week.Id], null, null, "admin@x.se"));
        Assert.Empty(await RentalService.DeclineAsync(staff, row.Request.Id, "Tyvärr redan uthyrd.", "admin@x.se"));
        var declined = await staff.RentalRequests.Include(r => r.Weeks).SingleAsync(r => r.Id == other.RequestId);
        Assert.Equal(RentalRequestStatus.Declined, declined.Status);
        Assert.All(declined.Weeks, w => Assert.Equal(RentalWeekStatus.Declined, w.Status));
    }

    [Fact]
    public async Task Members_never_see_each_others_requests_and_only_staff_decide()
    {
        using var t = new TestDb();
        var (_, assoc2, _) = await SeedAsync(t);
        await using (var staff = await t.Factory.CreateAsync(DataScope.Staff))
            await RentalService.SubmitAsync(staff, Protector, Application("680202-0575", "anna@example.se", $"{assoc2}:2027"), Today);

        await using var bertil = await t.Factory.CreateAsync(DataScope.ForMember(t.BertilId));
        Assert.Empty(await bertil.RentalRequests.ToListAsync());
        Assert.Empty(await bertil.RentalRequestWeeks.ToListAsync());
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => RentalService.ListAsync(bertil, true));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => RentalService.ApproveAsync(bertil, 1, [1], null, null, "x"));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => RentalService.GetAvailableAsync(bertil, Today));

        await using var anna = await t.Factory.CreateAsync(DataScope.ForMember(t.AnnaId));
        Assert.Single(await anna.RentalRequests.ToListAsync());
    }
}
