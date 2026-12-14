using Fjallsatern.Core.Data;
using Fjallsatern.Core.Domain;
using Fjallsatern.Core.Services;
using Microsoft.EntityFrameworkCore;

namespace Fjallsatern.Tests;

public class FeePriceTests
{
    [Fact]
    public async Task New_price_applies_from_year_and_leaves_invoices_alone_by_default()
    {
        using var t = new TestDb();
        await using (var db = await t.Factory.CreateAsync(DataScope.Staff))
        {
            await new InvoiceService().GenerateAsync(db, 2026);
            var result = await new InvoiceService().ChangePricePerWeekAsync(db, 2026, 3500, recalculateUnpaid: false);
            Assert.Equal([2026], result.Years);
            Assert.Equal(0, result.InvoicesRecalculated);
        }
        await using var check = await t.Factory.CreateAsync(DataScope.Staff);
        Assert.Equal(3500, (await check.FeeYears.SingleAsync()).PricePerWeek);
        Assert.Equal([2700m, 5400m], (await check.Invoices.Select(i => i.Amount).ToListAsync()).Order().ToList());
    }

    [Fact]
    public async Task Count_to_generate_matches_what_is_created()
    {
        using var t = new TestDb();
        await using var db = await t.Factory.CreateAsync(DataScope.Staff);
        var invoices = new InvoiceService();
        var expected = await invoices.CountToGenerateAsync(db, 2026);
        Assert.True(expected > 0);
        Assert.Equal(expected, await invoices.GenerateAsync(db, 2026));
        Assert.Equal(0, await invoices.CountToGenerateAsync(db, 2026));
    }

    [Fact]
    public async Task Recalculating_changes_only_unpaid_invoices()
    {
        using var t = new TestDb();
        await using (var db = await t.Factory.CreateAsync(DataScope.Staff))
        {
            await new InvoiceService().GenerateAsync(db, 2026);
            var anna = await db.Invoices.SingleAsync(i => i.MemberId == t.AnnaId);
            anna.PaidOn = new DateOnly(2026, 1, 20);
            await db.SaveChangesAsync();

            var result = await new InvoiceService().ChangePricePerWeekAsync(db, 2026, 3500, recalculateUnpaid: true);
            Assert.Equal(1, result.InvoicesRecalculated);
        }
        await using var check = await t.Factory.CreateAsync(DataScope.Staff);
        Assert.Equal(2700, (await check.Invoices.SingleAsync(i => i.MemberId == t.AnnaId)).Amount);
        Assert.Equal(7000, (await check.Invoices.SingleAsync(i => i.MemberId == t.BertilId)).Amount);
    }

    [Fact]
    public async Task Future_year_is_created_and_earlier_years_keep_their_price()
    {
        using var t = new TestDb();
        await using (var db = await t.Factory.CreateAsync(DataScope.Staff))
        {
            var result = await new InvoiceService().ChangePricePerWeekAsync(db, 2027, 3500, recalculateUnpaid: true);
            Assert.Equal([2027], result.Years);
        }
        await using var check = await t.Factory.CreateAsync(DataScope.Staff);
        var years = await check.FeeYears.OrderBy(f => f.Year).ToListAsync();
        Assert.Equal(2700, years[0].PricePerWeek);
        Assert.Equal(2027, years[1].Year);
        Assert.Equal(3500, years[1].PricePerWeek);
        Assert.Equal(new DateOnly(2027, 1, 31), years[1].DueDate);
    }

    [Fact]
    public async Task Members_cannot_change_the_price()
    {
        using var t = new TestDb();
        await using var db = await t.Factory.CreateAsync(DataScope.ForMember(t.AnnaId));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(
            () => new InvoiceService().ChangePricePerWeekAsync(db, 2026, 3500, recalculateUnpaid: false));
    }
}
