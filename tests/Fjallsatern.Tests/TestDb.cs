using Fjallsatern.Core.Data;
using Fjallsatern.Core.Domain;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Fjallsatern.Tests;

/// <summary>An in-memory SQLite database with two members who each own one share.</summary>
public sealed class TestDb : IDisposable
{
    private readonly SqliteConnection _conn = new("DataSource=:memory:");
    public ScopedDbContextFactory Factory { get; }
    /// <summary>The plain factory, for services that take one (no data scope).</summary>
    public IDbContextFactory<AppDbContext> Raw { get; }
    public int AnnaId { get; }
    public int BertilId { get; }

    public TestDb()
    {
        _conn.Open();
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_conn).Options;
        Raw = new Inner(options);
        Factory = new ScopedDbContextFactory(Raw);

        using var db = Factory.Create(DataScope.Staff);
        db.Database.EnsureCreated();
        db.Weeks.AddRange(new Week { Number = 1, ValuePoints = 30 }, new Week { Number = 2, ValuePoints = 14 });
        var s1 = new Share { Id = 101, House = 1, SearchCode = "0101000000", SharePercent = 3.353m, WeekCount = 1 };
        var s2 = new Share { Id = 102, House = 1, SearchCode = "0102000000", SharePercent = 1.564m, WeekCount = 2 };
        db.Shares.AddRange(s1, s2);
        var anna = new Member { MemberCode = "annaa", FirstName = "Anna", LastName = "A" };
        var bertil = new Member { MemberCode = "berbb", FirstName = "Bertil", LastName = "B" };
        db.Members.AddRange(anna, bertil);
        db.Ownerships.AddRange(
            new Ownership { Member = anna, Share = s1, SearchCode = s1.SearchCode, Category = OwnerCategory.Invoiced },
            new Ownership { Member = bertil, Share = s2, SearchCode = s2.SearchCode, Category = OwnerCategory.Invoiced });
        db.FeeYears.Add(new FeeYear { Year = 2026, DueDate = new DateOnly(2026, 1, 31), PricePerWeek = 2700 });
        db.Contacts.Add(new Contact { Code = "x1", FirstName = "Övrig" });
        db.SaveChanges();
        AnnaId = anna.Id;
        BertilId = bertil.Id;
    }

    public void Dispose() => _conn.Dispose();

    private sealed class Inner(DbContextOptions<AppDbContext> options) : IDbContextFactory<AppDbContext>
    {
        public AppDbContext CreateDbContext() => new(options);
    }
}
