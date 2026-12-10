using System.Security.Cryptography;
using ClosedXML.Excel;
using Fjallsatern.Core.Data;
using Fjallsatern.Core.Domain;
using Fjallsatern.Core.Security;
using Fjallsatern.Core.Services;
using Microsoft.EntityFrameworkCore;

namespace Fjallsatern.Tests;

public class MemberEditingTests
{
    private static readonly AesGcmFieldProtector Protector = new(new FieldProtectorOptions
    {
        EncryptionKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
        LookupKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
    });

    private static async Task<MemberEdit> LoadEdit(TestDb t, int id, bool sensitive)
    {
        using var db = t.Factory.Create(DataScope.Staff);
        return MemberEdit.From(await db.Members.SingleAsync(m => m.Id == id), sensitive ? Protector : null);
    }

    [Fact]
    public async Task Saves_fields_and_encrypts_personnummer_and_account()
    {
        using var t = new TestDb();
        var edit = await LoadEdit(t, t.AnnaId, sensitive: true);
        edit.StreetAddress = "  Hägnetvägen 28 ";
        edit.Email = "anna@example.com";
        edit.PersonalNumber = "680202-0575";
        edit.BankAccount = "8327-9 123 456 789";
        edit.IsBoardMember = true;

        using (var db = t.Factory.Create(DataScope.Staff))
            Assert.Empty(await MemberEditing.SaveAsync(db, Protector, t.AnnaId, edit));

        using var check = t.Factory.Create(DataScope.Staff);
        var m = await check.Members.SingleAsync(x => x.Id == t.AnnaId);
        Assert.Equal("Hägnetvägen 28", m.StreetAddress);
        Assert.True(m.IsBoardMember);
        Assert.DoesNotContain("0575", m.PersonalNumberEncrypted);
        Assert.Equal("680202-0575", Protector.Decrypt(m.PersonalNumberEncrypted));
        Assert.Equal(Protector.PersonalNumberLookup("196802020575"), m.PersonalNumberLookup);
        Assert.Equal("8327-9 123 456 789", Protector.Decrypt(m.BankAccountEncrypted));
    }

    [Fact]
    public async Task Without_sensitive_access_personnummer_is_left_alone()
    {
        using var t = new TestDb();
        using (var db = t.Factory.Create(DataScope.Staff))
        {
            var m = await db.Members.SingleAsync(x => x.Id == t.AnnaId);
            m.PersonalNumberEncrypted = Protector.Encrypt("680202-0575");
            m.PersonalNumberLookup = Protector.PersonalNumberLookup("680202-0575");
            await db.SaveChangesAsync();
        }
        var edit = await LoadEdit(t, t.AnnaId, sensitive: false);
        edit.PersonalNumber = "";      // a Skriva user never sees it, so an empty value must not clear it
        edit.Phone = "076-891 7445";
        using (var db = t.Factory.Create(DataScope.Staff))
            Assert.Empty(await MemberEditing.SaveAsync(db, Protector, t.AnnaId, edit));

        using var check = t.Factory.Create(DataScope.Staff);
        var after = await check.Members.SingleAsync(x => x.Id == t.AnnaId);
        Assert.Equal("076-891 7445", after.Phone);
        Assert.Equal("680202-0575", Protector.Decrypt(after.PersonalNumberEncrypted));
    }

    [Fact]
    public async Task Rejects_duplicate_code_bad_email_and_bad_personnummer()
    {
        using var t = new TestDb();
        var edit = await LoadEdit(t, t.AnnaId, sensitive: true);
        edit.MemberCode = "berbb";
        edit.Email = "inte en adress";
        edit.PersonalNumber = "6802";
        using var db = t.Factory.Create(DataScope.Staff);
        var errors = await MemberEditing.SaveAsync(db, Protector, t.AnnaId, edit);
        Assert.Equal(3, errors.Count);
        using var check = t.Factory.Create(DataScope.Staff);
        Assert.Equal("annaa", (await check.Members.SingleAsync(x => x.Id == t.AnnaId)).MemberCode);
    }

    [Fact]
    public async Task Member_scope_cannot_edit_another_member()
    {
        using var t = new TestDb();
        var edit = await LoadEdit(t, t.BertilId, sensitive: false);
        using var db = t.Factory.Create(DataScope.ForMember(t.AnnaId));
        Assert.Equal(new[] { "Medlemmen finns inte." }, await MemberEditing.SaveAsync(db, Protector, t.BertilId, edit));
    }

    [Fact]
    public async Task Export_has_one_row_per_share_follows_filter_and_has_a_filterable_table()
    {
        using var t = new TestDb();
        using (var db = t.Factory.Create(DataScope.Staff))
        {
            (await db.Members.SingleAsync(x => x.Id == t.BertilId)).Status = MemberStatus.Former;
            var anna = await db.Members.SingleAsync(x => x.Id == t.AnnaId);
            anna.Phone = "0701234567";
            anna.PersonalNumberEncrypted = Protector.Encrypt("680202-0575");
            // Anna gets a second share in house 2, weeks 1 and 2.
            var s3 = new Share { Id = 103, House = 2, SearchCode = "0203000000", WeekCount = 2 };
            s3.Weeks.AddRange([new ShareWeek { House = 2, WeekNumber = 2 }, new ShareWeek { House = 2, WeekNumber = 1 }]);
            db.Shares.Add(s3);
            db.Ownerships.Add(new Ownership { MemberId = anna.Id, Share = s3, SearchCode = s3.SearchCode,
                                              Category = OwnerCategory.Invoiced, Price = 7000, PurchasedOn = new DateOnly(2024, 1, 24) });
            await db.SaveChangesAsync();
        }

        using var read = t.Factory.Create(DataScope.Staff);
        var active = await MemberRegister.LoadAsync(read, new MemberFilter());
        Assert.Equal(new[] { "annaa", "annaa" }, active.Select(r => r.Code));
        Assert.Equal(new int?[] { 1, 2 }, active.Select(r => r.House));
        Assert.Equal("1, 2", active[1].Weeks);
        var all = await MemberRegister.LoadAsync(read, new MemberFilter(ShowFormer: true));
        Assert.Equal(3, all.Count);
        Assert.Empty(await MemberRegister.LoadAsync(read, new MemberFilter(Search: "bertil")));
        Assert.Equal(2, (await MemberRegister.LoadAsync(read, new MemberFilter(Search: "6802020575"), Protector)).Count);
        Assert.Empty(await MemberRegister.LoadAsync(read, new MemberFilter(Search: "6802020575")));

        using var wb = new XLWorkbook(new MemoryStream(MemberRegister.ToExcel(all)));
        var ws = wb.Worksheet("Medlemmar");
        var table = Assert.Single(ws.Tables);
        Assert.True(table.ShowAutoFilter);
        Assert.Equal("Ägar-id", ws.Cell(1, 1).GetString());
        Assert.Equal("0701234567", ws.Cell(2, 8).GetString());   // kept as text, leading zero intact
        Assert.Equal("0701234567", ws.Cell(3, 8).GetString());   // member details repeated on each share row
        Assert.Equal(2, ws.Cell(3, 14).GetDouble());
        Assert.Equal(7000, ws.Cell(3, 18).GetDouble());
        Assert.Equal("Tidigare", ws.Cell(4, 12).GetString());
        Assert.DoesNotContain(MemberRegister.Headers, h => h.Contains("Personnummer") || h == "Konto");
    }

    [Fact]
    public void Unreadable_ciphertext_shows_a_note_instead_of_throwing()
    {
        var other = new AesGcmFieldProtector(new FieldProtectorOptions
        {
            EncryptionKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
            LookupKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
        });
        Assert.Equal(FieldProtectorExtensions.Unreadable, Protector.DecryptForDisplay(other.Encrypt("680202-0575")));
        Assert.Null(Protector.DecryptForDisplay(null));
    }

    [Fact]
    public void Empty_export_still_opens()
    {
        using var wb = new XLWorkbook(new MemoryStream(MemberRegister.ToExcel([])));
        Assert.Single(wb.Worksheet(1).Tables);
    }
}
