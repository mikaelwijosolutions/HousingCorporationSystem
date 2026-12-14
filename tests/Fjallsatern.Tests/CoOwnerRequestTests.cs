using System.Security.Cryptography;
using Fjallsatern.Core.Data;
using Fjallsatern.Core.Domain;
using Fjallsatern.Core.Security;
using Fjallsatern.Core.Services;
using Microsoft.EntityFrameworkCore;

namespace Fjallsatern.Tests;

/// <summary>A huvudägare asks on Mina sidor to add or remove a delägare; an administrator approves.</summary>
public class CoOwnerRequestTests
{
    private static readonly AesGcmFieldProtector Protector = new(new FieldProtectorOptions
    {
        EncryptionKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
        LookupKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
    });

    private static CoOwnerRequest Carl => new()
    {
        FirstName = "Carl", LastName = "Delägare", PersonalNumber = "19680202-0575", Email = "carl@example.se",
    };

    [Fact]
    public async Task Main_owner_request_is_added_only_after_approval()
    {
        using var t = new TestDb();
        await using (var anna = await t.Factory.CreateAsync(DataScope.ForMember(t.AnnaId)))
        {
            var errors = await CoOwnerChangeRequests.SubmitAddAsync(anna, Protector, 101, Carl, "Anna A");
            Assert.Empty(errors);
            var mine = Assert.Single(await CoOwnerChangeRequests.MySharesAsync(anna));
            Assert.Empty(mine.CoOwners);
            Assert.Equal(ChangeRequestStatus.Pending, Assert.Single(mine.Requests).Status);
        }

        await using var staff = await t.Factory.CreateAsync(DataScope.Staff);
        Assert.Equal(2, await staff.Ownerships.CountAsync());
        Assert.Equal(1, await CoOwnerChangeRequests.CountPendingAsync(staff));
        var row = Assert.Single(await CoOwnerChangeRequests.ListAsync(staff, false));
        var d = await CoOwnerChangeRequests.ApproveAsync(staff, Protector, row.Request.Id, "admin");
        Assert.True(d.Succeeded, string.Join(" ", d.Errors));
        Assert.Equal("carl@example.se", d.InviteEmail);
        var o = await staff.Ownerships.Include(x => x.Member).SingleAsync(x => x.MemberId == d.MemberId);
        Assert.Equal(OwnerCategory.CoOwner, o.Category);
        Assert.Equal(101, o.ShareId);
        Assert.Equal(Protector.PersonalNumberLookup("680202-0575"), o.Member!.PersonalNumberLookup);
        var req = await staff.CoOwnerChangeRequests.SingleAsync();
        Assert.Equal(ChangeRequestStatus.Applied, req.Status);
        Assert.Null(req.PersonalNumberEncrypted);
        Assert.True(await staff.ShareEvents.AnyAsync(e => e.Action == "coowner.added"));

        await using var anna2 = await t.Factory.CreateAsync(DataScope.ForMember(t.AnnaId));
        var share = Assert.Single(await CoOwnerChangeRequests.MySharesAsync(anna2));
        Assert.Equal("Carl Delägare", Assert.Single(share.CoOwners).Name);
        Assert.True(await CoOwnerChangeRequests.IsMainOwnerOfAsync(anna2, t.AnnaId, d.MemberId!.Value));
        Assert.False(await CoOwnerChangeRequests.IsMainOwnerOfAsync(anna2, t.BertilId, d.MemberId!.Value));
    }

    [Fact]
    public async Task Only_the_main_owner_can_ask_and_personnummer_is_required()
    {
        using var t = new TestDb();
        await using var bertil = await t.Factory.CreateAsync(DataScope.ForMember(t.BertilId));
        Assert.NotEmpty(await CoOwnerChangeRequests.SubmitAddAsync(bertil, Protector, 101, Carl, "Bertil"));
        var noPn = Carl;
        noPn.PersonalNumber = null;
        Assert.NotEmpty(await CoOwnerChangeRequests.SubmitAddAsync(bertil, Protector, 102, noPn, "Bertil"));
        // Bertil sees only his own share, and none of Anna's.
        Assert.Equal(102, Assert.Single(await CoOwnerChangeRequests.MySharesAsync(bertil)).ShareId);
        Assert.False(await bertil.CoOwnerChangeRequests.AnyAsync());
    }

    [Fact]
    public async Task Known_personnummer_adds_the_existing_member()
    {
        using var t = new TestDb();
        await using (var staff = await t.Factory.CreateAsync(DataScope.Staff))
        {
            var b = await staff.Members.SingleAsync(m => m.Id == t.BertilId);
            b.PersonalNumberLookup = Protector.PersonalNumberLookup("680202-0575");
            await staff.SaveChangesAsync();
        }
        await using (var anna = await t.Factory.CreateAsync(DataScope.ForMember(t.AnnaId)))
            Assert.Empty(await CoOwnerChangeRequests.SubmitAddAsync(anna, Protector, 101, Carl, "Anna A"));
        await using var s2 = await t.Factory.CreateAsync(DataScope.Staff);
        var row = Assert.Single(await CoOwnerChangeRequests.ListAsync(s2, false));
        Assert.NotNull(row.ExistingMemberName);
        var d = await CoOwnerChangeRequests.ApproveAsync(s2, Protector, row.Request.Id, "admin");
        Assert.True(d.Succeeded, string.Join(" ", d.Errors));
        Assert.Equal(t.BertilId, d.MemberId);
        Assert.Equal(2, await s2.Members.CountAsync()); // no new member: Bertil was reused
    }

    [Fact]
    public async Task Remove_request_takes_the_co_owner_off_after_approval()
    {
        using var t = new TestDb();
        int carlId;
        await using (var staff = await t.Factory.CreateAsync(DataScope.Staff))
            carlId = (await CoOwners.AddAsync(staff, Protector, 101, Carl)).MemberId!.Value;

        await using (var anna = await t.Factory.CreateAsync(DataScope.ForMember(t.AnnaId)))
        {
            Assert.NotEmpty(await CoOwnerChangeRequests.SubmitRemoveAsync(anna, 101, t.AnnaId, "Anna A"));
            Assert.Empty(await CoOwnerChangeRequests.SubmitRemoveAsync(anna, 101, carlId, "Anna A"));
            Assert.NotEmpty(await CoOwnerChangeRequests.SubmitRemoveAsync(anna, 101, carlId, "Anna A"));
        }

        await using var s2 = await t.Factory.CreateAsync(DataScope.Staff);
        var row = Assert.Single(await CoOwnerChangeRequests.ListAsync(s2, false));
        var d = await CoOwnerChangeRequests.ApproveAsync(s2, Protector, row.Request.Id, "admin");
        Assert.True(d.Succeeded, string.Join(" ", d.Errors));
        Assert.Equal("carl@example.se", d.RemovedEmail);
        Assert.Equal("Carl Delägare", d.RemovedName);
        Assert.StartsWith("stuga 1, vecka", d.ShareText);
        Assert.False(await s2.Ownerships.AnyAsync(o => o.MemberId == carlId));
        Assert.Equal(MemberStatus.Former, (await s2.Members.SingleAsync(m => m.Id == carlId)).Status);
        Assert.True(await s2.Ownerships.AnyAsync(o => o.MemberId == t.AnnaId && o.ShareId == 101));
    }

    [Fact]
    public async Task Rejected_request_changes_nothing_and_withdrawn_is_gone()
    {
        using var t = new TestDb();
        await using (var anna = await t.Factory.CreateAsync(DataScope.ForMember(t.AnnaId)))
        {
            Assert.Empty(await CoOwnerChangeRequests.SubmitAddAsync(anna, Protector, 101, Carl, "Anna A"));
            var other = Carl;
            other.PersonalNumber = "197001011234";
            Assert.Empty(await CoOwnerChangeRequests.SubmitAddAsync(anna, Protector, 101, other, "Anna A"));
            var id = (await anna.CoOwnerChangeRequests.OrderBy(r => r.Id).LastAsync()).Id;
            Assert.Empty(await CoOwnerChangeRequests.WithdrawAsync(anna, id, "Anna A"));
        }
        await using var staff = await t.Factory.CreateAsync(DataScope.Staff);
        var row = Assert.Single(await CoOwnerChangeRequests.ListAsync(staff, false));
        Assert.Empty(await CoOwnerChangeRequests.RejectAsync(staff, row.Request.Id, "Fel person", "admin"));
        Assert.Equal(2, await staff.Ownerships.CountAsync());
        Assert.Equal("Fel person", (await staff.CoOwnerChangeRequests.SingleAsync()).DecisionNote);
    }
}
