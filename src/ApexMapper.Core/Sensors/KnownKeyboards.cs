namespace ApexMapper.Core.Sensors;

/// <summary>What is known about the sensor protocol on a model.</summary>
public enum SensorSupport
{
    /// <summary>No one has measured it. The app offers the try-it flow.</summary>
    Unverified,
    /// <summary>The sensor protocol was measured on this model.</summary>
    Verified,
    /// <summary>The model's firmware has no sensor request anyone has found, so the app never sends one.</summary>
    Unsupported,
}

/// <summary>What the app knows about SteelSeries product ids and firmware versions.</summary>
public static class KnownKeyboards
{
    public const ushort SteelSeriesVendorId = 0x1038;

    /// <param name="Support">What is known about the sensor protocol on this model. The original TKL and TKL (2023) are verified.</param>
    /// <param name="VerifiedFirmware">Firmware versions the sensor protocol was verified against on this model.</param>
    public sealed record Model(ushort ProductId, string Name, SensorSupport Support, IReadOnlyList<string> VerifiedFirmware);

    /// <summary>
    /// Firmware 4.x answers 0xD7 group reads. Wired firmware 1.x (Apex Pro Mini, TKL 2023,
    /// TKL Gen 3, Mini Gen 3) rejects 0xD7 with status 0xFF (issue #14) but exposes a
    /// read-only live Hall-sensor ADC command (0xF3 0x50, SET = NULL) in its 0x73/0xF3
    /// sub-command table, returning the same 70-slot sensor order. Wireless models run 3.x
    /// on Nordic and have no known sensor read, so they stay unsupported (issue #5).
    /// </summary>
    private static readonly Model[] Models =
    [
        new(0x1610, "Apex Pro", SensorSupport.Unverified, []),
        new(0x1614, "Apex Pro TKL", SensorSupport.Verified, ["4.9.1", "4.16.8"]),
        new(0x161E, "Apex Pro Mini", SensorSupport.Unverified, []),
        new(0x1628, "Apex Pro TKL (2023)", SensorSupport.Verified, ["1.19.7"]),
        new(0x1630, "Apex Pro TKL Wireless (2023)", SensorSupport.Unsupported, []),
        new(0x1632, "Apex Pro TKL Wireless (2023)", SensorSupport.Unsupported, []),
        new(0x1640, "Apex Pro Gen 3", SensorSupport.Unverified, []),
        new(0x1642, "Apex Pro TKL Gen 3", SensorSupport.Unverified, []),
        new(0x1644, "Apex Pro TKL Wireless Gen 3", SensorSupport.Unsupported, []),
        new(0x1646, "Apex Pro TKL Wireless Gen 3", SensorSupport.Unsupported, []),
        new(0x1648, "Apex Pro Mini Gen 3", SensorSupport.Unverified, []),
    ];

    /// <summary>Every model the app knows, for the tests that check the tested ones have evidence.</summary>
    public static IReadOnlyList<Model> All => Models;

    public static Model? Find(ushort productId) => Models.FirstOrDefault(m => m.ProductId == productId);

    /// <summary>True for a known Apex Pro id, verified or not.</summary>
    public static bool IsApexPro(ushort productId) => Find(productId) is not null;

    public static bool IsVerified(ushort productId, string firmware) =>
        Find(productId) is { Support: SensorSupport.Verified } model && model.VerifiedFirmware.Contains(firmware);
}
