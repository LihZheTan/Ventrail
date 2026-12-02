namespace Ventrail.Models;

/// <summary>Another computer asks to pair with this one (shown to the user with the code to compare).</summary>
public class PairingRequest
{
    public string PeerId { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;        // the other computer's name, e.g. "LAB-PC-02"
    public string IPAddress { get; set; } = string.Empty;
    public string Code { get; set; } = string.Empty;        // "123 456": must match the other screen
}
