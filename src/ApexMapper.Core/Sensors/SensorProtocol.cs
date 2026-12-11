using System.Buffers.Binary;
using System.Text;

namespace ApexMapper.Core.Sensors;

/// <summary>
/// Pure parsing of the Apex Pro vendor replies. Verified on firmware 4.9.1 with the
/// captures in the Windows test project's fixtures folder, and on 4.16.8 against the
/// live board.
///
/// Reply layout for a group read (65 bytes): byte 0 is the report id and must be 0;
/// bytes 1..28 are fourteen raw uint16 little-endian samples; bytes 29..56 are the
/// firmware's filtered copies; bytes 57..64 must be zero. Samples are 12-bit.
/// Group replies carry no command echo, so callers must serialise exchanges.
/// </summary>
public static class SensorProtocol
{
    public const int ReportLength = 65;
    public const int SensorsPerGroup = 14;
    public const int SensorCount = SensorRequest.GroupCount * SensorsPerGroup;
    public const int MaxCount = 4095;

    /// <summary>A slot without a physical key reads under this at rest (4 to 9 seen; keys read about 850).</summary>
    public const int AbsentSensorCeiling = 50;

    private const int RawOffset = 1;
    private const int FilteredOffset = 29;
    private const int PaddingOffset = 57;

    /// <summary>
    /// Parses a firmware reply. Returns an error, or null with the version set. The 4.x
    /// and 3.x firmware put the version at byte 1. The wired 1.x firmware puts the
    /// command and a zero status ahead of it, as a TKL Gen 3 on 1.19.7 did (issue #14).
    /// </summary>
    public static string? ParseFirmware(ReadOnlySpan<byte> reply, out string version)
    {
        version = string.Empty;
        if (reply.Length != ReportLength)
        {
            return $"Expected a {ReportLength}-byte reply, got {reply.Length}.";
        }
        if (reply[0] != 0)
        {
            return "Reply report id was not zero.";
        }
        var text = reply[1..];
        if (text[0] == SensorRequest.FirmwareCommand && text[1] == 0)
        {
            text = text[2..];
        }
        var end = text.IndexOf((byte)0);
        if (end < 0)
        {
            end = text.Length;
        }
        if (end == 0)
        {
            return "Firmware reply was empty.";
        }
        for (var i = 0; i < end; i++)
        {
            if (text[i] is < 0x20 or > 0x7E)
            {
                return "Firmware reply was not printable ASCII.";
            }
        }
        for (var i = end; i < text.Length; i++)
        {
            if (text[i] != 0)
            {
                return "Firmware reply had bytes after the terminator.";
            }
        }
        version = Encoding.ASCII.GetString(text[..end]);
        return LooksLikeVersion(version) ? null : $"Firmware reply '{version}' does not look like a version.";
    }

    /// <summary>Digits and dots, at least one dot, nothing else, as in 4.9.1.</summary>
    public static bool LooksLikeVersion(string text) =>
        text.Length is >= 3 and <= 16 && text.Contains('.') && text.All(c => char.IsAsciiDigit(c) || c == '.') && !text.StartsWith('.') && !text.EndsWith('.');

    /// <summary>
    /// True when a firmware reply leads with the 0x90 command echo and a zero status
    /// byte, which identifies wired 1.x firmware (uses 0xF3 0x50 sensor reads instead of 0xD7).
    /// </summary>
    public static bool IsWired1xFirmwareReply(ReadOnlySpan<byte> reply) =>
        reply.Length == ReportLength
        && reply[0] == 0
        && reply[1] == SensorRequest.FirmwareCommand
        && reply[2] == 0;

    /// <summary>
    /// Parses a wired 1.x (0xF3 0x50) group reply into fourteen raw and filtered samples.
    /// Reply layout (65 bytes): byte 0 is report id 0; bytes 1..4 are 0xF3, 0x00 (status),
    /// 0x50, and key count N; followed by N triples of (HID usage code, uint16 LE sample);
    /// trailing bytes must be zero. Group 5 has twelve keys; slots 12 and 13 are set to 0.
    /// </summary>
    public static string? ParseWiredGroup(int group, ReadOnlySpan<byte> reply, Span<ushort> raw, Span<ushort> filtered)
    {
        if (raw.Length < SensorsPerGroup || filtered.Length < SensorsPerGroup)
        {
            throw new ArgumentException("Output spans must hold fourteen samples.");
        }
        var keys = SensorRequest.WiredGroupKeys(group);
        if (reply.Length != ReportLength)
        {
            return $"Expected a {ReportLength}-byte reply, got {reply.Length}.";
        }
        if (reply[0] != 0)
        {
            return "Reply report id was not zero.";
        }
        if (reply[1] != SensorRequest.WiredReadCommand || reply[2] != 0 || reply[3] != SensorRequest.WiredAdcSubcommand)
        {
            return "Reply header did not match the wired sensor read.";
        }
        if (reply[4] != keys.Length)
        {
            return $"Expected {keys.Length} key samples in reply, got {reply[4]}.";
        }
        var payloadEnd = 5 + keys.Length * 3;
        for (var i = payloadEnd; i < ReportLength; i++)
        {
            if (reply[i] != 0)
            {
                return "Reply padding was not zero.";
            }
        }
        for (var i = 0; i < keys.Length; i++)
        {
            var offset = 5 + i * 3;
            if (reply[offset] != keys[i])
            {
                return "Reply key code did not match the requested group.";
            }
            var sample = BinaryPrimitives.ReadUInt16LittleEndian(reply.Slice(offset + 1, 2));
            if (sample > MaxCount)
            {
                return "A sample exceeded the 12-bit range.";
            }
            raw[i] = sample;
            filtered[i] = sample;
        }
        for (var i = keys.Length; i < SensorsPerGroup; i++)
        {
            raw[i] = 0;
            filtered[i] = 0;
        }
        return null;
    }

    /// <summary>A wired 1.x (0xF3 0x50) group reply rebuilt from samples: the inverse of <see cref="ParseWiredGroup"/>.</summary>
    public static byte[] BuildWiredGroupReply(int group, ReadOnlySpan<ushort> samples)
    {
        var keys = SensorRequest.WiredGroupKeys(group);
        if (samples.Length < keys.Length)
        {
            throw new ArgumentException($"Expected at least {keys.Length} samples for group {group}.", nameof(samples));
        }
        var reply = new byte[ReportLength];
        reply[1] = SensorRequest.WiredReadCommand;
        reply[2] = 0;
        reply[3] = SensorRequest.WiredAdcSubcommand;
        reply[4] = (byte)keys.Length;
        for (var i = 0; i < keys.Length; i++)
        {
            var offset = 5 + i * 3;
            reply[offset] = keys[i];
            BinaryPrimitives.WriteUInt16LittleEndian(reply.AsSpan(offset + 1, 2), samples[i]);
        }
        return reply;
    }

    /// <summary>
    /// Parses a group reply into fourteen raw and fourteen filtered samples. Returns an
    /// error, or null on success. Structural only; see the plausibility checks below.
    /// </summary>
    public static string? ParseGroup(ReadOnlySpan<byte> reply, Span<ushort> raw, Span<ushort> filtered)
    {
        if (raw.Length < SensorsPerGroup || filtered.Length < SensorsPerGroup)
        {
            throw new ArgumentException("Output spans must hold fourteen samples.");
        }
        if (reply.Length != ReportLength)
        {
            return $"Expected a {ReportLength}-byte reply, got {reply.Length}.";
        }
        if (reply[0] != 0)
        {
            return "Reply report id was not zero.";
        }
        for (var i = PaddingOffset; i < ReportLength; i++)
        {
            if (reply[i] != 0)
            {
                return "Reply padding was not zero.";
            }
        }
        for (var i = 0; i < SensorsPerGroup; i++)
        {
            var r = BinaryPrimitives.ReadUInt16LittleEndian(reply.Slice(RawOffset + 2 * i, 2));
            var f = BinaryPrimitives.ReadUInt16LittleEndian(reply.Slice(FilteredOffset + 2 * i, 2));
            if (r > MaxCount || f > MaxCount)
            {
                return "A sample exceeded the 12-bit range.";
            }
            raw[i] = r;
            filtered[i] = f;
        }
        return null;
    }

    /// <summary>A group reply as the keyboard sends it, rebuilt from fourteen raw and fourteen filtered samples: the inverse of <see cref="ParseGroup"/>.</summary>
    public static byte[] BuildGroupReply(ReadOnlySpan<ushort> raw, ReadOnlySpan<ushort> filtered)
    {
        var reply = new byte[ReportLength];
        for (var i = 0; i < SensorsPerGroup; i++)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(reply.AsSpan(RawOffset + 2 * i), raw[i]);
            BinaryPrimitives.WriteUInt16LittleEndian(reply.AsSpan(FilteredOffset + 2 * i), filtered[i]);
        }
        return reply;
    }

    /// <summary>A group whose samples are all zero or all identical is not sensor data.</summary>
    public static bool IsPlausibleGroup(ReadOnlySpan<ushort> raw)
    {
        var allZero = true;
        var allSame = true;
        for (var i = 0; i < raw.Length; i++)
        {
            allZero &= raw[i] == 0;
            allSame &= raw[i] == raw[0];
        }
        return !allZero && !allSame;
    }

    public static bool HasSensor(ushort restReading) => restReading > AbsentSensorCeiling;
}
