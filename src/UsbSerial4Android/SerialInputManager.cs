using Android.Util;

namespace UsbSerial4Android;

/// <summary>Receives data read by <see cref="SerialInputManager"/>. The span is only valid during the call.</summary>
public delegate void SerialDataHandler(ReadOnlySpan<byte> data);

/// <summary>State of a <see cref="SerialInputManager"/>.</summary>
public enum SerialInputState
{
    Stopped,
    Running,
    Stopping,
}

/// <summary>
/// Reads a <see cref="CdcAcmSerialPort"/> continuously on a dedicated thread.
/// </summary>
/// <remarks>
/// Read side of upstream <c>SerialInputOutputManager</c>. Writes need no helper thread here:
/// <see cref="CdcAcmSerialPort.Write"/> is safe to call from any thread while this one reads.
/// </remarks>
/// <param name="port">An open port.</param>
/// <param name="onData">Called on the reader thread for each read. Do not keep the span.</param>
/// <param name="onError">
/// Called on the reader thread when reading ends with an error, including when the port is closed
/// without calling <see cref="Stop"/> first.
/// </param>
public sealed class SerialInputManager(CdcAcmSerialPort port, SerialDataHandler onData, Action<Exception>? onError = null) : IDisposable
{
    private const string Tag = nameof(SerialInputManager);

    private readonly CdcAcmSerialPort _port = port ?? throw new ArgumentNullException(nameof(port));
    private readonly SerialDataHandler _onData = onData ?? throw new ArgumentNullException(nameof(onData));
    private int _state = (int)SerialInputState.Stopped;

    public SerialInputState State => (SerialInputState)Volatile.Read(ref _state);

    /// <summary>Android thread priority of the reader. Defaults to <c>UrgentAudio</c>, above the UI thread, to prevent data loss.</summary>
    public Android.OS.ThreadPriority ThreadPriority { get; init; } = Android.OS.ThreadPriority.UrgentAudio;

    /// <summary>Read timeout in milliseconds. Default 0 (infinite) avoids the data loss of <c>bulkTransfer</c>.</summary>
    public int ReadTimeout { get; init; }

    /// <summary>Read buffer size. 0 (default) uses the read endpoint's max packet size.</summary>
    public int ReadBufferSize { get; init; }

    /// <summary>
    /// Read queue depth passed to <see cref="CdcAcmSerialPort.SetReadQueue"/> on <see cref="Start"/>.
    /// 0 (default) leaves the port's read queue as it is. A queue cannot be disabled while the port is open:
    /// close it, call <c>SetReadQueue(0)</c>, then reopen.
    /// </summary>
    public int ReadQueueBufferCount { get; init; }

    /// <summary>Starts the reader thread.</summary>
    /// <exception cref="InvalidOperationException">Already started.</exception>
    /// <exception cref="IOException">The port is not open.</exception>
    public void Start()
    {
        int bufferSize = ReadBufferSize > 0
            ? ReadBufferSize
            : _port.ReadEndpoint?.MaxPacketSize ?? throw new IOException("Port not open");
        if (Interlocked.CompareExchange(ref _state, (int)SerialInputState.Running, (int)SerialInputState.Stopped) != (int)SerialInputState.Stopped)
            throw new InvalidOperationException("Already started");
        try
        {
            if (ReadQueueBufferCount > 0)
                _port.SetReadQueue(ReadQueueBufferCount, bufferSize);
            new Thread(() => Run(bufferSize)) { IsBackground = true, Name = Tag }.Start();
        }
        catch
        {
            Volatile.Write(ref _state, (int)SerialInputState.Stopped);
            throw;
        }
    }

    /// <summary>
    /// Asks the reader thread to stop after its current read. With <see cref="ReadTimeout"/> 0 that read
    /// only returns when data arrives, so close the port to stop right away.
    /// </summary>
    public void Stop()
    {
        if (Interlocked.CompareExchange(ref _state, (int)SerialInputState.Stopping, (int)SerialInputState.Running) == (int)SerialInputState.Running)
            Log.Info(Tag, "Stop requested");
    }

    /// <summary>Stops the reader. Does not close the port or wait for a blocked read; see <see cref="Stop"/>.</summary>
    public void Dispose() => Stop();

    private void Run(int bufferSize)
    {
        try
        {
            Android.OS.Process.SetThreadPriority(ThreadPriority);
            byte[] buffer = new byte[bufferSize];
            while (State == SerialInputState.Running)
            {
                int length = _port.Read(buffer, ReadTimeout);
                if (length > 0)
                    _onData(buffer.AsSpan(0, length));
            }
        }
        catch (Exception e) when (State == SerialInputState.Running)
        {
            if (_port.IsOpen)
                Log.Warn(Tag, "Run ending due to exception: " + e.Message);
            NotifyError(e);
        }
        catch (Exception)
        {
            // Stop was requested; closing the port is the expected way to end a blocked read.
        }
        finally
        {
            Volatile.Write(ref _state, (int)SerialInputState.Stopped);
        }
    }

    private void NotifyError(Exception e)
    {
        try
        {
            onError?.Invoke(e);
        }
        catch (Exception callbackError)
        {
            Log.Warn(Tag, "Exception in error callback: " + callbackError.Message);
        }
    }
}
