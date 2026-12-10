namespace Fjallsatern.Core.Domain;

/// <summary>
/// One system setting (Systeminställningar), e.g. the price of a carton of firewood or the address arrival
/// notices are sent to. Stored as text by key; <see cref="Services.SystemSettings"/> gives them types and defaults.
/// </summary>
public class AppSetting
{
    public string Key { get; set; } = "";
    public string? Value { get; set; }
    public DateTime UpdatedAtUtc { get; set; }
    public string? UpdatedBy { get; set; }
}
