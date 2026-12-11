using Fjallsatern.Core.Data;
using Fjallsatern.Core.Domain;
using Fjallsatern.Core.Services;
using Microsoft.EntityFrameworkCore;

namespace Fjallsatern.Tests;

public class ArrivalTests
{
    private static readonly DateOnly Today = new(2026, 12, 10); // ISO week 50

    /// <summary>Anna's share 101 has week 50 in house 1, Bertil's share 102 has week 50 in house 2 and week 2 in house 2.</summary>
    private static async Task<(int Anna50, int Bertil50, int Bertil2)> SeedWeeksAsync(TestDb t)
    {
        await using var db = await t.Factory.CreateAsync(DataScope.Staff);
        db.Weeks.Add(new Week { Number = 50, ValuePoints = 10 });
        var a = new ShareWeek { ShareId = 101, House = 1, WeekNumber = 50 };
        var b = new ShareWeek { ShareId = 102, House = 2, WeekNumber = 50 };
        var c = new ShareWeek { ShareId = 102, House = 2, WeekNumber = 2 };
        db.ShareWeeks.AddRange(a, b, c);
        await db.SaveChangesAsync();
        return (a.Id, b.Id, c.Id);
    }

    [Fact]
    public void Week_numbers_follow_iso()
    {
        Assert.Equal((2026, 50), ArrivalService.WeekOf(Today));
        Assert.Equal((2026, 53), ArrivalService.WeekOf(new DateOnly(2026, 12, 31)));
        // Saturday to Saturday: the cabins change on the Saturday before the ISO week.
        Assert.Equal((new DateOnly(2026, 12, 5), new DateOnly(2026, 12, 12)), ArrivalService.DatesOf(2026, 50));
        Assert.Equal((new DateOnly(2027, 1, 9), new DateOnly(2027, 1, 16)), ArrivalService.DatesOf(2027, 2));
        Assert.Equal((2027, 3), ArrivalService.WeekOf(new DateOnly(2027, 1, 16))); // change day: the new week
        Assert.Equal((2027, 2), ArrivalService.WeekOf(new DateOnly(2027, 1, 15)));
    }

    [Fact]
    public async Task Staff_sees_week_with_owners_and_answers()
    {
        using var t = new TestDb();
        var (anna50, _, _) = await SeedWeeksAsync(t);
        await using (var m = await t.Factory.CreateAsync(DataScope.ForMember(t.AnnaId)))
            await new ArrivalService().SetAsync(m, anna50, 2026, ArrivalStatus.Coming, " 4 pers ", "Anna A", Today);

        await using var db = await t.Factory.CreateAsync(DataScope.Staff);
        var rows = await new ArrivalService().GetWeekAsync(db, 2026, 50);
        Assert.Equal([1, 2], rows.Select(r => r.House));
        Assert.Equal(ArrivalStatus.Coming, rows[0].Status);
        Assert.Equal("4 pers", rows[0].Note);
        Assert.Equal("annaa", Assert.Single(rows[0].Owners).MemberCode);
        Assert.Equal(ArrivalStatus.NotAnswered, rows[1].Status);

        // Same week next year has no answer yet.
        Assert.All(await new ArrivalService().GetWeekAsync(db, 2027, 50), r => Assert.Equal(ArrivalStatus.NotAnswered, r.Status));
    }

    [Fact]
    public async Task Occupancy_filters_by_week_house_or_both()
    {
        using var t = new TestDb();
        await SeedWeeksAsync(t);
        await using var db = await t.Factory.CreateAsync(DataScope.Staff);
        var svc = new ArrivalService();
        Assert.Equal(3, (await svc.GetOccupancyAsync(db, null, null)).Count);
        Assert.Equal(2, (await svc.GetOccupancyAsync(db, 50, null)).Count);
        Assert.Equal(2, (await svc.GetOccupancyAsync(db, null, 2)).Count);
        var both = Assert.Single(await svc.GetOccupancyAsync(db, 2, 2));
        Assert.Equal("berbb", Assert.Single(both.Owners).MemberCode);
    }

    [Fact]
    public async Task Member_cannot_see_lists_or_answer_for_others()
    {
        using var t = new TestDb();
        var (_, bertil50, _) = await SeedWeeksAsync(t);
        await using var db = await t.Factory.CreateAsync(DataScope.ForMember(t.AnnaId));
        var svc = new ArrivalService();
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => svc.GetWeekAsync(db, 2026, 50));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => svc.GetOccupancyAsync(db, null, null));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            svc.SetAsync(db, bertil50, 2026, ArrivalStatus.Coming, null, "Anna A", Today));
    }

    [Fact]
    public async Task Member_sees_only_answers_for_own_shares()
    {
        using var t = new TestDb();
        var (anna50, bertil50, _) = await SeedWeeksAsync(t);
        await using (var staff = await t.Factory.CreateAsync(DataScope.Staff))
        {
            await new ArrivalService().SetAsync(staff, anna50, 2026, ArrivalStatus.Coming, null, "admin", Today);
            await new ArrivalService().SetAsync(staff, bertil50, 2026, ArrivalStatus.NotComing, null, "admin", Today);
        }
        await using var db = await t.Factory.CreateAsync(DataScope.ForMember(t.AnnaId));
        var n = Assert.Single(await db.ArrivalNotices.ToListAsync());
        Assert.Equal(anna50, n.ShareWeekId);
    }

    [Fact]
    public async Task Member_weeks_roll_to_next_year_once_passed()
    {
        using var t = new TestDb();
        var (_, bertil50, bertil2) = await SeedWeeksAsync(t);
        await using var db = await t.Factory.CreateAsync(DataScope.ForMember(t.BertilId));
        var svc = new ArrivalService();
        var weeks = await svc.GetMyWeeksAsync(db, Today);
        Assert.Equal([(bertil50, 2026), (bertil2, 2027)], weeks.Select(w => (w.ShareWeekId, w.Year)));

        await svc.SetAsync(db, bertil2, 2027, ArrivalStatus.NotComing, null, "Bertil B", Today);
        Assert.Equal(ArrivalStatus.NotComing, (await svc.GetMyWeeksAsync(db, Today))[1].Status);

        // Answering a week that has already ended is refused; clearing an answer removes it.
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            svc.SetAsync(db, bertil2, 2026, ArrivalStatus.Coming, null, "Bertil B", Today));
        await svc.SetAsync(db, bertil2, 2027, ArrivalStatus.NotAnswered, null, "Bertil B", Today);
        Assert.Empty(await db.ArrivalNotices.ToListAsync());
    }

    [Fact]
    public async Task Unscoped_context_sees_no_answers()
    {
        using var t = new TestDb();
        var (anna50, _, _) = await SeedWeeksAsync(t);
        await using (var staff = await t.Factory.CreateAsync(DataScope.Staff))
            await new ArrivalService().SetAsync(staff, anna50, 2026, ArrivalStatus.Coming, null, "admin", Today);
        await using var db = await t.Factory.CreateAsync(DataScope.None);
        Assert.Empty(await db.ArrivalNotices.ToListAsync());
    }

    private static ArrivalDetails Form(int guests = 4) =>
        new(" Carl C ", "carl@example.com", "070-1", guests, "abc123", true, 2, 1, "Kommer sent");

    [Fact]
    public async Task Arrival_form_marks_coming_and_keeps_details()
    {
        using var t = new TestDb();
        var (anna50, _, _) = await SeedWeeksAsync(t);
        var svc = new ArrivalService();
        await using (var m = await t.Factory.CreateAsync(DataScope.ForMember(t.AnnaId)))
        {
            await svc.SetAsync(m, anna50, 2026, ArrivalStatus.NotComing, null, "Anna A", Today);
            await svc.RegisterArrivalAsync(m, anna50, 2026, Form(), "Anna A", Today);
        }

        await using var db = await t.Factory.CreateAsync(DataScope.Staff);
        var row = (await svc.GetWeekAsync(db, 2026, 50))[0];
        Assert.Equal(ArrivalStatus.Coming, row.Status);
        Assert.Equal("Kommer sent", row.Note);
        var n = row.Notice!;
        Assert.Equal(("Carl C", 4, "ABC123", true, 2, 1), (n.GuestName, n.Guests!.Value, n.CarRegistration, n.Pets!.Value, n.LinenSets, n.FirewoodCartons));
        Assert.Equal(t.AnnaId, n.UpdatedByMemberId);

        // A later plain answer from staff keeps the form details.
        await svc.SetAsync(db, anna50, 2026, ArrivalStatus.Coming, "Ringt", "admin", Today);
        Assert.Equal("Carl C", (await svc.GetWeekAsync(db, 2026, 50))[0].Notice!.GuestName);
    }

    [Fact]
    public async Task Arrival_form_checks_owner_dates_and_numbers()
    {
        using var t = new TestDb();
        var (anna50, bertil50, _) = await SeedWeeksAsync(t);
        var svc = new ArrivalService();
        await using var m = await t.Factory.CreateAsync(DataScope.ForMember(t.AnnaId));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => svc.RegisterArrivalAsync(m, bertil50, 2026, Form(), "Anna A", Today));
        await Assert.ThrowsAsync<InvalidOperationException>(() => svc.RegisterArrivalAsync(m, anna50, 2026, Form(), "Anna A", new DateOnly(2026, 12, 14)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => svc.RegisterArrivalAsync(m, anna50, 2026, Form(guests: 0), "Anna A", Today));
    }

    [Fact]
    public async Task Check_out_only_around_the_week_and_only_own_weeks()
    {
        using var t = new TestDb();
        var (anna50, bertil50, bertil2) = await SeedWeeksAsync(t);
        var svc = new ArrivalService();
        var done = new CheckOutDetails(true, true, false, true, "Trasig lampa", "Bertil B", null, null);

        await using (var m = await t.Factory.CreateAsync(DataScope.ForMember(t.BertilId)))
        {
            // Week 50 is on now; week 2 of 2026 ended long ago and week 2 of 2027 is far off.
            var weeks = await svc.GetMyCheckOutWeeksAsync(m, Today);
            Assert.Equal([(bertil50, 2026)], weeks.Select(w => (w.ShareWeekId, w.Year)));
            // Two weeks after the end is still fine, not after that.
            Assert.Single(await svc.GetMyCheckOutWeeksAsync(m, new DateOnly(2026, 12, 26)));
            Assert.Empty(await svc.GetMyCheckOutWeeksAsync(m, new DateOnly(2026, 12, 27)));

            await svc.CheckOutAsync(m, bertil50, 2026, done, "Bertil B", Today);
            await svc.CheckOutAsync(m, bertil50, 2026, done with { EverythingPaid = true }, "Bertil B", Today);
            await Assert.ThrowsAsync<InvalidOperationException>(() => svc.CheckOutAsync(m, bertil2, 2026, done, "Bertil B", Today));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => svc.CheckOutAsync(m, anna50, 2026, done, "Bertil B", Today));
            Assert.True((await svc.GetMyCheckOutWeeksAsync(m, Today))[0].CheckOut!.EverythingPaid);
        }

        await using (var a = await t.Factory.CreateAsync(DataScope.ForMember(t.AnnaId)))
            Assert.Empty(await a.CheckOutReports.ToListAsync());

        await using var db = await t.Factory.CreateAsync(DataScope.Staff);
        var rows = await svc.GetWeekAsync(db, 2026, 50);
        Assert.Null(rows[0].CheckOut);
        Assert.Equal("Trasig lampa", rows[1].CheckOut!.Message);
        Assert.Single(await db.CheckOutReports.ToListAsync());
    }
}
