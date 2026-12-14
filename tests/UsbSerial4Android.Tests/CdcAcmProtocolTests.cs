namespace UsbSerial4Android.Tests;

public sealed class CdcAcmProtocolTests
{
    private static readonly byte[] s_iadDevice = [18, 0x01, 0x00, 0x02, 0xEF, 0x02, 0x01, 64, 0x34, 0x12, 0x01, 0x00, 0x00, 0x01, 1, 2, 3, 1];
    private static readonly byte[] s_cdcDevice = [18, 0x01, 0x00, 0x02, 0x02, 0x00, 0x00, 64, 0x34, 0x12, 0x01, 0x00, 0x00, 0x01, 1, 2, 3, 1];
    private static readonly byte[] s_config = [9, 0x02, 0, 0, 4, 1, 0, 0x80, 50];

    private static byte[] Iad(byte firstInterface, byte interfaceCount = 2, byte functionClass = 0x02, byte functionSubclass = 0x02) =>
        [8, 0x0B, firstInterface, interfaceCount, functionClass, functionSubclass, 0x01, 0];

    private static byte[] Interface(byte id, byte interfaceClass, byte subclass) =>
        [9, 0x04, id, 0, 1, interfaceClass, subclass, 0, 0];

    private static byte[] Concat(params byte[][] descriptors) => [.. descriptors.SelectMany(d => d)];

    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 2)]
    [InlineData(2, -1)]
    public void FindIadFirstInterface_returns_first_interface_of_nth_acm_function(int portNumber, int expected)
    {
        byte[] raw = Concat(
            s_iadDevice, s_config,
            Iad(0), Interface(0, 0x02, 0x02), Interface(1, 0x0A, 0x00),
            Iad(2), Interface(2, 0x02, 0x02), Interface(3, 0x0A, 0x00));

        Assert.Equal(expected, CdcAcmProtocol.FindIadFirstInterface(raw, portNumber));
    }

    [Fact]
    public void FindIadFirstInterface_counts_only_acm_functions()
    {
        byte[] raw = Concat(
            s_iadDevice, s_config,
            Iad(0, functionClass: 0x01, functionSubclass: 0x01), Interface(0, 0x01, 0x01), Interface(1, 0x01, 0x02),
            Iad(2), Interface(2, 0x02, 0x02), Interface(3, 0x0A, 0x00));

        Assert.Equal(2, CdcAcmProtocol.FindIadFirstInterface(raw, 0));
    }

    [Fact]
    public void FindIadFirstInterface_needs_two_interfaces_in_the_function()
    {
        byte[] raw = Concat(s_iadDevice, s_config, Iad(0, interfaceCount: 3));

        Assert.Equal(-1, CdcAcmProtocol.FindIadFirstInterface(raw, 0));
    }

    [Fact]
    public void FindIadFirstInterface_ignores_devices_without_iad_class()
    {
        byte[] raw = Concat(s_cdcDevice, s_config, Iad(0), Interface(0, 0x02, 0x02), Interface(1, 0x0A, 0x00));

        Assert.Equal(-1, CdcAcmProtocol.FindIadFirstInterface(raw, 0));
    }

    [Theory]
    [InlineData(new byte[] { })]
    [InlineData(new byte[] { 0, 0, 0 })]
    [InlineData(new byte[] { 18, 0x01, 0x00 })]
    public void FindIadFirstInterface_handles_empty_and_truncated_descriptors(byte[] raw) =>
        Assert.Equal(-1, CdcAcmProtocol.FindIadFirstInterface(raw, 0));

    [Fact]
    public void FindIadFirstInterface_stops_at_zero_length_descriptor()
    {
        byte[] raw = Concat(s_iadDevice, [0, 0], Iad(0));

        Assert.Equal(-1, CdcAcmProtocol.FindIadFirstInterface(raw, 0));
    }

    [Theory]
    [InlineData(115200, 8, StopBits.One, Parity.None, new byte[] { 0x00, 0xC2, 0x01, 0x00, 0, 0, 8 })]
    [InlineData(9600, 7, StopBits.Two, Parity.Even, new byte[] { 0x80, 0x25, 0x00, 0x00, 2, 2, 7 })]
    [InlineData(3_000_000, 5, StopBits.OnePointFive, Parity.Space, new byte[] { 0xC0, 0xC6, 0x2D, 0x00, 1, 4, 5 })]
    public void WriteLineCoding_encodes_set_line_coding_payload(int baudRate, int dataBits, StopBits stopBits, Parity parity, byte[] expected)
    {
        byte[] payload = new byte[CdcAcmProtocol.LineCodingSize];

        CdcAcmProtocol.WriteLineCoding(payload, baudRate, dataBits, stopBits, parity);

        Assert.Equal(expected, payload);
    }

    [Theory]
    [InlineData(0, 8, StopBits.One, Parity.None, "baudRate")]
    [InlineData(9600, 4, StopBits.One, Parity.None, "dataBits")]
    [InlineData(9600, 9, StopBits.One, Parity.None, "dataBits")]
    [InlineData(9600, 8, (StopBits)3, Parity.None, "stopBits")]
    [InlineData(9600, 8, StopBits.One, (Parity)5, "parity")]
    public void WriteLineCoding_rejects_invalid_parameters(int baudRate, int dataBits, StopBits stopBits, Parity parity, string parameter)
    {
        var e = Assert.Throws<ArgumentOutOfRangeException>(() =>
            CdcAcmProtocol.WriteLineCoding(new byte[CdcAcmProtocol.LineCodingSize], baudRate, dataBits, stopBits, parity));

        Assert.Equal(parameter, e.ParamName);
    }

    [Theory]
    [InlineData(false, false, 0)]
    [InlineData(true, false, 1)]
    [InlineData(false, true, 2)]
    [InlineData(true, true, 3)]
    public void ControlLineState_sets_dtr_bit0_and_rts_bit1(bool dtr, bool rts, int expected) =>
        Assert.Equal(expected, CdcAcmProtocol.ControlLineState(dtr, rts));

    [Fact]
    public void TryParseSerialState_reads_bitmap_for_matching_interface()
    {
        byte[] packet = [0xA1, 0x20, 0, 0, 2, 0, 2, 0, 0x0B, 0x00];

        Assert.True(CdcAcmProtocol.TryParseSerialState(packet, 2, out int state));
        Assert.Equal(0x0B, state);
    }

    [Theory]
    [InlineData(new byte[] { 0xA1, 0x20, 0, 0, 3, 0, 2, 0, 0x03, 0x00 })] // other interface
    [InlineData(new byte[] { 0xA1, 0x2A, 0, 0, 2, 0, 2, 0, 0x03, 0x00 })] // other notification
    [InlineData(new byte[] { 0x21, 0x20, 0, 0, 2, 0, 2, 0, 0x03, 0x00 })] // other request type
    [InlineData(new byte[] { 0xA1, 0x20, 0, 0, 2, 0, 1, 0, 0x03, 0x00 })] // wLength < 2
    [InlineData(new byte[] { 0xA1, 0x20, 0, 0, 2, 0, 2, 0, 0x03 })]       // short packet
    public void TryParseSerialState_rejects_other_packets(byte[] packet) =>
        Assert.False(CdcAcmProtocol.TryParseSerialState(packet, 2, out _));

    [Theory]
    [InlineData(0x00, ControlLines.None)]
    [InlineData(0x01, ControlLines.Cd)]
    [InlineData(0x02, ControlLines.Dsr)]
    [InlineData(0x08, ControlLines.Ri)]
    [InlineData(0x7F, ControlLines.Cd | ControlLines.Dsr | ControlLines.Ri)]
    public void ToControlLines_maps_serial_state_input_bits(int serialState, ControlLines expected) =>
        Assert.Equal(expected, CdcAcmProtocol.ToControlLines(serialState));
}
