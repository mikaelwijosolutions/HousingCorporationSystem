using Fjallsatern.Core.Domain;
using Fjallsatern.Core.Services;
using MudBlazor;

namespace Fjallsatern.Web.Services;

/// <summary>Swedish texts for renting weeks.</summary>
public static class RentalText
{
    /// <summary>The stay, Saturday to Saturday, with dates as YYYY-MM-DD: "lör 2027-01-09 – lör 2027-01-16".</summary>
    public static string Dates(int year, int week)
    {
        var (start, end) = ArrivalService.DatesOf(year, week);
        return $"lör {start:yyyy-MM-dd} – lör {end:yyyy-MM-dd}";
    }

    public static string Status(RentalRequestStatus s) => s switch
    {
        RentalRequestStatus.Pending => "Väntar på besked",
        RentalRequestStatus.Approved => "Godkänd",
        RentalRequestStatus.Declined => "Avböjd",
        _ => s.ToString(),
    };

    public static Color StatusColor(RentalRequestStatus s) => s switch
    {
        RentalRequestStatus.Pending => Color.Warning,
        RentalRequestStatus.Approved => Color.Success,
        RentalRequestStatus.Declined => Color.Error,
        _ => Color.Default,
    };

    public static string WeekStatus(RentalWeekStatus s) => s switch
    {
        RentalWeekStatus.Pending => "Väntar",
        RentalWeekStatus.Approved => "Godkänd",
        RentalWeekStatus.Declined => "Avböjd",
        _ => s.ToString(),
    };

    public static Color WeekStatusColor(RentalWeekStatus s) => s switch
    {
        RentalWeekStatus.Pending => Color.Warning,
        RentalWeekStatus.Approved => Color.Success,
        RentalWeekStatus.Declined => Color.Error,
        _ => Color.Default,
    };
}
