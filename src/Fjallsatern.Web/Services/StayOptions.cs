namespace Fjallsatern.Web.Services;

/// <summary>Prices shown on the arrival form. Override in appsettings under "Stay".</summary>
public sealed class StayOptions
{
    /// <summary>One linen set: sheets, pillowcase and towels (kr).</summary>
    public int LinenSetPrice { get; set; } = 200;

    /// <summary>One carton of firewood (kr).</summary>
    public int FirewoodCartonPrice { get; set; } = 120;
}
