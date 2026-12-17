using Fjallsatern.Core.Domain;
using MudBlazor;

namespace Fjallsatern.Web.Services;

/// <summary>Swedish labels and colours shared by the arrival and cabin views.</summary>
public static class ArrivalText
{
    public static string Status(ArrivalStatus s) => s switch
    {
        ArrivalStatus.Coming => "Kommer",
        ArrivalStatus.NotComing => "Kommer inte",
        _ => "Ej svarat",
    };

    public static Color StatusColor(ArrivalStatus s) => s switch
    {
        ArrivalStatus.Coming => Color.Success,
        ArrivalStatus.NotComing => Color.Error,
        _ => Color.Default,
    };

    /// <summary>Ägarkategori as described on the field in Access: 10 städvecka, 11 huvudägare, 12 medägare, 22 BRFFS.</summary>
    public static string Category(OwnerCategory c) => c switch
    {
        OwnerCategory.Invoiced => "Huvudägare",
        OwnerCategory.CoOwner => "Medägare",
        OwnerCategory.Arrival => "BRFFS",
        OwnerCategory.Excluded => "Städvecka",
        _ => "Övrigt",
    };

    /// <summary>Short summary of an arrival form, e.g. "4 pers. · ABC123 · husdjur · 2 linneset · 1 kartong ved".</summary>
    public static string Details(ArrivalNotice? n)
    {
        if (n is null || n.Status != ArrivalStatus.Coming) return "";
        var parts = new List<string>();
        if (n.GuestName is not null) parts.Add(n.GuestName);
        if (n.Guests is not null) parts.Add($"{n.Guests} pers.");
        if (n.CarRegistration is not null) parts.Add(n.CarRegistration);
        if (n.Pets == true) parts.Add("husdjur");
        if (n.LinenSets > 0) parts.Add($"{n.LinenSets} linneset");
        if (n.FirewoodCartons > 0) parts.Add($"{n.FirewoodCartons} {(n.FirewoodCartons == 1 ? "kartong" : "kartonger")} ved");
        if (n.CleaningOrdered) parts.Add("städning");
        return string.Join(" · ", parts);
    }

    /// <summary>What was not done at check-out, or "" if everything was ticked.</summary>
    public static string CheckOutMissing(CheckOutReport c)
    {
        var missing = new List<string>();
        if (!c.KeyReturned) missing.Add("nyckel");
        if (!c.FireplaceCleaned) missing.Add("öppna spisen");
        if (!c.EverythingPaid) missing.Add("betalning");
        if (!c.FinalCleaningDone) missing.Add("slutstädning");
        return missing.Count == 0 ? "" : "Ej klart: " + string.Join(", ", missing);
    }

    /// <summary>The stay of a week, Saturday to Saturday, e.g. "lör 9 jan – lör 16 jan 2027".</summary>
    public static string WeekDates(int year, int week)
    {
        var (start, end) = Fjallsatern.Core.Services.ArrivalService.DatesOf(year, week);
        var sv = System.Globalization.CultureInfo.GetCultureInfo("sv-SE");
        string Day(DateOnly d, bool withYear) =>
            $"{sv.DateTimeFormat.GetAbbreviatedDayName(d.DayOfWeek).TrimEnd('.')} {d.Day} " +
            $"{sv.DateTimeFormat.GetAbbreviatedMonthName(d.Month).TrimEnd('.')}{(withYear ? $" {d.Year}" : "")}";
        return $"{Day(start, start.Year != end.Year)} – {Day(end, true)}";
    }

    /// <summary>The time now in Sweden.</summary>
    public static DateTime NowLocal()
    {
        TimeZoneInfo tz;
        try { tz = TimeZoneInfo.FindSystemTimeZoneById("Europe/Stockholm"); }
        catch (TimeZoneNotFoundException) { tz = TimeZoneInfo.FindSystemTimeZoneById("W. Europe Standard Time"); }
        return DateTime.SpecifyKind(TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, tz), DateTimeKind.Unspecified);
    }

    /// <summary>Today's date in Sweden, whatever time zone the server runs in.</summary>
    public static DateOnly Today()
    {
        TimeZoneInfo tz;
        try { tz = TimeZoneInfo.FindSystemTimeZoneById("Europe/Stockholm"); }
        catch (TimeZoneNotFoundException) { tz = TimeZoneInfo.FindSystemTimeZoneById("W. Europe Standard Time"); }
        return DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, tz));
    }

    public static string Stockholm(DateTime utc)
    {
        TimeZoneInfo tz;
        try { tz = TimeZoneInfo.FindSystemTimeZoneById("Europe/Stockholm"); }
        catch (TimeZoneNotFoundException) { tz = TimeZoneInfo.FindSystemTimeZoneById("W. Europe Standard Time"); }
        return TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), tz).ToString("yyyy-MM-dd HH:mm");
    }
}
