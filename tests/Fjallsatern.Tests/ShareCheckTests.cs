using Fjallsatern.Core.Data;
using Fjallsatern.Core.Domain;
using Fjallsatern.Core.Services;
using Microsoft.EntityFrameworkCore;

namespace Fjallsatern.Tests;

public class ShareCheckTests
{
    [Fact]
    public void Search_code_and_fraction()
    {
        Assert.Equal("0101000000", ShareChecks.ExpectedSearchCode(1, [1]));
        Assert.Equal("2301495000", ShareChecks.ExpectedSearchCode(23, [1, 49, 50]));
        Assert.Equal("30/895", ShareChecks.FractionText(30, 895));
    }

    [Fact]
    public async Task Finds_cabin_week_owner_and_percent_problems()
    {
        using var t = new TestDb();
        await using (var db = await t.Factory.CreateAsync(DataScope.Staff))
        {
            // TestDb: weeks 1 (30 p) and 2 (14 p), shares 101 (3.353 %) and 102 (1.564 %) in cabin 1, no ShareWeeks.
            db.ShareWeeks.AddRange(
                new ShareWeek { ShareId = 101, House = 1, WeekNumber = 1 },
                new ShareWeek { ShareId = 102, House = 1, WeekNumber = 1 },  // week 1 twice
                new ShareWeek { ShareId = 102, House = 2, WeekNumber = 2 }); // other cabin than the share
            await db.SaveChangesAsync();
        }

        await using var read = await t.Factory.CreateAsync(DataScope.Staff);
        var issues = await ShareChecks.RunAsync(read);

        Assert.Contains(issues, i => i.Kind == ShareIssueKind.CabinTotal && i.House == 1);
        Assert.Contains(issues, i => i.Kind == ShareIssueKind.WeekTwice && i.Text.Contains("vecka 1 "));
        Assert.Contains(issues, i => i.Kind == ShareIssueKind.WeekMissing && i.House == 1 && i.Text.Contains("vecka 2 "));
        Assert.Contains(issues, i => i.Kind == ShareIssueKind.ShareWeeks && i.ShareId == 102 && i.Text.Contains("stuga 2"));
        Assert.Contains(issues, i => i.Kind == ShareIssueKind.PercentDiffers && i.ShareId == 101 && i.Text.Contains("30/44")); // test cabin has only 44 points
        Assert.Contains(issues, i => i.Kind == ShareIssueKind.PersonalNumber && i.ShareId == 101);
    }

    [Fact]
    public async Task Typed_owner_count_is_ignored()
    {
        using var t = new TestDb();
        await using (var db = await t.Factory.CreateAsync(DataScope.Staff))
        {
            foreach (var o in db.Ownerships) o.OwnerCount = 3; // as typed in Access, but only one owner row each
            await db.SaveChangesAsync();
        }

        await using var read = await t.Factory.CreateAsync(DataScope.Staff);
        Assert.DoesNotContain(await ShareChecks.RunAsync(read), i => i.Kind == ShareIssueKind.Owners);
    }

    [Fact]
    public async Task Members_cannot_run_checks()
    {
        using var t = new TestDb();
        await using var db = await t.Factory.CreateAsync(DataScope.ForMember(t.AnnaId));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => ShareChecks.RunAsync(db));
    }
}
