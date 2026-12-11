using ApexMapper.Core.Sensors;
using Xunit;

namespace ApexMapper.Core.Tests.Sensors;

public class SensorProtocolTests
{
    private static byte[] Fixture(string name) =>
        Convert.FromHexString(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "fixtures", name + ".hex")).Trim());

    [Fact]
    public void Firmware_fixture_parses_to_4_9_1()
    {
        Assert.Null(SensorProtocol.ParseFirmware(Fixture("firmware"), out var version));
        Assert.Equal("4.9.1", version);
    }

    [Fact]
    public void Rest_fixtures_parse_and_show_which_slots_have_keys()
    {
        var raw = new ushort[14];
        var filtered = new ushort[14];
        for (var group = 1; group <= 5; group++)
        {
            Assert.Null(SensorProtocol.ParseGroup(Fixture($"rest-group{group}"), raw, filtered));
            Assert.True(SensorProtocol.IsPlausibleGroup(raw));
        }

        // Group 3 on the US layout: slot 12 has no key, everything else does.
        SensorProtocol.ParseGroup(Fixture("rest-group3"), raw, filtered);
        Assert.False(SensorProtocol.HasSensor(raw[12]));
        Assert.True(SensorProtocol.HasSensor(raw[1]));
        Assert.InRange(raw[1], 800, 900);
    }

    [Fact]
    public void Held_w_fixture_shows_w_at_the_ceiling()
    {
        var raw = new ushort[14];
        var filtered = new ushort[14];
        Assert.Null(SensorProtocol.ParseGroup(Fixture("w-held-group2"), raw, filtered));
        Assert.Equal(4095, raw[2]);
        Assert.InRange(filtered[2], 4090, 4095);
        Assert.InRange(raw[1], 800, 900);
    }

    [Fact]
    public void Structural_checks_reject_bad_replies()
    {
        var raw = new ushort[14];
        var filtered = new ushort[14];
        var good = Fixture("rest-group2");

        var wrongLength = good[..64];
        Assert.NotNull(SensorProtocol.ParseGroup(wrongLength, raw, filtered));

        var badId = (byte[])good.Clone();
        badId[0] = 1;
        Assert.NotNull(SensorProtocol.ParseGroup(badId, raw, filtered));

        var badPadding = (byte[])good.Clone();
        badPadding[60] = 7;
        Assert.NotNull(SensorProtocol.ParseGroup(badPadding, raw, filtered));

        var overRange = (byte[])good.Clone();
        overRange[2] = 0x10;
        Assert.NotNull(SensorProtocol.ParseGroup(overRange, raw, filtered));
    }

    [Fact]
    public void Plausibility_rejects_all_zero_and_all_identical_groups()
    {
        Assert.False(SensorProtocol.IsPlausibleGroup(new ushort[14]));
        var same = new ushort[14];
        Array.Fill(same, (ushort)850);
        Assert.False(SensorProtocol.IsPlausibleGroup(same));
    }

    /// <summary>The reply is the one a TKL Gen 3 on firmware 1.19.7 sent (issue #14).</summary>
    [Fact]
    public void A_firmware_reply_that_leads_with_the_command_and_a_zero_status_parses_to_its_version()
    {
        var reply = new byte[65];
        Convert.FromHexString("009000312E31392E37").CopyTo(reply, 0);
        Assert.Null(SensorProtocol.ParseFirmware(reply, out var version));
        Assert.Equal("1.19.7", version);
        reply[2] = 0xFF;
        Assert.NotNull(SensorProtocol.ParseFirmware(reply, out _));
    }

    [Fact]
    public void Firmware_parsing_rejects_non_version_replies()
    {
        var reply = new byte[65];
        Assert.NotNull(SensorProtocol.ParseFirmware(reply, out _));
        "abc"u8.CopyTo(reply.AsSpan(1));
        Assert.NotNull(SensorProtocol.ParseFirmware(reply, out _));
        Array.Clear(reply);
        "4.9.1"u8.CopyTo(reply.AsSpan(1));
        reply[40] = 3;
        Assert.NotNull(SensorProtocol.ParseFirmware(reply, out _));
        reply[40] = 0;
        reply[0] = 1;
        Assert.NotNull(SensorProtocol.ParseFirmware(reply, out _));
    }

    [Fact]
    public void A_rebuilt_group_reply_parses_back_to_both_halves()
    {
        var raw = new ushort[SensorProtocol.SensorsPerGroup];
        var filtered = new ushort[SensorProtocol.SensorsPerGroup];
        for (var i = 0; i < raw.Length; i++)
        {
            raw[i] = (ushort)(100 + i);
            filtered[i] = (ushort)(4000 - i);
        }

        var reply = SensorProtocol.BuildGroupReply(raw, filtered);

        var parsedRaw = new ushort[SensorProtocol.SensorsPerGroup];
        var parsedFiltered = new ushort[SensorProtocol.SensorsPerGroup];
        Assert.Null(SensorProtocol.ParseGroup(reply, parsedRaw, parsedFiltered));
        Assert.Equal(raw, parsedRaw);
        Assert.Equal(filtered, parsedFiltered);
    }

    [Fact]
    public void Only_allowlisted_commands_can_be_built()
    {
        var report = new byte[65];
        SensorRequest.Firmware().WriteTo(report);
        Assert.Equal(0x90, report[1]);
        Assert.Equal(0, report[2]);
        SensorRequest.Group(3).WriteTo(report);
        Assert.Equal(0xD7, report[1]);
        Assert.Equal(3, report[2]);
        Assert.Throws<ArgumentOutOfRangeException>(() => SensorRequest.Group(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => SensorRequest.Group(6));

        SensorRequest.WiredGroup(2).WriteTo(report);
        Assert.Equal(0xF3, report[1]);
        Assert.Equal(0x50, report[2]);
        Assert.Equal(14, report[3]);
        Assert.Equal(0x2B, report[4]);
        Assert.Equal(0x1A, report[4 + 2 * 3]);
        SensorRequest.WiredGroup(5).WriteTo(report);
        Assert.Equal(12, report[3]);
        Assert.Equal(0xE0, report[4]);
        Assert.Equal(0, report[4 + 12 * 3]);
        Assert.Throws<ArgumentOutOfRangeException>(() => SensorRequest.WiredGroup(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => SensorRequest.WiredGroup(6));

        // A struct always has a default value; it must be refused at the only exit.
        Assert.False(default(SensorRequest).IsValid);
        Assert.Throws<InvalidOperationException>(() => default(SensorRequest).WriteTo(report));
        Assert.Equal(0xF3, report[1]);

        var commands = Enumerable.Range(1, 5).Select(g => SensorRequest.Group(g).Command)
            .Concat(Enumerable.Range(1, 5).Select(g => SensorRequest.WiredGroup(g).Command))
            .Append(SensorRequest.Firmware().Command).Distinct().Order().ToArray();
        Assert.Equal(new byte[] { 0x90, 0xD7, 0xF3 }, commands);
    }

    [Fact]
    public void Wired_1x_group_replies_round_trip_and_zero_fill_group_5_tail()
    {
        var raw = new ushort[SensorProtocol.SensorsPerGroup];
        var filtered = new ushort[SensorProtocol.SensorsPerGroup];

        for (var group = 1; group <= SensorRequest.GroupCount; group++)
        {
            var keys = SensorRequest.WiredGroupKeys(group);
            var samples = new ushort[SensorProtocol.SensorsPerGroup];
            for (var i = 0; i < keys.Length; i++)
            {
                samples[i] = (ushort)(300 + group * 10 + i);
            }

            var reply = SensorProtocol.BuildWiredGroupReply(group, samples);
            Assert.Null(SensorProtocol.ParseWiredGroup(group, reply, raw, filtered));
            Assert.True(SensorProtocol.IsPlausibleGroup(raw));
            Assert.Equal(samples, raw);
            Assert.Equal(samples, filtered);
        }
    }

    [Fact]
    public void Wired_1x_structural_checks_reject_bad_replies()
    {
        var raw = new ushort[SensorProtocol.SensorsPerGroup];
        var filtered = new ushort[SensorProtocol.SensorsPerGroup];
        var samples = Enumerable.Range(0, 14).Select(i => (ushort)(320 + i)).ToArray();
        var good = SensorProtocol.BuildWiredGroupReply(2, samples);

        Assert.NotNull(SensorProtocol.ParseWiredGroup(2, good[..64], raw, filtered));

        var badId = (byte[])good.Clone();
        badId[0] = 1;
        Assert.NotNull(SensorProtocol.ParseWiredGroup(2, badId, raw, filtered));

        var badStatus = (byte[])good.Clone();
        badStatus[2] = 0xFF;
        Assert.NotNull(SensorProtocol.ParseWiredGroup(2, badStatus, raw, filtered));

        var badSubcommand = (byte[])good.Clone();
        badSubcommand[3] = 0x51;
        Assert.NotNull(SensorProtocol.ParseWiredGroup(2, badSubcommand, raw, filtered));

        var badCount = (byte[])good.Clone();
        badCount[4] = 13;
        Assert.NotNull(SensorProtocol.ParseWiredGroup(2, badCount, raw, filtered));

        // Group 3's reply parsed as group 2 fails on echoed key codes.
        var shifted = SensorProtocol.BuildWiredGroupReply(3, samples);
        Assert.NotNull(SensorProtocol.ParseWiredGroup(2, shifted, raw, filtered));

        var overRange = (byte[])good.Clone();
        overRange[7] = 0x10;
        Assert.NotNull(SensorProtocol.ParseWiredGroup(2, overRange, raw, filtered));

        var badPadding = (byte[])good.Clone();
        badPadding[^1] = 0x5A;
        Assert.NotNull(SensorProtocol.ParseWiredGroup(2, badPadding, raw, filtered));
    }
}
