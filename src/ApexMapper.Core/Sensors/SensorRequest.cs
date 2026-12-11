namespace ApexMapper.Core.Sensors;

/// <summary>
/// The only requests the app ever writes to the keyboard's vendor interface: the
/// firmware version query (0x90), the 4.x group sensor read (0xD7), and the wired 1.x
/// key-ADC sensor read (0xF3 0x50). The constructor is private, so a request can only
/// be built here: this type is the command allowlist, and the vendor interface accepts
/// nothing else.
/// </summary>
public readonly record struct SensorRequest
{
    public const byte FirmwareCommand = 0x90;
    public const byte GroupCommand = 0xD7;
    public const byte WiredReadCommand = 0xF3;
    public const byte WiredAdcSubcommand = 0x50;
    public const int GroupCount = 5;

    /// <summary>
    /// USB HID keyboard usage codes for each of the five groups on wired 1.x firmware,
    /// matching the 70-slot order of <see cref="SensorMap"/>. Group 5 has twelve keys;
    /// slots 68 and 69 have no physical switch.
    /// </summary>
    private static readonly byte[] WiredGroup1Keys = [0x35, 0x1E, 0x1F, 0x20, 0x21, 0x22, 0x23, 0x24, 0x25, 0x26, 0x27, 0x2D, 0x2E, 0x89];
    private static readonly byte[] WiredGroup2Keys = [0x2B, 0x14, 0x1A, 0x08, 0x15, 0x17, 0x1C, 0x18, 0x0C, 0x12, 0x13, 0x2F, 0x30, 0x31];
    private static readonly byte[] WiredGroup3Keys = [0x39, 0x04, 0x16, 0x07, 0x09, 0x0A, 0x0B, 0x0D, 0x0E, 0x0F, 0x33, 0x34, 0x32, 0x28];
    private static readonly byte[] WiredGroup4Keys = [0xE1, 0x64, 0x1D, 0x1B, 0x06, 0x19, 0x05, 0x11, 0x10, 0x36, 0x37, 0x38, 0x87, 0xE5];
    private static readonly byte[] WiredGroup5Keys = [0xE0, 0xE3, 0xE2, 0x8B, 0x2C, 0x8A, 0x88, 0xE6, 0xE7, 0xF0, 0xE4, 0x2A];

    public byte Command { get; }
    public byte Selector { get; }

    private SensorRequest(byte command, byte selector)
    {
        Command = command;
        Selector = selector;
    }

    /// <summary>Firmware version query. <see cref="SensorProtocol.ParseFirmware"/> reads the reply.</summary>
    public static SensorRequest Firmware() => new(FirmwareCommand, 0);

    /// <summary>Read one group of fourteen sensors on 4.x firmware, group 1..5.</summary>
    public static SensorRequest Group(int group)
    {
        if (group is < 1 or > GroupCount)
        {
            throw new ArgumentOutOfRangeException(nameof(group), group, "Sensor group must be 1..5.");
        }
        return new SensorRequest(GroupCommand, (byte)group);
    }

    /// <summary>Read one group of Hall-sensor ADC counts on wired 1.x firmware (0xF3 0x50), group 1..5.</summary>
    public static SensorRequest WiredGroup(int group)
    {
        if (group is < 1 or > GroupCount)
        {
            throw new ArgumentOutOfRangeException(nameof(group), group, "Sensor group must be 1..5.");
        }
        return new SensorRequest(WiredReadCommand, (byte)group);
    }

    /// <summary>The USB HID usage codes queried for wired 1.x group <paramref name="group"/> (1..5).</summary>
    public static ReadOnlySpan<byte> WiredGroupKeys(int group) => group switch
    {
        1 => WiredGroup1Keys,
        2 => WiredGroup2Keys,
        3 => WiredGroup3Keys,
        4 => WiredGroup4Keys,
        5 => WiredGroup5Keys,
        _ => throw new ArgumentOutOfRangeException(nameof(group), group, "Sensor group must be 1..5."),
    };

    public bool IsFirmware => Command == FirmwareCommand;

    /// <summary>A firmware query, or a 4.x or wired 1.x group read for group 1..5. <c>default</c> is none of them.</summary>
    public bool IsValid =>
        (Command == FirmwareCommand && Selector == 0)
        || (Command is GroupCommand or WiredReadCommand && Selector is >= 1 and <= GroupCount);

    /// <summary>
    /// Fills a 65-byte output report: report id 0, command, parameters, zeros. Refuses
    /// anything outside the allowlist, so a <c>default</c> struct (a struct always has
    /// one) cannot reach the device.
    /// </summary>
    public void WriteTo(Span<byte> report)
    {
        if (!IsValid)
        {
            throw new InvalidOperationException($"Command 0x{Command:X2} selector {Selector} is not on the allowlist.");
        }
        if (report.Length != SensorProtocol.ReportLength)
        {
            throw new ArgumentException("Report buffer must be 65 bytes.", nameof(report));
        }
        report.Clear();
        report[1] = Command;
        if (Command == WiredReadCommand)
        {
            report[2] = WiredAdcSubcommand;
            var keys = WiredGroupKeys(Selector);
            report[3] = (byte)keys.Length;
            for (var i = 0; i < keys.Length; i++)
            {
                report[4 + i * 3] = keys[i];
            }
            return;
        }
        report[2] = Selector;
    }
}
