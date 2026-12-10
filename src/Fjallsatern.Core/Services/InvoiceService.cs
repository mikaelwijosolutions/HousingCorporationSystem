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
