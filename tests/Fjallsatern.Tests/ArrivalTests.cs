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
        Assert.Equal((new DateOnly(2026, 12, 7), new DateOnly(2026, 12, 13)), ArrivalService.DatesOf(2026, 50));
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
}
