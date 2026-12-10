using System.Security.Cryptography;
using Fjallsatern.Core.Data;
using Fjallsatern.Core.Domain;
using Fjallsatern.Core.Security;
using Fjallsatern.Core.Services;
using Microsoft.EntityFrameworkCore;

namespace Fjallsatern.Tests;

public class CoOwnerTests
{
    private static readonly AesGcmFieldProtector Protector = new(new FieldProtectorOptions
    {
        EncryptionKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
        LookupKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
    });

    [Fact]
    public async Task New_co_owner_gets_member_and_category_12_ownership()
    {
        using var t = new TestDb();
        await using var db = await t.Factory.CreateAsync(DataScope.Staff);
        var r = await CoOwners.AddAsync(db, Protector, 101, new CoOwnerRequest
        {
            FirstName = "Åsa", LastName = "Ärlig", PersonalNumber = "19680202-0575", Email = "asa@example.se",
        });

        Assert.True(r.Succeeded, string.Join(" ", r.Errors));
        var m = await db.Members.AsNoTracking().Include(x => x.Ownerships).SingleAsync(x => x.Id == r.MemberId);
        Assert.Equal("arlas", m.MemberCode);
        Assert.Equal(Protector.PersonalNumberLookup("680202-0575"), m.PersonalNumberLookup);
        var o = Assert.Single(m.Ownerships);
        Assert.Equal(101, o.ShareId);
        Assert.Equal(OwnerCategory.CoOwner, o.Category);
        // The main owner still has the share and is the one invoiced.
        Assert.True(await db.Ownerships.AnyAsync(x => x.ShareId == 101 && x.MemberId == t.AnnaId && x.Category == OwnerCategory.Invoiced));
    }

    [Fact]
    public async Task Existing_member_can_be_added_once()
    {
        using var t = new TestDb();
        await using var db = await t.Factory.CreateAsync(DataScope.Staff);
        var first = await CoOwners.AddAsync(db, Protector, 101, new CoOwnerRequest { ExistingMemberId = t.BertilId });
        Assert.True(first.Succeeded);
        Assert.Equal(t.BertilId, first.MemberId);
        var again = await CoOwners.AddAsync(db, Protector, 101, new CoOwnerRequest { ExistingMemberId = t.BertilId });
        Assert.False(again.Succeeded);
        Assert.Equal(2, await db.Ownerships.CountAsync(x => x.ShareId == 101));
    }

    [Fact]
    public async Task Member_code_gets_a_number_when_taken()
    {
        using var t = new TestDb();
        await using var db = await t.Factory.CreateAsync(DataScope.Staff);
        // TestDb has "annaa" (Anna A): A + an -> "aan"; make sure a clash adds a number.
        db.Members.Add(new Member { MemberCode = "aan", FirstName = "x" });
        await db.SaveChangesAsync();
        Assert.Equal("aan2", await CoOwners.NewMemberCodeAsync(db, "Anna", "A"));
    }

    [Fact]
    public async Task Duplicate_personnummer_and_member_scope_are_refused()
    {
        using var t = new TestDb();
        await using (var db = await t.Factory.CreateAsync(DataScope.Staff))
        {
            var ok = await CoOwners.AddAsync(db, Protector, 101, new CoOwnerRequest { FirstName = "A", LastName = "B", PersonalNumber = "680202-0575" });
            Assert.True(ok.Succeeded);
            var dup = await CoOwners.AddAsync(db, Protector, 102, new CoOwnerRequest { FirstName = "C", LastName = "D", PersonalNumber = "196802020575" });
            Assert.False(dup.Succeeded);
        }
        await using (var memberDb = await t.Factory.CreateAsync(DataScope.ForMember(t.AnnaId)))
        {
            var r = await CoOwners.AddAsync(memberDb, Protector, 101, new CoOwnerRequest { FirstName = "X", LastName = "Y" });
            Assert.False(r.Succeeded);
        }
    }
}
