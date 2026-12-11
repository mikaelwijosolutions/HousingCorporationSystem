using System.Security.Cryptography;
using Fjallsatern.Core.Data;
using Fjallsatern.Core.Domain;
using Fjallsatern.Core.Security;
using Fjallsatern.Core.Services.AccessSync;
using Fjallsatern.Import;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Fjallsatern.Tests;

/// <summary>Comparing an updated Access database with the app, and applying approved changes.</summary>
public class AccessSyncTests
{
    private static readonly AesGcmFieldProtector Protector = new(new FieldProtectorOptions
    {
        EncryptionKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
        LookupKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
    });

    private static readonly string Fixtures = Path.Combine(AppContext.BaseDirectory, "Fixtures");

    /// <summary>A database imported from the fixture CSVs, like production was imported from the Access file.</summary>
    private static async Task<(SqliteConnection, ScopedDbContextFactory)> ImportedDb()
    {
        var conn = new SqliteConnection("DataSource=:memory:");
        conn.Open();
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(conn).Options;
        var factory = new ScopedDbContextFactory(new Inner(options));
        await using var db = await factory.CreateAsync(DataScope.Staff);
        await db.Database.EnsureCreatedAsync();
        await new AccessImporter(Protector).ImportAsync(db, Fixtures);
        return (conn, factory);
    }

    /// <summary>The fixture tables as rows, to be changed by a test as if Access had been edited.</summary>
    private static Dictionary<string, List<Dictionary<string, string>>> Tables() =>
        AccessData.Tables.ToDictionary(t => t, t => Csv.Read(Path.Combine(Fixtures, t + ".csv")));

    private static async Task<AppDbContext> Open(ScopedDbContextFactory f, string? actor = "admin@example.com")
    {
        var db = await f.CreateAsync(DataScope.Staff);
        db.Actor = actor;
        return db;
    }

    [Fact]
    public async Task Same_data_as_the_import_gives_no_changes()
    {
        var (conn, factory) = await ImportedDb();
        using var _ = conn;
        await using var db = await Open(factory);
        var result = await AccessSync.CompareAsync(db, Protector, AccessData.FromRows(Tables()));
        Assert.Empty(result.Changes);
        Assert.False(result.HadBaseline);
        Assert.True(result.Unchanged > 0);
        // Everything agreed, so it is all remembered as the baseline.
        Assert.True(await db.AccessImportBaselines.CountAsync() >= result.Unchanged);
    }

    [Fact]
    public async Task Lists_new_changed_and_removed_records_and_applies_them()
    {
        var (conn, factory) = await ImportedDb();
        using var _ = conn;
        var t = Tables();
        t["Medlem"][1]["Gatuadress"] = "Nya vägen 9";                       // testb moved
        t["Medlem"][0]["Person nr"] = "680202-0576";                         // testa: new personnummer
        t["Medlem"].Add(new(t["Medlem"][1]) { ["Ägarid"] = "testd", ["Förnamn"] = "Doris", ["Person nr"] = "800808-8888" });
        t["Ägare"].Add(new(t["Ägare"][1]) { ["Ägarid"] = "testd", ["Ägarkategori"] = "12", ["Pantsatt"] = "0" });
        t["Ägare"].RemoveAt(2);                                              // testa no longer co-owns 1402
        t["Paras"][0]["Veckopris"] = "3500";

        await using (var db = await Open(factory))
        {
            var result = await AccessSync.CompareAsync(db, Protector, AccessData.FromRows(t));
            var titles = result.Changes.Select(c => c.Title).ToList();
            Assert.Equal(6, result.Changes.Count);

            var moved = Assert.Single(result.Changes, c => c.Key == "testb");
            Assert.Equal(AccessChangeType.Changed, moved.Type);
            var street = Assert.Single(moved.Fields);
            Assert.Equal(("Adress", "Provvägen 2", "Nya vägen 9"), (street.Label, street.AppValue, street.AccessValue));
            Assert.False(moved.Conflict);

            // The personnummer is compared but never shown.
            var pnr = Assert.Single(Assert.Single(result.Changes, c => c.Key == "testa").Fields);
            Assert.True(pnr.Sensitive);
            Assert.DoesNotContain("680202", pnr.AppValue + pnr.AccessValue);
            Assert.DoesNotContain("680202", string.Join(" ", result.Changes.Select(c => c.Details)));

            var newMember = Assert.Single(result.Changes, c => c.Key == "testd");
            Assert.Equal(AccessChangeType.Added, newMember.Type);
            var newOwner = Assert.Single(result.Changes, c => c.Kind == AccessChangeKind.Ownership && c.Type == AccessChangeType.Added);
            Assert.Equal(newMember.Id, newOwner.DependsOn);

            // The new owner needs the new member first.
            Assert.NotEmpty(await AccessSync.ApplyAsync(db, Protector, newOwner, "test.accdb"));

            foreach (var c in result.Changes.OrderBy(c => c.Kind))
                Assert.Empty(await AccessSync.ApplyAsync(db, Protector, c, "test.accdb"));
        }

        await using (var db = await Open(factory))
        {
            var b = await db.Members.SingleAsync(m => m.MemberCode == "testb");
            Assert.Equal("Nya vägen 9", b.StreetAddress);
            var a = await db.Members.SingleAsync(m => m.MemberCode == "testa");
            Assert.Equal(Protector.PersonalNumberLookup("680202-0576"), a.PersonalNumberLookup);
            var d = await db.Members.Include(m => m.Ownerships).SingleAsync(m => m.MemberCode == "testd");
            Assert.Equal(OwnerCategory.CoOwner, Assert.Single(d.Ownerships).Category);
            Assert.False(await db.Ownerships.AnyAsync(o => o.Member!.MemberCode == "testa" && o.SearchCode == "1402030000"));
            Assert.Equal(3500m, (await db.FeeYears.SingleAsync(f => f.Year == 2025)).PricePerWeek);

            // Logged: the decisions, the member change log (by the admin) and the share log.
            Assert.Equal(6, await db.AccessImportDecisions.CountAsync(x => x.Applied));
            Assert.Contains(await db.MemberChanges.Where(x => x.MemberId == b.Id).ToListAsync(),
                x => x.Field == "Adress" && x.NewValue == "Nya vägen 9" && x.Actor == "admin@example.com");
            Assert.Equal(2, await db.ShareEvents.CountAsync(e => e.Action == "access.import"));

            // Compared again: nothing left.
            Assert.Empty((await AccessSync.CompareAsync(db, Protector, AccessData.FromRows(t))).Changes);
        }
    }

    [Fact]
    public async Task Edits_in_the_app_are_kept_unless_Access_changed_the_same_record()
    {
        var (conn, factory) = await ImportedDb();
        using var _ = conn;
        var t = Tables();
        await using (var db = await Open(factory))
            await AccessSync.CompareAsync(db, Protector, AccessData.FromRows(t)); // first run: baseline saved

        await using (var db = await Open(factory))
        {
            (await db.Members.SingleAsync(m => m.MemberCode == "testb")).StreetAddress = "Appvägen 5";
            await db.SaveChangesAsync();
            // Access still has the old address: not proposed, the app's edit stays.
            Assert.Empty((await AccessSync.CompareAsync(db, Protector, AccessData.FromRows(t))).Changes);
        }

        t["Medlem"][1]["Gatuadress"] = "Accessvägen 7";
        await using (var db = await Open(factory))
        {
            var change = Assert.Single((await AccessSync.CompareAsync(db, Protector, AccessData.FromRows(t))).Changes);
            Assert.True(change.Conflict);
            var f = Assert.Single(change.Fields);
            Assert.Equal(("Appvägen 5", "Accessvägen 7", true), (f.AppValue, f.AccessValue, f.ChangedInApp));

            // Rejected: the app keeps its value and the change is not asked again.
            await AccessSync.RejectAsync(db, change, "test.accdb");
            Assert.Equal("Appvägen 5", (await db.Members.SingleAsync(m => m.MemberCode == "testb")).StreetAddress);
            Assert.Empty((await AccessSync.CompareAsync(db, Protector, AccessData.FromRows(t))).Changes);
            Assert.Single(await db.AccessImportDecisions.Where(x => !x.Applied).ToListAsync());
        }
    }

    [Fact]
    public async Task First_run_marks_fields_edited_in_the_app_as_conflicts()
    {
        var (conn, factory) = await ImportedDb();
        using var _ = conn;
        await using var db = await Open(factory);
        (await db.Members.SingleAsync(m => m.MemberCode == "testb")).Email = "bertil@example.com";
        await db.SaveChangesAsync();

        var change = Assert.Single((await AccessSync.CompareAsync(db, Protector, AccessData.FromRows(Tables()))).Changes);
        Assert.True(change.Conflict);
        Assert.Equal(("bertil@example.com", (string?)null), (change.Fields[0].AppValue, change.Fields[0].AccessValue));
    }

    [Fact]
    public async Task Member_removed_from_Access_becomes_former_and_new_ids_in_the_app_are_left_alone()
    {
        var (conn, factory) = await ImportedDb();
        using var _ = conn;
        var t = Tables();
        t["Medlem"].RemoveAt(1); // testb gone from Access
        t["Ägare"].RemoveAt(1);
        await using var db = await Open(factory);
        db.Members.Add(new Member { MemberCode = "nyapp", FirstName = "Ny", LastName = "I appen" });
        await db.SaveChangesAsync();

        var result = await AccessSync.CompareAsync(db, Protector, AccessData.FromRows(t));
        Assert.DoesNotContain(result.Changes, c => c.Key == "nyapp");
        var gone = Assert.Single(result.Changes, c => c.Kind == AccessChangeKind.Member);
        Assert.Equal((AccessChangeType.Removed, "testb"), (gone.Type, gone.Key));
        Assert.Empty(await AccessSync.ApplyAsync(db, Protector, gone, null));
        Assert.Equal(MemberStatus.Former, (await db.Members.SingleAsync(m => m.MemberCode == "testb")).Status);
    }

    [Fact]
    public async Task Ownership_with_invoices_is_not_deleted()
    {
        var (conn, factory) = await ImportedDb();
        using var _ = conn;
        var t = Tables();
        t["Ägare"].RemoveAt(0);
        await using var db = await Open(factory);
        var o = await db.Ownerships.SingleAsync(x => x.SearchCode == "0101000000");
        db.Invoices.Add(new Invoice { OwnershipId = o.Id, MemberId = o.MemberId, Year = 2025, Weeks = 1, Amount = 2700, DueDate = new(2025, 1, 31) });
        await db.SaveChangesAsync();

        var change = Assert.Single((await AccessSync.CompareAsync(db, Protector, AccessData.FromRows(t))).Changes);
        Assert.Equal(AccessChangeType.Removed, change.Type);
        Assert.NotEmpty(await AccessSync.ApplyAsync(db, Protector, change, null));
        Assert.True(await db.Ownerships.AnyAsync(x => x.Id == o.Id));
    }

    [Fact]
    public async Task Changes_made_after_the_comparison_stop_the_apply()
    {
        var (conn, factory) = await ImportedDb();
        using var _ = conn;
        var t = Tables();
        t["Medlem"][1]["Gatuadress"] = "Nya vägen 9";
        await using var db = await Open(factory);
        var change = Assert.Single((await AccessSync.CompareAsync(db, Protector, AccessData.FromRows(t))).Changes);

        await using (var other = await Open(factory))
        {
            (await other.Members.SingleAsync(m => m.MemberCode == "testb")).Phone = "070-123";
            await other.SaveChangesAsync();
        }
        Assert.NotEmpty(await AccessSync.ApplyAsync(db, Protector, change, null));
        Assert.Equal("Provvägen 2", (await db.Members.AsNoTracking().SingleAsync(m => m.MemberCode == "testb")).StreetAddress);
    }

    [Fact]
    public async Task Changed_Agarid_is_matched_by_personnummer()
    {
        var (conn, factory) = await ImportedDb();
        using var _ = conn;
        var t = Tables();
        t["Medlem"][1]["Ägarid"] = "provb";
        t["Ägare"][1]["Ägarid"] = "provb";
        await using var db = await Open(factory);
        var result = await AccessSync.CompareAsync(db, Protector, AccessData.FromRows(t));
        var change = Assert.Single(result.Changes);
        Assert.Equal(AccessChangeType.Changed, change.Type);
        Assert.Equal(("Ägar-id", "testb", "provb"), (change.Fields[0].Label, change.Fields[0].AppValue, change.Fields[0].AccessValue));
        Assert.Empty(await AccessSync.ApplyAsync(db, Protector, change, null));
        Assert.Empty((await AccessSync.CompareAsync(db, Protector, AccessData.FromRows(t))).Changes);
    }

    private sealed class Inner(DbContextOptions<AppDbContext> options) : IDbContextFactory<AppDbContext>
    {
        public AppDbContext CreateDbContext() => new(options);
    }
}
