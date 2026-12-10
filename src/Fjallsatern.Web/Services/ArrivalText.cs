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

    public static string WeekDates(int year, int week)
    {
        var (start, end) = Fjallsatern.Core.Services.ArrivalService.DatesOf(year, week);
        var sv = System.Globalization.CultureInfo.GetCultureInfo("sv-SE");
        return start.Month == end.Month
            ? $"{start.Day}–{end.ToString("d MMM yyyy", sv)}"
            : $"{start.ToString("d MMM", sv)}–{end.ToString("d MMM yyyy", sv)}";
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
