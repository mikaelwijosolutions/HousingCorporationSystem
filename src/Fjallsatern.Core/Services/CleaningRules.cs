using Fjallsatern.Core.Data;
using Fjallsatern.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace Fjallsatern.Core.Services;

/// <summary>
/// Final cleaning (slutstädning) ordered with the arrival notice. Mikael 2026-12-17: a guest who has registered
/// arrival and not ordered cleaning gets a reminder during the stay; cleaning must be ordered at the latest
/// <see cref="SettingsValues.CleaningDeadlineDaysBefore"/> whole days before departure, i.e. on the day before those
/// days, at <see cref="SettingsValues.CleaningDeadlineTime"/>. Default 2 days: departure Saturday → Wednesday 23:59.
/// All times are Swedish local time.
/// </summary>
public static class CleaningRules
{
    /// <summary>The last moment a member can order (or cancel) cleaning for the week, in Swedish time.</summary>
    public static DateTime Deadline(SettingsValues s, int year, int week)
    {
        var (_, end) = ArrivalService.DatesOf(year, week);
        // "2 dagar innan avfärd": Thursday and Friday are left free, so the last day to order is Wednesday.
        return end.AddDays(-s.CleaningDeadlineDaysBefore - 1).ToDateTime(s.CleaningDeadlineTime);
    }

    /// <summary>
    /// When the reminder goes out: <see cref="SettingsValues.CleaningReminderDaysBefore"/> days before the deadline day,
    /// at <see cref="SettingsValues.CleaningReminderTime"/>, but never before the day of arrival (the guests are in the cabin).
    /// </summary>
    public static DateTime ReminderAt(SettingsValues s, int year, int week)
    {
        var (start, _) = ArrivalService.DatesOf(year, week);
        var day = DateOnly.FromDateTime(Deadline(s, year, week)).AddDays(-s.CleaningReminderDaysBefore);
        if (day < start) day = start;
        return day.ToDateTime(s.CleaningReminderTime);
    }

    /// <summary>Whether a member may still order or cancel cleaning for the week.</summary>
    public static bool IsOpen(SettingsValues s, int year, int week, DateTime nowLocal) => nowLocal <= Deadline(s, year, week);

    /// <summary>"onsdag 2027-01-13 kl. 23:59".</summary>
    public static string Format(DateTime local)
    {
        var sv = System.Globalization.CultureInfo.GetCultureInfo("sv-SE");
        return $"{sv.DateTimeFormat.GetDayName(local.DayOfWeek)} {local:yyyy-MM-dd} kl. {local:HH:mm}";
    }

    /// <summary>The weeks whose reminder may be due now: this week and the one before (deadline can fall on departure day).</summary>
    public static IEnumerable<(int Year, int Week)> CandidateWeeks(DateOnly today) =>
        new[] { ArrivalService.WeekOf(today), ArrivalService.WeekOf(today.AddDays(-7)) }.Distinct();

    /// <summary>Whether this notice should get the reminder now.</summary>
    public static bool ReminderDue(SettingsValues s, ArrivalNotice n, int week, DateTime nowLocal) =>
        s.CleaningReminderEnabled
        && n.Status == ArrivalStatus.Coming && !n.CleaningOrdered && n.CleaningReminderSentAtUtc is null
        && nowLocal >= ReminderAt(s, n.Year, week) && nowLocal < Deadline(s, n.Year, week);
}

/// <summary>One house-week on the cleaning list.</summary>
public sealed record CleaningRow(ArrivalNotice Notice, int House, int WeekNumber, string SearchCode);

/// <summary>The administrators' cleaning list (Städning) and staff changes to an order.</summary>
public static class CleaningService
{
    /// <summary>All arrival notices of the week marked "Kommer", by house. Staff only.</summary>
    public static async Task<List<CleaningRow>> GetWeekAsync(AppDbContext db, int year, int week, CancellationToken ct = default)
    {
        if (!db.Scope.IsStaff) throw new UnauthorizedAccessException("Only staff can see the cleaning list.");
        var rows = await db.ArrivalNotices.AsNoTracking()
            .Where(n => n.Year == year && n.ShareWeek!.WeekNumber == week && n.Status == ArrivalStatus.Coming)
            .Select(n => new { Notice = n, n.ShareWeek!.House, n.ShareWeek.WeekNumber, n.ShareWeek.Share!.SearchCode })
            .ToListAsync(ct);
        return rows.OrderBy(r => r.House)
            .Select(r => new CleaningRow(r.Notice, r.House, r.WeekNumber, r.SearchCode)).ToList();
    }

    /// <summary>Staff order or cancel cleaning for a guest (e.g. on the phone), also after the deadline.</summary>
    public static async Task SetAsync(AppDbContext db, int noticeId, bool ordered, CancellationToken ct = default)
    {
        if (!db.Scope.IsStaff) throw new UnauthorizedAccessException("Only staff can change cleaning for others.");
        var n = await db.ArrivalNotices.SingleOrDefaultAsync(x => x.Id == noticeId, ct)
                ?? throw new InvalidOperationException("Ankomstanmälan finns inte.");
        if (n.CleaningOrdered == ordered) return;
        n.CleaningOrdered = ordered;
        n.CleaningChangedAtUtc = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
    }
}
