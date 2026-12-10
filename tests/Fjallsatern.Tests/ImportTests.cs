using System.Security.Cryptography;
using Fjallsatern.Core.Data;
using Fjallsatern.Core.Domain;
using Fjallsatern.Core.Security;
using Fjallsatern.Import;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Fjallsatern.Tests;

public class ImportTests
{
    private static readonly AesGcmFieldProtector Protector = new(new FieldProtectorOptions
    {
        EncryptionKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
        LookupKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
    });

    private static (SqliteConnection, ScopedDbContextFactory) EmptyDb()
    {
        var conn = new SqliteConnection("DataSource=:memory:");
        conn.Open();
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(conn).Options;
        var factory = new ScopedDbContextFactory(new Inner(options));
        using var db = factory.Create(DataScope.Staff);
        db.Database.EnsureCreated();
        return (conn, factory);
    }

    [Fact]
    public async Task Imports_fixture_and_flags_problems()
    {
        var (conn, factory) = EmptyDb();
        using var _ = conn;
        var dir = Path.Combine(AppContext.BaseDirectory, "Fixtures");

        await using (var db = await factory.CreateAsync(DataScope.Staff))
        {
            var report = await new AccessImporter(Protector).ImportAsync(db, dir);
            Assert.Contains(report.Warnings, w => w.Contains("nobody"));
            Assert.Contains(report.Warnings, w => w.Contains("Veckolista Id 4"));
        }

        await using var check = await factory.CreateAsync(DataScope.Staff);
        var anna = await check.Members.Include(m => m.Ownerships).SingleAsync(m => m.MemberCode == "testa");
        Assert.Equal(MemberStatus.Active, anna.Status);           // FD_medlem duplicate did not overwrite
        Assert.Equal(2, anna.Ownerships.Count);
        Assert.Equal("680202-0575", Protector.Decrypt(anna.PersonalNumberEncrypted));
        Assert.Equal(Protector.PersonalNumberLookup("196802020575"), anna.PersonalNumberLookup);
        Assert.Equal("1234, 567 Testbanken", Protector.Decrypt(anna.BankAccountEncrypted));
        Assert.True(anna.IsBoardMember);

        Assert.Equal(MemberStatus.Former, (await check.Members.SingleAsync(m => m.MemberCode == "testc")).Status);
        var placeholder = await check.Ownerships.SingleAsync(o => o.Member!.MemberCode == "nobody");
        Assert.True(placeholder.NeedsReview);
        Assert.Null(placeholder.ShareId);

        var bought = await check.Ownerships.SingleAsync(o => o.SearchCode == "0101000000");
        Assert.Equal(15000m, bought.Price);
        Assert.Equal(new DateOnly(2019, 4, 11), bought.PurchasedOn);
        var gift = await check.Ownerships.SingleAsync(o => o.SearchCode == "1402030000" && o.Category == OwnerCategory.Invoiced);
        Assert.Null(gift.Price);
        Assert.Equal("gåva", gift.PriceText);
        Assert.True(gift.IsPledged);

        Assert.Equal(3, await check.ShareWeeks.CountAsync());
        var fee = await check.FeeYears.SingleAsync();
        Assert.Equal(2700m, fee.PricePerWeek);
        Assert.Equal(new DateOnly(2025, 1, 31), fee.DueDate);
    }

    [Fact]
    public async Task Refuses_to_import_twice()
    {
        var (conn, factory) = EmptyDb();
        using var _ = conn;
        var dir = Path.Combine(AppContext.BaseDirectory, "Fixtures");
        await using var db = await factory.CreateAsync(DataScope.Staff);
        await new AccessImporter(Protector).ImportAsync(db, dir);
        await Assert.ThrowsAsync<InvalidOperationException>(() => new AccessImporter(Protector).ImportAsync(db, dir));
    }

    /// <summary>
    /// Runs against a real Access export when FJS_TEST_CSV_DIR is set. Real data is never committed.
    /// </summary>
    [Fact]
    public async Task Imports_real_export_when_available()
    {
        var dir = Environment.GetEnvironmentVariable("FJS_TEST_CSV_DIR");
        if (string.IsNullOrEmpty(dir)) return;
        var (conn, factory) = EmptyDb();
        using var _ = conn;
        await using var db = await factory.CreateAsync(DataScope.Staff);
        var report = await new AccessImporter(Protector).ImportAsync(db, dir);
        foreach (var (k, v) in report.Counts) Console.WriteLine($"{k}: {v}");
        Console.WriteLine($"warnings: {report.Warnings.Count}");
        foreach (var w in report.Warnings) Console.WriteLine(w);
        Assert.True(report.Counts["Members (active)"] > 0);
    }

    [Theory]
    [InlineData("15 000:-", 15000)]
    [InlineData("5000", 5000)]
    [InlineData("10 000 kr", 10000)]
    [InlineData("gåva", null)]
    [InlineData("överlåtelse", null)]
    public void Parses_price_text(string text, int? expected) =>
        Assert.Equal(expected is null ? null : (decimal)expected.Value, AccessImporter.ParsePrice(text));

    private sealed class Inner(DbContextOptions<AppDbContext> options) : IDbContextFactory<AppDbContext>
    {
        public AppDbContext CreateDbContext() => new(options);
    }
}
