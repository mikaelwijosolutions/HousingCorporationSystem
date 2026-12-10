using Fjallsatern.Core.Data;
using Fjallsatern.Core.Services;
using Microsoft.EntityFrameworkCore;

namespace Fjallsatern.Tests;

public class IsolationTests
{
    [Fact]
    public async Task Member_sees_only_own_member_row()
    {
        using var t = new TestDb();
        await using var db = await t.Factory.CreateAsync(DataScope.ForMember(t.AnnaId));
        var members = await db.Members.ToListAsync();
        Assert.Single(members);
        Assert.Equal("annaa", members[0].MemberCode);
    }

    [Fact]
    public async Task Member_cannot_load_other_member_by_id()
    {
        using var t = new TestDb();
        await using var db = await t.Factory.CreateAsync(DataScope.ForMember(t.AnnaId));
        Assert.Null(await db.Members.FirstOrDefaultAsync(m => m.Id == t.BertilId));
        Assert.Empty(await db.Ownerships.Where(o => o.MemberId == t.BertilId).ToListAsync());
    }

    [Fact]
    public async Task Member_cannot_reach_other_member_through_navigation()
    {
        using var t = new TestDb();
        await using var db = await t.Factory.CreateAsync(DataScope.ForMember(t.AnnaId));
        // Shares are not personal, but their ownership lists must still be filtered.
        var shares = await db.Shares.Include(s => s.Ownerships).ThenInclude(o => o.Member).ToListAsync();
        var owners = shares.SelectMany(s => s.Ownerships).Select(o => o.MemberId).Distinct().ToList();
        Assert.Equal([t.AnnaId], owners);
    }

    [Fact]
    public async Task Member_sees_only_own_invoices()
    {
        using var t = new TestDb();
        await using (var staff = await t.Factory.CreateAsync(DataScope.Staff))
            Assert.Equal(2, await new InvoiceService().GenerateAsync(staff, 2026));

        await using var db = await t.Factory.CreateAsync(DataScope.ForMember(t.BertilId));
        var invoices = await db.Invoices.ToListAsync();
        Assert.Single(invoices);
        Assert.Equal(5400m, invoices[0].Amount); // 2 weeks x 2700
    }

    [Fact]
    public async Task Unscoped_context_sees_no_personal_data()
    {
        using var t = new TestDb();
        await using var db = await t.Factory.CreateAsync(DataScope.None);
        Assert.Empty(await db.Members.ToListAsync());
        Assert.Empty(await db.Ownerships.ToListAsync());
        Assert.Empty(await db.Invoices.ToListAsync());
        Assert.Empty(await db.Contacts.ToListAsync());
    }

    [Fact]
    public async Task Staff_sees_everything()
    {
        using var t = new TestDb();
        await using var db = await t.Factory.CreateAsync(DataScope.Staff);
        Assert.Equal(2, await db.Members.CountAsync());
        Assert.Equal(1, await db.Contacts.CountAsync());
    }

    [Fact]
    public async Task Member_cannot_generate_invoices()
    {
        using var t = new TestDb();
        await using var db = await t.Factory.CreateAsync(DataScope.ForMember(t.AnnaId));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => new InvoiceService().GenerateAsync(db, 2026));
    }

    [Fact]
    public async Task Generating_twice_does_not_duplicate()
    {
        using var t = new TestDb();
        await using var db = await t.Factory.CreateAsync(DataScope.Staff);
        await new InvoiceService().GenerateAsync(db, 2026);
        Assert.Equal(0, await new InvoiceService().GenerateAsync(db, 2026));
    }
}
