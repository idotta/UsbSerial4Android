using Android.Hardware.Usb;
using Android.Runtime;
using Android.Util;
using Java.Nio;

namespace UsbSerial4Android;

/// <summary>
/// One CDC ACM serial port.
/// </summary>
/// <remarks>
/// Ported from <c>CdcAcmSerialDriver.CdcAcmSerialPort</c> and <c>CommonUsbSerialPort</c> in
/// https://github.com/mik3y/usb-serial-for-android (master after 3.12.0).
/// <para>
/// Thread safety: one thread may read while others write, change control lines, or close the port.
/// Concurrent reads are not supported.
/// </para>
/// </remarks>
public sealed class CdcAcmSerialPort : IDisposable
{
    /// <summary><see cref="PortNumber"/> of the single-interface fallback.</summary>
    internal const int SingleInterfacePortNumber = -1;

    private const string Tag = nameof(CdcAcmSerialPort);

    /// <summary>bulkTransfer limit before Android 9.</summary>
    private const int MaxLegacyReadSize = 16 * 1024;

    private const int ControlTimeoutMs = 5000;

    private volatile Session? _session;
    private int _disposed;

    // Read side: touched by the reading thread, and by Dispose once the read has returned.
    private readonly Lock _readLock = new();
    private JavaByteArray? _readArray;
    private ByteBuffer? _readBuffer;

    private readonly Lock _writeLock = new();
    private JavaByteArray? _writeArray;

    private readonly Lock _controlLinesLock = new();
    private bool _dtr;
    private bool _rts;

    internal CdcAcmSerialPort(CdcAcmDriver driver, int portNumber)
    {
        Driver = driver;
        PortNumber = portNumber;
    }

    public CdcAcmDriver Driver { get; }

    public UsbDevice Device => Driver.Device;

    /// <summary>Port index within the device, or -1 for the single-interface fallback.</summary>
    public int PortNumber { get; }

    public bool IsOpen => _session is not null;

    public UsbEndpoint? ReadEndpoint => _session?.ReadEndpoint;

    public UsbEndpoint? WriteEndpoint => _session?.WriteEndpoint;

    /// <summary>
    /// Serial number of the open connection, or null.
    /// Throws <see cref="Java.Lang.SecurityException"/> from target SDK 29 if USB permission was not granted.
    /// </summary>
    public string? Serial => _session?.Connection.Serial;

    /// <summary>The input/output lines a CDC ACM port can report or set.</summary>
    public static ControlLines SupportedControlLines =>
        ControlLines.Rts | ControlLines.Dtr | ControlLines.Dsr | ControlLines.Cd | ControlLines.Ri;

    /// <summary>
    /// Opens the port. Ownership of <paramref name="connection"/> passes to the port, which closes it on
    /// <see cref="Close"/>, or right away if opening fails.
    /// </summary>
    /// <param name="connection">From <see cref="UsbManager.OpenDevice(UsbDevice)"/>.</param>
    /// <exception cref="InvalidOperationException">The port is already open.</exception>
    /// <exception cref="IOException">The device could not be set up.</exception>
    public void Open(UsbDeviceConnection connection)
    {
        ObjectDisposedException.ThrowIf(_disposed != 0, this);
        ArgumentNullException.ThrowIfNull(connection);
        if (_session is not null)
            throw new InvalidOperationException("Already open");

        Session session;
        try
        {
            session = CreateSession(connection);
        }
        catch
        {
            connection.Close();
            throw;
        }
        if (Interlocked.CompareExchange(ref _session, session, null) is not null)
        {
            session.Close(_readLock);
            throw new InvalidOperationException("Already open");
        }

        SetReadQueue(ReadQueueBufferCount, ReadQueueBufferSize);
    }

    /// <summary>
    /// Closes the port and its <see cref="UsbDeviceConnection"/>, unblocking a pending <see cref="Read"/>.
    /// Does nothing if the port is not open.
    /// </summary>
    public void Close() => Interlocked.Exchange(ref _session, null)?.Close(_readLock);

    /// <summary>Closes the port and releases its transfer buffers.</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;
        Close();
        lock (_readLock)
        {
            _readArray?.Dispose();
            _readArray = null;
            _readBuffer?.Dispose();
            _readBuffer = null;
        }
        lock (_writeLock)
        {
            _writeArray?.Dispose();
            _writeArray = null;
        }
    }

    private Session CreateSession(UsbDeviceConnection connection)
    {
        UsbInterface? controlInterface = null, dataInterface = null;
        UsbEndpoint? controlEndpoint = null, readEndpoint = null, writeEndpoint = null;
        int controlIndex = 0;

        if (PortNumber == SingleInterfacePortNumber)
        {
            // Inspired by the cdc-acm driver in the Linux kernel.
            Log.Debug(Tag, "device might be castrated ACM device, trying single interface logic");
            controlInterface = dataInterface = Device.GetInterface(0);
            if (!connection.ClaimInterface(controlInterface, true))
                throw new IOException("Could not claim shared control/data interface");
            for (int i = 0; i < controlInterface.EndpointCount; i++)
            {
                UsbEndpoint? ep = controlInterface.GetEndpoint(i);
                if (ep is null)
                    continue;
                if (ep.Direction == UsbAddressing.In && ep.Type == UsbAddressing.XferInterrupt)
                    controlEndpoint = ep;
                else if (ep.Direction == UsbAddressing.In && ep.Type == UsbAddressing.XferBulk)
                    readEndpoint = ep;
                else if (ep.Direction == UsbAddressing.Out && ep.Type == UsbAddressing.XferBulk)
                    writeEndpoint = ep;
            }
            if (controlEndpoint is null)
                throw new IOException("No control endpoint");
        }
        else
        {
            int iad = CdcAcmProtocol.FindIadFirstInterface(connection.GetRawDescriptors(), PortNumber);
            Log.Debug(Tag, $"interface count={Device.InterfaceCount}, IAD={iad}");
            if (iad >= 0)
            {
                for (int i = 0; i < Device.InterfaceCount; i++)
                {
                    UsbInterface usbInterface = Device.GetInterface(i);
                    if (usbInterface.Id != iad && usbInterface.Id != iad + 1)
                        continue;
                    if (usbInterface.IsAcmControl)
                    {
                        controlIndex = usbInterface.Id;
                        controlInterface = usbInterface;
                    }
                    if (usbInterface.IsCdcData)
                        dataInterface = usbInterface;
                }
            }
            if (controlInterface is null || dataInterface is null)
            {
                Log.Debug(Tag, "no IAD fallback");
                int controlCount = 0, dataCount = 0;
                for (int i = 0; i < Device.InterfaceCount; i++)
                {
                    UsbInterface usbInterface = Device.GetInterface(i);
                    if (usbInterface.IsAcmControl && controlCount++ == PortNumber)
                    {
                        controlIndex = usbInterface.Id;
                        controlInterface = usbInterface;
                    }
                    if (usbInterface.IsCdcData && dataCount++ == PortNumber)
                        dataInterface = usbInterface;
                }
            }

            if (controlInterface is null)
                throw new IOException("No control interface");
            if (!connection.ClaimInterface(controlInterface, true))
                throw new IOException("Could not claim control interface");
            controlEndpoint = controlInterface.GetEndpoint(0);
            if (controlEndpoint is null || controlEndpoint.Direction != UsbAddressing.In || controlEndpoint.Type != UsbAddressing.XferInterrupt)
                throw new IOException("Invalid control endpoint");

            if (dataInterface is null)
                throw new IOException("No data interface");
            if (!connection.ClaimInterface(dataInterface, true))
                throw new IOException("Could not claim data interface");
            for (int i = 0; i < dataInterface.EndpointCount; i++)
            {
                UsbEndpoint? ep = dataInterface.GetEndpoint(i);
                if (ep is null || ep.Type != UsbAddressing.XferBulk)
                    continue;
                if (ep.Direction == UsbAddressing.In)
                    readEndpoint = ep;
                else if (ep.Direction == UsbAddressing.Out)
                    writeEndpoint = ep;
            }
        }

        if (readEndpoint is null || writeEndpoint is null)
            throw new IOException("Could not get read & write endpoints");
        var readRequest = new UsbRequest();
        if (!readRequest.Initialize(connection, readEndpoint))
            throw new IOException("Could not initialize USB read request");
        return new Session(connection, controlInterface, dataInterface, controlEndpoint, readEndpoint, writeEndpoint, controlIndex, readRequest);
    }

    /// <summary>
    /// Number of read buffers kept queued in the kernel while the caller processes data, reducing loss
    /// at high baud rates with continuous transfers. 0 disables the queue.
    /// </summary>
    public int ReadQueueBufferCount { get; private set; }

    public int ReadQueueBufferSize { get; private set; }

    /// <summary>The read queue requests of the open connection.</summary>
    internal IReadOnlyList<UsbRequest> ReadQueueRequests => _session?.ReadQueueRequests ?? [];

    /// <summary>
    /// Enables or resizes the read queue. While enabled, <see cref="Read"/> must use timeout 0 and a
    /// destination of at least <see cref="ReadQueueBufferSize"/> bytes.
    /// </summary>
    /// <param name="bufferCount">Number of queued buffers, 0 to disable.</param>
    /// <param name="bufferSize">Size of each buffer, 0 for the read endpoint's max packet size.</param>
    /// <exception cref="InvalidOperationException">The port is open and the count would shrink or the size change.</exception>
    /// <exception cref="IOException">The port is open and queueing failed. The port is closed.</exception>
    public void SetReadQueue(int bufferCount, int bufferSize = 0)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(bufferCount);
        ArgumentOutOfRangeException.ThrowIfNegative(bufferSize);
        if (_session is { } session)
        {
            if (bufferCount < ReadQueueBufferCount)
                throw new InvalidOperationException("Cannot reduce bufferCount when port is open");
            int maxPacketSize = session.ReadEndpoint.MaxPacketSize;
            if (bufferSize == 0)
                bufferSize = maxPacketSize;
            if (ReadQueueBufferSize == 0)
                ReadQueueBufferSize = maxPacketSize;
            if (ReadQueueBufferCount != 0 && bufferSize != ReadQueueBufferSize)
                throw new InvalidOperationException("Cannot change bufferSize when port is open");
            try
            {
                session.FillReadQueue(bufferCount, bufferSize);
            }
            catch
            {
                // Requests queued before the failure would be reaped by reads that don't expect them.
                Close();
                throw;
            }
        }
        ReadQueueBufferCount = bufferCount;
        ReadQueueBufferSize = bufferSize;
    }

    /// <summary>
    /// Reads available data into <paramref name="destination"/>.
    /// </summary>
    /// <param name="destination">Receives the data.</param>
    /// <param name="timeoutMs">
    /// 0 waits indefinitely and is the recommended mode: it uses an async USB request, which avoids
    /// the data loss <c>bulkTransfer</c> shows with short timeouts at high baud rates.
    /// </param>
    /// <returns>Bytes read; 0 on timeout.</returns>
    /// <exception cref="IOException">The connection failed or the port was closed.</exception>
    public int Read(Span<byte> destination, int timeoutMs = 0)
    {
        if (destination.IsEmpty)
            throw new ArgumentException("Read buffer too small", nameof(destination));
        ArgumentOutOfRangeException.ThrowIfNegative(timeoutMs);
        lock (_readLock)
        {
            ObjectDisposedException.ThrowIf(_disposed != 0, this);
            Session session = _session ?? throw ConnectionClosed();
            return timeoutMs == 0 ? ReadWithRequest(session, destination) : ReadWithBulkTransfer(session, destination, timeoutMs);
        }
    }

    private int ReadWithBulkTransfer(Session session, Span<byte> destination, int timeoutMs)
    {
        if (ReadQueueBufferCount != 0)
            throw new InvalidOperationException("Cannot use timeout != 0 if read queue is enabled");
        // bulkTransfer loses data with short timeouts + high baud rates + continuous transfer, and
        // requestWait(timeout) crashes in libusbhost with short timeouts, so upstream keeps bulkTransfer here.
        long endTime = Environment.TickCount64 + timeoutMs;
        int length = OperatingSystem.IsAndroidVersionAtLeast(28) ? destination.Length : Math.Min(destination.Length, MaxLegacyReadSize);
        JavaByteArray array = JavaByteArray.Ensure(ref _readArray, length);
        int read = JniUsb.BulkTransfer(session.Connection, session.ReadEndpoint, array, length, timeoutMs);
        if (read > 0)
            array.CopyTo(destination[..read]);
        else if (read == -1) // timeout, connection lost, buffer too small, ...
            session.TestConnection(Environment.TickCount64 < endTime);
        return Math.Max(read, 0);
    }

    private int ReadWithRequest(Session session, Span<byte> destination)
    {
        bool useQueue = ReadQueueBufferCount != 0;
        if (useQueue)
        {
            if (destination.Length < ReadQueueBufferSize)
                throw new ArgumentException($"Read buffer must hold at least {ReadQueueBufferSize} bytes when read queue is enabled", nameof(destination));
        }
        else
        {
            if (_readBuffer is null || _readBuffer.Capacity() < destination.Length)
            {
                _readBuffer?.Dispose();
                _readBuffer = ByteBuffer.AllocateDirect(destination.Length)!;
            }
            _readBuffer.Clear();
            _readBuffer.Limit(destination.Length);
            if (!session.ReadRequest.Queue(_readBuffer))
                throw new IOException("Queueing USB request failed");
        }

        UsbRequest response = session.Connection.RequestWait() ?? throw new IOException("Waiting for USB request failed");
        ByteBuffer buffer;
        if (useQueue)
        {
            session.OnQueuedRequestReaped();
            buffer = response.ClientData.JavaCast<ByteBuffer>()!;
        }
        else
        {
            buffer = _readBuffer!;
        }
        int read = buffer.Position();
        JniUsb.CopyFromDirect(buffer, destination[..read]);
        if (useQueue && !session.IsClosed)
            session.Requeue(response, buffer);
        if (read == 0) // connection lost, buffer too small, ...
            session.TestConnection(true);
        return read;
    }

    /// <summary>
    /// Size of each USB write transfer. 0 (default) means the write endpoint's max packet size.
    /// </summary>
    public int WriteBufferSize
    {
        get;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            field = value;
        }
    }

    /// <summary>Writes all of <paramref name="source"/>.</summary>
    /// <param name="source">Data to send.</param>
    /// <param name="timeoutMs">Total timeout in milliseconds, 0 waits indefinitely.</param>
    /// <exception cref="SerialTimeoutException">The timeout elapsed; <see cref="SerialTimeoutException.BytesTransferred"/> were sent.</exception>
    /// <exception cref="IOException">The connection failed or the port was closed.</exception>
    public void Write(ReadOnlySpan<byte> source, int timeoutMs = 0)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(timeoutMs);
        Session session = _session ?? throw ConnectionClosed();

        long startTime = Environment.TickCount64;
        int offset = 0;
        while (offset < source.Length)
        {
            int requestLength;
            int actualLength;
            lock (_writeLock)
            {
                ObjectDisposedException.ThrowIf(_disposed != 0, this);
                if (session.IsClosed)
                    throw ConnectionClosed();
                int chunk = WriteBufferSize > 0 ? WriteBufferSize : session.WriteEndpoint.MaxPacketSize;
                JavaByteArray array = JavaByteArray.Ensure(ref _writeArray, chunk);
                requestLength = Math.Min(source.Length - offset, chunk);
                array.CopyFrom(source.Slice(offset, requestLength));

                int requestTimeout = timeoutMs;
                if (timeoutMs != 0 && offset != 0)
                {
                    requestTimeout = (int)(startTime + timeoutMs - Environment.TickCount64);
                    if (requestTimeout == 0)
                        requestTimeout = -1;
                }
                actualLength = requestTimeout < 0
                    ? -2
                    : JniUsb.BulkTransfer(session.Connection, session.WriteEndpoint, array, requestLength, requestTimeout);
            }

            if (actualLength <= 0)
            {
                long elapsed = Environment.TickCount64 - startTime;
                string message = $"Error writing {requestLength} bytes at offset {offset} of total {source.Length} after {elapsed} ms, rc={actualLength}";
                if (timeoutMs == 0)
                    throw new IOException(message);
                // Could be buffer full because writing too fast, or stopped by flow control.
                session.TestConnection(elapsed < timeoutMs, message);
                throw new SerialTimeoutException(message, offset);
            }
            offset += actualLength;
        }
    }

    /// <summary>Sets baud rate and framing.</summary>
    /// <exception cref="ArgumentOutOfRangeException">An argument is out of range.</exception>
    /// <exception cref="IOException">The device rejected the request.</exception>
    public void SetParameters(int baudRate, int dataBits = 8, StopBits stopBits = StopBits.One, Parity parity = Parity.None)
    {
        byte[] lineCoding = new byte[CdcAcmProtocol.LineCodingSize];
        CdcAcmProtocol.WriteLineCoding(lineCoding, baudRate, dataBits, stopBits, parity);
        SendAcmControlMessage(CdcAcmProtocol.RequestSetLineCoding, 0, lineCoding);
    }

    /// <summary>Data Terminal Ready output. The getter returns the last value set.</summary>
    public bool Dtr
    {
        get
        {
            lock (_controlLinesLock)
                return _dtr;
        }
        set
        {
            lock (_controlLinesLock)
                SetDtrRts(value, _rts);
        }
    }

    /// <summary>Request To Send output. The getter returns the last value set.</summary>
    public bool Rts
    {
        get
        {
            lock (_controlLinesLock)
                return _rts;
        }
        set
        {
            lock (_controlLinesLock)
                SetDtrRts(_dtr, value);
        }
    }

    /// <summary>Carrier Detect input.</summary>
    public bool Cd => GetInputLines().HasFlag(ControlLines.Cd);

    /// <summary>Data Set Ready input.</summary>
    public bool Dsr => GetInputLines().HasFlag(ControlLines.Dsr);

    /// <summary>Ring Indicator input.</summary>
    public bool Ri => GetInputLines().HasFlag(ControlLines.Ri);

    /// <summary>
    /// Current state of all supported lines. Input lines come from the device's SERIAL_STATE
    /// notifications, which a background thread starts listening for on first access.
    /// </summary>
    public ControlLines GetControlLines()
    {
        ControlLines lines = GetInputLines();
        lock (_controlLinesLock)
        {
            if (_rts)
                lines |= ControlLines.Rts;
            if (_dtr)
                lines |= ControlLines.Dtr;
        }
        return lines;
    }

    /// <summary>Sets DTR and RTS in one request. Input lines in <paramref name="lines"/> are ignored.</summary>
    public void SetControlLines(ControlLines lines)
    {
        lock (_controlLinesLock)
            SetDtrRts(lines.HasFlag(ControlLines.Dtr), lines.HasFlag(ControlLines.Rts));
    }

    /// <summary>Starts or stops sending a BREAK condition.</summary>
    public void SetBreak(bool value) =>
        SendAcmControlMessage(CdcAcmProtocol.RequestSendBreak, value ? CdcAcmProtocol.BreakOn : CdcAcmProtocol.BreakOff, null);

    private void SetDtrRts(bool dtr, bool rts)
    {
        SendAcmControlMessage(CdcAcmProtocol.RequestSetControlLineState, CdcAcmProtocol.ControlLineState(dtr, rts), null);
        _dtr = dtr;
        _rts = rts;
    }

    private void SendAcmControlMessage(int request, int value, byte[]? buffer)
    {
        Session session = _session ?? throw ConnectionClosed();
        int length = session.Connection.ControlTransfer(
            (UsbAddressing)CdcAcmProtocol.RequestTypeClassInterface, request, value, session.ControlIndex,
            buffer, buffer?.Length ?? 0, ControlTimeoutMs);
        if (length < 0)
            throw new IOException($"controlTransfer 0x{request:X2} failed");
    }

    private ControlLines GetInputLines() =>
        CdcAcmProtocol.ToControlLines((_session ?? throw ConnectionClosed()).GetSerialState());

    private static IOException ConnectionClosed() => new("Connection closed");

    public override string ToString() =>
        $"<{nameof(CdcAcmSerialPort)} device_name={Device.DeviceName} device_id={Device.DeviceId} port_number={PortNumber}>";

    /// <summary>One open connection. Replaced as a whole on open and close, so readers see a consistent set.</summary>
    private sealed class Session(
        UsbDeviceConnection connection,
        UsbInterface controlInterface,
        UsbInterface dataInterface,
        UsbEndpoint controlEndpoint,
        UsbEndpoint readEndpoint,
        UsbEndpoint writeEndpoint,
        int controlIndex,
        UsbRequest readRequest)
    {
        private const int SerialStatePollMs = 500;
        private const int GetStatusTimeoutMs = 200;
        private const int ReapTimeoutMs = 1000;

        private readonly List<UsbRequest> _readQueue = [];
        private readonly Lock _serialStateLock = new();
        private Thread? _serialStateThread;
        private volatile int _serialState;
        private volatile Exception? _serialStateError;
        private volatile bool _closed;

        /// <summary>Read queue requests queued and not yet reaped by <c>requestWait</c>.</summary>
        private int _queuedCount;

        public UsbDeviceConnection Connection { get; } = connection;

        public UsbEndpoint ReadEndpoint { get; } = readEndpoint;

        public UsbEndpoint WriteEndpoint { get; } = writeEndpoint;

        public int ControlIndex { get; } = controlIndex;

        public UsbRequest ReadRequest { get; } = readRequest;

        public bool IsClosed => _closed;

        public IReadOnlyList<UsbRequest> ReadQueueRequests => _readQueue;

        public void FillReadQueue(int count, int bufferSize)
        {
            for (int i = _readQueue.Count; i < count; i++)
            {
                ByteBuffer buffer = ByteBuffer.AllocateDirect(bufferSize)!;
                var request = new UsbRequest();
                if (!request.Initialize(Connection, ReadEndpoint))
                    throw new IOException("Could not initialize USB read request");
                request.ClientData = buffer;
                _readQueue.Add(request);
                Requeue(request, buffer);
            }
        }

        public void Requeue(UsbRequest request, ByteBuffer buffer)
        {
            buffer.Clear();
            if (!request.Queue(buffer))
                throw new IOException("Queueing USB request failed");
            Interlocked.Increment(ref _queuedCount);
        }

        public void OnQueuedRequestReaped() => Interlocked.Decrement(ref _queuedCount);

        /// <summary>Uses a GET_STATUS request, supported by all devices, to check the connection is still valid.</summary>
        public void TestConnection(bool full, string message = "USB get_status request failed")
        {
            if (_closed)
                throw ConnectionClosed();
            if (!full)
                return;
            byte[] status = new byte[2];
            int length = Connection.ControlTransfer(
                (UsbAddressing)CdcAcmProtocol.RequestTypeStandardDeviceIn, CdcAcmProtocol.RequestGetStatus, 0, 0,
                status, status.Length, GetStatusTimeoutMs);
            if (length < 0)
                throw new IOException(message);
        }

        public int GetSerialState()
        {
            if (Volatile.Read(ref _serialStateThread) is null)
            {
                lock (_serialStateLock)
                {
                    if (_closed)
                        throw ConnectionClosed();
                    if (_serialStateThread is null)
                    {
                        var thread = new Thread(ReadSerialStateLoop) { IsBackground = true, Name = Tag + "_serialState" };
                        thread.Start();
                        Volatile.Write(ref _serialStateThread, thread);
                    }
                }
            }
            if (_serialStateError is { } error)
                throw new IOException("Reading control lines failed", error);
            return _serialState;
        }

        private void ReadSerialStateLoop()
        {
            try
            {
                int size = Math.Max(CdcAcmProtocol.SerialStateNotificationSize, controlEndpoint.MaxPacketSize);
                using var array = new JavaByteArray(size);
                Span<byte> packet = stackalloc byte[CdcAcmProtocol.SerialStateNotificationSize];
                while (!_closed)
                {
                    long endTime = Environment.TickCount64 + SerialStatePollMs;
                    int length = JniUsb.BulkTransfer(Connection, controlEndpoint, array, size, SerialStatePollMs);
                    if (length == -1)
                    {
                        TestConnection(Environment.TickCount64 < endTime);
                        continue;
                    }
                    if (length != packet.Length)
                        continue;
                    array.CopyTo(packet);
                    if (CdcAcmProtocol.TryParseSerialState(packet, ControlIndex, out int state))
                    {
                        _serialState = state;
                        if (Log.IsLoggable(Tag, LogPriority.Debug))
                            Log.Debug(Tag, "control line state " + Convert.ToHexString(packet));
                    }
                }
            }
            catch (Exception e) when (!_closed)
            {
                _serialStateError = e;
            }
            catch (Exception)
            {
                // Closing makes the pending transfer fail; nobody reads the state any more.
            }
        }

        /// <param name="readLock">Held by <see cref="Read"/>; taken to wait for a cancelled read to return.</param>
        public void Close(Lock readLock)
        {
            _closed = true;
            ReadRequest.Cancel();
            foreach (UsbRequest request in _readQueue)
                request.Cancel();

            Thread? serialStateThread;
            lock (_serialStateLock)
                serialStateThread = _serialStateThread;
            serialStateThread?.Join();

            if (_readQueue.Count > 0)
            {
                // A queued request holds a JNI global reference to itself, and so its buffer, until requestWait
                // reaps it; cancelling does not release it. A reader blocked in requestWait reaps one and returns.
                lock (readLock)
                {
                    // A reader may have re-queued a request before it saw the port close.
                    foreach (UsbRequest request in _readQueue)
                        request.Cancel();
                    while (Volatile.Read(ref _queuedCount) > 0)
                    {
                        try
                        {
                            Connection.RequestWait(ReapTimeoutMs);
                        }
                        catch (Java.Util.Concurrent.TimeoutException)
                        {
                            Log.Warn(Tag, $"{_queuedCount} cancelled read requests not completed");
                            break;
                        }
                        Interlocked.Decrement(ref _queuedCount);
                    }
                }
            }

            Connection.ReleaseInterface(controlInterface);
            if (dataInterface != controlInterface)
                Connection.ReleaseInterface(dataInterface);
            Connection.Close();
        }
    }
}
