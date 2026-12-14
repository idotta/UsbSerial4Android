using System.Buffers.Binary;

namespace UsbSerial4Android;

/// <summary>
/// The parts of USB CDC ACM (USB CDC 1.1, PSTN 1.2) that are plain byte handling, kept free of Android types.
/// </summary>
internal static class CdcAcmProtocol
{
    public const int ClassComm = 0x02;
    public const int ClassCdcData = 0x0A;
    public const int ClassMisc = 0xEF;
    public const int SubclassAcm = 0x02;

    /// <summary>bmRequestType for class requests to an interface: USB_TYPE_CLASS | USB_RECIP_INTERFACE.</summary>
    public const int RequestTypeClassInterface = 0x21;

    /// <summary>bmRequestType for standard requests to the device, device to host.</summary>
    public const int RequestTypeStandardDeviceIn = 0x80;

    public const int RequestGetStatus = 0x00;
    public const int RequestSetLineCoding = 0x20;
    public const int RequestSetControlLineState = 0x22;
    public const int RequestSendBreak = 0x23;

    public const int LineCodingSize = 7;
    public const int SerialStateNotificationSize = 10;

    public const int BreakOn = 0xFFFF;
    public const int BreakOff = 0;

    private const byte NotificationRequestType = 0xA1;
    private const byte NotificationSerialState = 0x20;

    private const int SerialStateCd = 0x01;
    private const int SerialStateDsr = 0x02;
    private const int SerialStateRi = 0x08;

    /// <summary>Encodes a <c>SET_LINE_CODING</c> payload into <paramref name="destination"/>.</summary>
    public static void WriteLineCoding(Span<byte> destination, int baudRate, int dataBits, StopBits stopBits, Parity parity)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(baudRate);
        if (dataBits is < 5 or > 8)
            throw new ArgumentOutOfRangeException(nameof(dataBits), dataBits, "Data bits must be 5 to 8");
        if (!Enum.IsDefined(stopBits))
            throw new ArgumentOutOfRangeException(nameof(stopBits), stopBits, null);
        if (!Enum.IsDefined(parity))
            throw new ArgumentOutOfRangeException(nameof(parity), parity, null);

        BinaryPrimitives.WriteInt32LittleEndian(destination, baudRate); // dwDTERate
        destination[4] = (byte)stopBits;                                // bCharFormat
        destination[5] = (byte)parity;                                  // bParityType
        destination[6] = (byte)dataBits;                                // bDataBits
    }

    /// <summary>wValue of <c>SET_CONTROL_LINE_STATE</c>.</summary>
    public static int ControlLineState(bool dtr, bool rts) => (rts ? 0x2 : 0) | (dtr ? 0x1 : 0);

    /// <summary>
    /// For IAD devices (https://www.usb.org/sites/default/files/iadclasscode_r10.pdf), returns the first
    /// interface of the <paramref name="portNumber"/>-th ACM function, else -1.
    /// </summary>
    /// <param name="descriptors">Raw descriptors, as from <c>UsbDeviceConnection.getRawDescriptors()</c>.</param>
    /// <param name="portNumber">Zero-based index of the ACM function.</param>
    public static int FindIadFirstInterface(ReadOnlySpan<byte> descriptors, int portNumber)
    {
        bool first = true;
        int port = -1;
        while (!descriptors.IsEmpty)
        {
            int length = descriptors[0];
            if (length == 0)
                break;
            ReadOnlySpan<byte> d = descriptors[..Math.Min(length, descriptors.Length)];
            descriptors = descriptors[d.Length..];

            if (first)
            {
                first = false;
                bool isIadDevice = d.Length == 18
                    && d[1] == 0x01         // bDescriptorType == DEVICE
                    && d[4] == ClassMisc    // bDeviceClass
                    && d[5] == 0x02         // bDeviceSubClass == common class
                    && d[6] == 0x01;        // bDeviceProtocol == IAD
                if (!isIadDevice)
                    return -1;
                continue;
            }

            if (d.Length == 8
                && d[1] == 0x0B             // bDescriptorType == INTERFACE_ASSOCIATION
                && d[4] == ClassComm        // bFunctionClass
                && d[5] == SubclassAcm)     // bFunctionSubClass
            {
                port++;
                if (port == portNumber && d[3] == 2) // bInterfaceCount
                    return d[2];                     // bFirstInterface
            }
        }
        return -1;
    }

    /// <summary>
    /// Parses a <c>SERIAL_STATE</c> notification for interface <paramref name="interfaceIndex"/>.
    /// </summary>
    /// <returns>False if <paramref name="packet"/> is any other notification.</returns>
    public static bool TryParseSerialState(ReadOnlySpan<byte> packet, int interfaceIndex, out int serialState)
    {
        serialState = 0;
        if (packet.Length != SerialStateNotificationSize
            || packet[0] != NotificationRequestType
            || packet[1] != NotificationSerialState
            || BinaryPrimitives.ReadUInt16LittleEndian(packet[4..]) != interfaceIndex // wIndex
            || BinaryPrimitives.ReadUInt16LittleEndian(packet[6..]) < 2)             // wLength
        {
            return false;
        }
        serialState = BinaryPrimitives.ReadUInt16LittleEndian(packet[8..]);
        return true;
    }

    /// <summary>The input lines in a <c>SERIAL_STATE</c> bitmap.</summary>
    public static ControlLines ToControlLines(int serialState)
    {
        ControlLines lines = ControlLines.None;
        if ((serialState & SerialStateDsr) != 0)
            lines |= ControlLines.Dsr;
        if ((serialState & SerialStateCd) != 0)
            lines |= ControlLines.Cd;
        if ((serialState & SerialStateRi) != 0)
            lines |= ControlLines.Ri;
        return lines;
    }
}
