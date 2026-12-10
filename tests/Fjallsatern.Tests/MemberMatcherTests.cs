using System.Security.Cryptography;
using Fjallsatern.Core.Data;
using Fjallsatern.Core.Domain;
using Fjallsatern.Core.Security;
using Fjallsatern.Core.Services;

namespace Fjallsatern.Tests;

public class MemberMatcherTests
{
    private static readonly AesGcmFieldProtector P = new(new FieldProtectorOptions
    {
        EncryptionKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
        LookupKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
    });

    private static async Task<int> AddMember(TestDb t, string code, string pnr, MemberStatus status = MemberStatus.Active)
    {
        await using var db = await t.Factory.CreateAsync(DataScope.Staff);
        var m = new Member { MemberCode = code, PersonalNumberLookup = P.PersonalNumberLookup(pnr), Status = status };
        db.Members.Add(m);
        await db.SaveChangesAsync();
        return m.Id;
    }

    [Fact]
    public async Task Matches_BankID_format_against_Access_format()
    {
        using var t = new TestDb();
        var id = await AddMember(t, "match", "680202-0575");
        await using var db = await t.Factory.CreateAsync(DataScope.None);
        var result = await new MemberMatcher(P).FindAsync(db, "196802020575");
        Assert.Equal(new MemberMatch(MatchOutcome.Found, id), result);
    }

    [Fact]
    public async Task Former_members_cannot_log_in()
    {
        using var t = new TestDb();
        await AddMember(t, "former", "680202-0575", MemberStatus.Former);
        await using var db = await t.Factory.CreateAsync(DataScope.None);
        Assert.Equal(MatchOutcome.NotFound, (await new MemberMatcher(P).FindAsync(db, "196802020575")).Outcome);
    }

    [Fact]
    public async Task Duplicate_personal_number_is_refused()
    {
        using var t = new TestDb();
        await AddMember(t, "dup1", "680202-0575");
        await AddMember(t, "dup2", "680202-0575");
        await using var db = await t.Factory.CreateAsync(DataScope.None);
        Assert.Equal(MatchOutcome.Ambiguous, (await new MemberMatcher(P).FindAsync(db, "196802020575")).Outcome);
    }

    [Fact]
    public async Task Garbage_is_rejected()
    {
        using var t = new TestDb();
        await using var db = await t.Factory.CreateAsync(DataScope.None);
        Assert.Equal(MatchOutcome.InvalidPersonalNumber, (await new MemberMatcher(P).FindAsync(db, "abc")).Outcome);
    }
}
