namespace UsbSerial4Android;

/// <summary>Parity, with values matching the CDC <c>SET_LINE_CODING</c> bParityType field.</summary>
public enum Parity : byte
{
    None = 0,
    Odd = 1,
    Even = 2,
    Mark = 3,
    Space = 4,
}

/// <summary>Stop bits, with values matching the CDC <c>SET_LINE_CODING</c> bCharFormat field.</summary>
public enum StopBits : byte
{
    One = 0,
    OnePointFive = 1,
    Two = 2,
}

/// <summary>Modem control lines.</summary>
[Flags]
public enum ControlLines
{
    None = 0,

    /// <summary>Request To Send (output).</summary>
    Rts = 1 << 0,

    /// <summary>Clear To Send (input). Not reported by CDC ACM.</summary>
    Cts = 1 << 1,

    /// <summary>Data Terminal Ready (output).</summary>
    Dtr = 1 << 2,

    /// <summary>Data Set Ready (input).</summary>
    Dsr = 1 << 3,

    /// <summary>Carrier Detect (input).</summary>
    Cd = 1 << 4,

    /// <summary>Ring Indicator (input).</summary>
    Ri = 1 << 5,
}

/// <summary>
/// Thrown when a write times out before all data was sent.
/// <see cref="BytesTransferred"/> holds the number of bytes that were sent.
/// </summary>
public sealed class SerialTimeoutException(string message, int bytesTransferred) : TimeoutException(message)
{
    public int BytesTransferred { get; } = bytesTransferred;
}
