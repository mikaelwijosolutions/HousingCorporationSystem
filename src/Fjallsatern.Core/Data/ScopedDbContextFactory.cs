using Microsoft.EntityFrameworkCore;

namespace Fjallsatern.Core.Data;

/// <summary>Creates <see cref="AppDbContext"/> instances bound to a <see cref="DataScope"/>.</summary>
public class ScopedDbContextFactory(IDbContextFactory<AppDbContext> inner)
{
    public async Task<AppDbContext> CreateAsync(DataScope scope, CancellationToken ct = default)
    {
        var db = await inner.CreateDbContextAsync(ct);
        db.Scope = scope;
        return db;
    }

    public AppDbContext Create(DataScope scope)
    {
        var db = inner.CreateDbContext();
        db.Scope = scope;
        return db;
    }
}
