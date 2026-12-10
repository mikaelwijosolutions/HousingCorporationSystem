using Fjallsatern.Core.Data;
using Fjallsatern.Core.Security;
using Fjallsatern.Import;
using Microsoft.EntityFrameworkCore;

// Usage:
//   Fjallsatern.Import <csv-folder> "<mysql connection string>"
// Keys come from the environment, the same values the web app uses:
//   FJS_ENCRYPTION_KEY, FJS_LOOKUP_KEY  (base64 of 32 random bytes each)
// The database schema must exist first (dotnet ef database update, or the web app at startup).

if (args.Length < 2)
{
    Console.Error.WriteLine("Usage: Fjallsatern.Import <csv-folder> \"<mysql connection string>\"");
    return 2;
}

var csvDir = args[0];
var connection = args[1];
var protector = new AesGcmFieldProtector(new FieldProtectorOptions
{
    EncryptionKey = Environment.GetEnvironmentVariable("FJS_ENCRYPTION_KEY") ?? "",
    LookupKey = Environment.GetEnvironmentVariable("FJS_LOOKUP_KEY") ?? "",
});

var options = new DbContextOptionsBuilder<AppDbContext>().UseMySQL(connection).Options;
var factory = new ScopedDbContextFactory(new SimpleFactory(options));
await using var db = await factory.CreateAsync(DataScope.Staff);

var report = await new AccessImporter(protector).ImportAsync(db, csvDir);
foreach (var (table, count) in report.Counts) Console.WriteLine($"{table,-18} {count,6}");
Console.WriteLine();
Console.WriteLine($"{report.Warnings.Count} rows to review:");
foreach (var w in report.Warnings) Console.WriteLine("  - " + w);
return 0;

sealed class SimpleFactory(DbContextOptions<AppDbContext> options) : IDbContextFactory<AppDbContext>
{
    public AppDbContext CreateDbContext() => new(options);
}
