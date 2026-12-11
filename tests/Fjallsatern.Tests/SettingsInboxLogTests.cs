using Fjallsatern.Core.Data;
using Fjallsatern.Core.Domain;
using Fjallsatern.Core.Services;
using Microsoft.EntityFrameworkCore;

namespace Fjallsatern.Tests;

public class SettingsInboxLogTests
{
    private static readonly DateOnly Today = new(2026, 12, 10); // ISO week 50

    [Fact]
    public async Task Settings_have_defaults_and_save()
    {
        using var t = new TestDb();
        var settings = new SystemSettings(t.Raw, new SettingsValues { LinenSetPrice = 250 });
        var s = await settings.GetAsync();
        Assert.Equal(250, s.LinenSetPrice);
        Assert.Equal(120, s.FirewoodCartonPrice);
        Assert.Empty(s.ArrivalRecipients);

        var errors = await settings.SaveAsync(s with { FirewoodCartonPrice = 150, ArrivalEmail = "a@example.com; b@example.com" }, "admin@x.se");
        Assert.Empty(errors);
        var reloaded = await new SystemSettings(t.Raw, new SettingsValues()).GetAsync();
        Assert.Equal(150, reloaded.FirewoodCartonPrice);
        Assert.Equal(250, reloaded.LinenSetPrice); // the default at save time is stored
        Assert.Equal(["a@example.com", "b@example.com"], reloaded.ArrivalRecipients);
    }

    [Fact]
    public async Task Settings_reject_bad_values()
    {
        using var t = new TestDb();
        var settings = new SystemSettings(t.Raw, new SettingsValues());
        var errors = await settings.SaveAsync(new SettingsValues { LinenSetPrice = -1, ArrivalEmail = "inte-en-adress" }, null);
        Assert.Equal(2, errors.Count);
        Assert.Null(await settings.LastChangeAsync());
    }

    [Fact]
    public async Task Member_answers_land_in_the_inbox_until_ticked_off()
    {
        using var t = new TestDb();
        int weekId;
        await using (var db = await t.Factory.CreateAsync(DataScope.Staff))
        {
            db.Weeks.Add(new Week { Number = 50, ValuePoints = 10 });
            var w = new ShareWeek { ShareId = 101, House = 1, WeekNumber = 50 };
            db.ShareWeeks.Add(w);
            await db.SaveChangesAsync();
            weekId = w.Id;
        }
        var svc = new ArrivalService();
        await using (var m = await t.Factory.CreateAsync(DataScope.ForMember(t.AnnaId)))
        {
            await svc.RegisterArrivalAsync(m, weekId, 2026,
                new ArrivalDetails("Anna", null, "070", 2, null, false, 1, 0, null), "Anna A", Today);
            Assert.Equal(0, await svc.CountUnseenAsync(m)); // members never see the inbox
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => svc.GetInboxAsync(m, true));
        }

        await using (var db = await t.Factory.CreateAsync(DataScope.Staff))
        {
            Assert.Equal(1, await svc.CountUnseenAsync(db));
            var row = Assert.Single(await svc.GetInboxAsync(db, includeSeen: false));
            Assert.Equal(1, row.House);
            await svc.SetSeenAsync(db, [row.Notice.Id], true, "admin@x.se");
            Assert.Equal(0, await svc.CountUnseenAsync(db));
            Assert.Empty(await svc.GetInboxAsync(db, includeSeen: false));
            Assert.Single(await svc.GetInboxAsync(db, includeSeen: true));
        }

        // The member sees it was received; changing the answer puts it back in the inbox.
        await using (var m = await t.Factory.CreateAsync(DataScope.ForMember(t.AnnaId)))
        {
            var mine = Assert.Single(await svc.GetMyWeeksAsync(m, Today));
            Assert.NotNull(mine.Notice?.SeenAtUtc);
            await svc.SetAsync(m, weekId, 2026, ArrivalStatus.NotComing, null, "Anna A", Today);
        }
        await using (var db = await t.Factory.CreateAsync(DataScope.Staff))
        {
            Assert.Equal(1, await svc.CountUnseenAsync(db));
            // Staff registering an answer themselves have seen it.
            await svc.SetAsync(db, weekId, 2026, ArrivalStatus.Coming, null, "admin@x.se", Today);
            Assert.Equal(0, await svc.CountUnseenAsync(db));
        }
    }

    [Fact]
    public async Task Member_changes_are_logged_with_who_and_old_and_new_values()
    {
        using var t = new TestDb();
        await using (var db = await t.Factory.CreateAsync(DataScope.Staff))
        {
            db.Actor = "admin@x.se";
            var m = await db.Members.SingleAsync(x => x.Id == t.AnnaId);
            m.Email = "anna@example.com";
            m.FirstName = "Annika";
            m.PersonalNumberEncrypted = "secret-cipher";
            m.IsBoardMember = true;
            await db.SaveChangesAsync();
        }

        await using var check = await t.Factory.CreateAsync(DataScope.Staff);
        var log = await check.MemberChanges.Where(c => c.MemberId == t.AnnaId && c.Actor == "admin@x.se").ToListAsync();
        Assert.Equal(4, log.Count);
        var name = Assert.Single(log, c => c.Field == "Förnamn");
        Assert.Equal(("Anna", "Annika"), (name.OldValue, name.NewValue));
        Assert.Equal("anna@example.com", Assert.Single(log, c => c.Field == "E-post").NewValue);
        Assert.Equal("Ja", Assert.Single(log, c => c.Field == "Sitter i styrelsen").NewValue);
        var pn = Assert.Single(log, c => c.Field == "Personnummer");
        Assert.Null(pn.OldValue);
        Assert.Equal("Tillagt", pn.NewValue); // never the value itself
        Assert.DoesNotContain(log, c => c.NewValue == "secret-cipher" || c.OldValue == "secret-cipher");

        // Members were logged as created by the system when the test database was seeded.
        Assert.Contains(await check.MemberChanges.Where(c => c.MemberId == t.BertilId).ToListAsync(), c => c.Actor == null && c.Field == "Medlem");

        // Only staff can read the log.
        await using var member = await t.Factory.CreateAsync(DataScope.ForMember(t.AnnaId));
        Assert.Empty(await member.MemberChanges.ToListAsync());
    }
}

public class BrandingTests
{
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 0];

    [Fact]
    public async Task Association_details_save_and_logo_upload_accepts_only_images()
    {
        using var t = new TestDb();
        var settings = new SystemSettings(t.Raw, new SettingsValues());
        var s = await settings.GetAsync();
        Assert.Equal("Brf Fjällsätern · Tänndalen", s.NameAndPlace());
        Assert.Equal("img/lodjuret.webp", s.LogoUrl);
        Assert.Null(s.FaviconUrl);

        Assert.Empty(await settings.SaveAsync(s with { AssociationName = "Brf Test", Place = "", Phone = "0684-123 45" }, "admin@x.se"));
        Assert.Contains(await settings.SaveAsync(s with { Website = "fjallsatern.se" }, null), e => e.Contains("Webbplatsen"));
        s = await settings.GetAsync();
        Assert.Equal("Brf Test", s.NameAndPlace());
        Assert.Equal("0684-123 45", s.Phone);

        Assert.NotNull(await settings.SaveFileAsync(SystemSettings.LogoKey, "<html><script>"u8.ToArray(), null));
        Assert.NotNull(await settings.SaveFileAsync("other", Png, null));
        Assert.Null(await settings.SaveFileAsync(SystemSettings.LogoKey, Png, "admin@x.se"));
        s = await settings.GetAsync();
        Assert.StartsWith("branding/logo?v=", s.LogoUrl);
        Assert.Equal("image/png", (await settings.GetFileAsync(SystemSettings.LogoKey))!.ContentType);

        await settings.RemoveFileAsync(SystemSettings.LogoKey);
        Assert.Equal("img/lodjuret.webp", (await settings.GetAsync()).LogoUrl);
    }
}

public class ChangeRequestTests
{
    [Fact]
    public async Task Member_changes_wait_for_an_administrator_and_are_logged()
    {
        using var t = new TestDb();
        await using (var m = await t.Factory.CreateAsync(DataScope.ForMember(t.AnnaId)))
        {
            m.Actor = "Anna A";
            var errors = await MemberChangeRequests.SubmitAsync(m,
                new ContactDetails("Anna", "A", " Storgatan 1 ", null, "anna@example.com", null, null), "Anna A");
            Assert.Empty(errors);
            Assert.Equal(ChangeRequestStatus.Pending, (await MemberChangeRequests.LatestOwnAsync(m))!.Status);
            Assert.Equal(0, await MemberChangeRequests.CountPendingAsync(m));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => MemberChangeRequests.ListAsync(m, false));
            // Nothing changed yet on the member.
            Assert.Null((await m.Members.SingleAsync()).StreetAddress);
            // Bertil can't see Anna's request.
        }
        await using (var b = await t.Factory.CreateAsync(DataScope.ForMember(t.BertilId)))
            Assert.Empty(await b.MemberChangeRequests.ToListAsync());

        await using (var db = await t.Factory.CreateAsync(DataScope.Staff))
        {
            db.Actor = "admin@x.se";
            Assert.Equal(1, await MemberChangeRequests.CountPendingAsync(db));
            var row = Assert.Single(await MemberChangeRequests.ListAsync(db, false));
            var diff = ContactDetails.Diff(row.Current, ContactDetails.Of(row.Request));
            Assert.Equal(["Gatuadress", "E-post"], diff.Select(d => d.Label));
            Assert.Empty(await MemberChangeRequests.ApplyAsync(db, row.Request.Id, "admin@x.se"));
            Assert.NotEmpty(await MemberChangeRequests.ApplyAsync(db, row.Request.Id, "admin@x.se")); // only once
        }

        await using var check = await t.Factory.CreateAsync(DataScope.Staff);
        var anna = await check.Members.SingleAsync(x => x.Id == t.AnnaId);
        Assert.Equal("Storgatan 1", anna.StreetAddress);
        Assert.Equal("anna@example.com", anna.Email);
        var log = await check.MemberChanges.Where(c => c.MemberId == t.AnnaId).ToListAsync();
        Assert.Contains(log, c => c.Field == MemberChangeRequests.LogField && c.NewValue!.StartsWith("Skickad") && c.Actor == "Anna A");
        Assert.Contains(log, c => c.Field == MemberChangeRequests.LogField && c.NewValue!.StartsWith("Genomförd") && c.Actor == "admin@x.se");
        Assert.Contains(log, c => c.Field == "Adress" && c.NewValue == "Storgatan 1" && c.Actor == "admin@x.se");
    }

    [Fact]
    public async Task Rejected_request_keeps_the_member_and_shows_the_reason()
    {
        using var t = new TestDb();
        await using (var m = await t.Factory.CreateAsync(DataScope.ForMember(t.AnnaId)))
        {
            Assert.NotEmpty(await MemberChangeRequests.SubmitAsync(m, new ContactDetails("Anna", "A", null, null, null, null, null), "Anna A"));
            Assert.Empty(await MemberChangeRequests.SubmitAsync(m, new ContactDetails("Annika", "A", null, null, null, "0684-1", null), "Anna A"));
        }
        await using (var db = await t.Factory.CreateAsync(DataScope.Staff))
        {
            var id = Assert.Single(await MemberChangeRequests.ListAsync(db, false)).Request.Id;
            Assert.Empty(await MemberChangeRequests.RejectAsync(db, id, "Fel nummer", "admin@x.se"));
            var anna = await db.Members.SingleAsync(x => x.Id == t.AnnaId);
            Assert.Null(anna.Phone);
            Assert.Equal("Anna", anna.FirstName);
        }
        await using var own = await t.Factory.CreateAsync(DataScope.ForMember(t.AnnaId));
        var latest = await MemberChangeRequests.LatestOwnAsync(own);
        Assert.Equal(ChangeRequestStatus.Rejected, latest!.Status);
        Assert.Equal("Fel nummer", latest.DecisionNote);
    }
}
