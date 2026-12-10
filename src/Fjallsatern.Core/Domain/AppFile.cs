namespace Fjallsatern.Core.Domain;

/// <summary>
/// An image uploaded in Systeminställningar: the logo in the menu ("logo") or the browser tab icon ("favicon").
/// Kept in the database so a new deploy doesn't wipe it.
/// </summary>
public class AppFile
{
    public string Key { get; set; } = "";
    public string ContentType { get; set; } = "";
    public byte[] Data { get; set; } = [];
    public DateTime UpdatedAtUtc { get; set; }
    public string? UpdatedBy { get; set; }
}
