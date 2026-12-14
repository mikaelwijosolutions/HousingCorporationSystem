using Fjallsatern.Core.Data;
using Fjallsatern.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace Fjallsatern.Core.Services;

public class InvoiceService
{
    /// <summary>
    /// Creates this year's invoices, as the Access query "Fakturalista Fråga" did: one per
    /// ownership in category 11 that is not under investigation, amount = weeks x price per week.
    /// Existing invoices for the year are left alone, so running it twice is safe.
    /// </summary>
    /// <summary>How many invoices <see cref="GenerateAsync"/> would create for the year, to show before it runs.</summary>
    public async Task<int> CountToGenerateAsync(AppDbContext db, int year, CancellationToken ct = default)
    {
        if (!db.Scope.IsStaff) throw new UnauthorizedAccessException("Only staff can generate invoices.");
        return await db.Ownerships
            .Where(o => o.Category == OwnerCategory.Invoiced && !o.UnderInvestigation && o.ShareId != null)
            .Where(o => !o.Invoices.Any(i => i.Year == year))
            .CountAsync(ct);
    }

    public async Task<int> GenerateAsync(AppDbContext db, int year, CancellationToken ct = default)
    {
        if (!db.Scope.IsStaff) throw new UnauthorizedAccessException("Only staff can generate invoices.");

        var fee = await db.FeeYears.SingleOrDefaultAsync(f => f.Year == year, ct)
                  ?? throw new InvalidOperationException($"No fee parameters for {year}.");

        var candidates = await db.Ownerships
            .Where(o => o.Category == OwnerCategory.Invoiced && !o.UnderInvestigation && o.ShareId != null)
            .Where(o => !o.Invoices.Any(i => i.Year == year))
            .Select(o => new { o.Id, o.MemberId, Weeks = o.Share!.WeekCount })
            .ToListAsync(ct);

        foreach (var c in candidates)
        {
            db.Invoices.Add(new Invoice
            {
                OwnershipId = c.Id,
                MemberId = c.MemberId,
                Year = year,
                Weeks = c.Weeks,
                Amount = Calculate(c.Weeks, fee.PricePerWeek),
                DueDate = fee.DueDate,
            });
        }
        await db.SaveChangesAsync(ct);
        return candidates.Count;
    }

    /// <summary>
    /// Changes the price per week from <paramref name="fromYear"/> onwards: that year and every later
    /// year already set up get the new price, and "Nytt år" copies it on from there. If the year does not
    /// exist yet it is created from the latest year. Paid invoices are never touched; unpaid invoices for
    /// those years are recalculated only when <paramref name="recalculateUnpaid"/> is set.
    /// </summary>
    public async Task<PriceChangeResult> ChangePricePerWeekAsync(
        AppDbContext db, int fromYear, decimal newPrice, bool recalculateUnpaid, CancellationToken ct = default)
    {
        if (!db.Scope.IsStaff) throw new UnauthorizedAccessException("Only staff can change the fee.");
        if (newPrice < 0) throw new ArgumentOutOfRangeException(nameof(newPrice), "Priset kan inte vara negativt.");

        var years = await db.FeeYears.Where(f => f.Year >= fromYear).ToListAsync(ct);
        if (!years.Any(f => f.Year == fromYear))
        {
            var template = await db.FeeYears.AsNoTracking().Where(f => f.Year < fromYear)
                .OrderByDescending(f => f.Year).FirstOrDefaultAsync(ct);
            var month = template?.DueDate.Month ?? 1;
            var created = new FeeYear
            {
                Year = fromYear,
                DueDate = new DateOnly(fromYear, month, Math.Min(template?.DueDate.Day ?? 31, DateTime.DaysInMonth(fromYear, month))),
                WealthBase = template?.WealthBase ?? 0,
                ReminderFee1 = template?.ReminderFee1 ?? 0,
                ReminderFee2 = template?.ReminderFee2 ?? 0,
                ReminderFee3 = template?.ReminderFee3 ?? 0,
            };
            db.FeeYears.Add(created);
            years.Add(created);
        }
        foreach (var y in years) y.PricePerWeek = newPrice;

        var recalculated = 0;
        if (recalculateUnpaid)
        {
            var unpaid = await db.Invoices.Where(i => i.Year >= fromYear && i.PaidOn == null).ToListAsync(ct);
            foreach (var inv in unpaid)
            {
                var amount = Calculate(inv.Weeks, newPrice);
                if (inv.Amount == amount) continue;
                inv.Amount = amount;
                recalculated++;
            }
        }
        await db.SaveChangesAsync(ct);
        return new PriceChangeResult(years.Select(y => y.Year).Order().ToList(), recalculated);
    }

    /// <summary>How many invoices from <paramref name="fromYear"/> on are paid and unpaid, to show before a price change.</summary>
    public async Task<(int Paid, int Unpaid)> CountInvoicesFromAsync(AppDbContext db, int fromYear, CancellationToken ct = default)
    {
        var paid = await db.Invoices.CountAsync(i => i.Year >= fromYear && i.PaidOn != null, ct);
        var unpaid = await db.Invoices.CountAsync(i => i.Year >= fromYear && i.PaidOn == null, ct);
        return (paid, unpaid);
    }

    public static decimal Calculate(int weeks, decimal pricePerWeek) => weeks * pricePerWeek;

    /// <summary>Reminder fee for a given reminder level (Favg, Favg2, Favg3 in Access).</summary>
    public static decimal ReminderFee(FeeYear fee, int level) => level switch
    {
        1 => fee.ReminderFee1,
        2 => fee.ReminderFee2,
        3 => fee.ReminderFee3,
        _ => 0m,
    };
}

public sealed record PriceChangeResult(IReadOnlyList<int> Years, int InvoicesRecalculated);
