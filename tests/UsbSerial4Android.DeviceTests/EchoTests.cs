namespace UsbSerial4Android.DeviceTests;

/// <summary>Tests that need a device echoing back what it receives. Skipped unless run with <c>-e echo true</c>.</summary>
[Collection(UsbDeviceGroup.Name)]
[Trait("Requires", "EchoDevice")]
public sealed class EchoTests(UsbDeviceFixture fixture)
{
    private static readonly TimeSpan s_echoTimeout = TimeSpan.FromSeconds(10);

    [Fact]
    public void Read_with_timeout_returns_zero_when_idle()
    {
        using CdcAcmSerialPort port = OpenEchoPort();
        byte[] buffer = new byte[port.ReadEndpoint!.MaxPacketSize];

        Assert.Equal(0, port.Read(buffer, timeoutMs: 200));
    }

    [Fact]
    public void Write_then_read_with_timeout_returns_the_same_bytes()
    {
        using CdcAcmSerialPort port = OpenEchoPort();
        byte[] sent = Pattern(1000);

        port.Write(sent, timeoutMs: 1000);

        byte[] received = new byte[sent.Length];
        int total = 0;
        long deadline = Environment.TickCount64 + (long)s_echoTimeout.TotalMilliseconds;
        while (total < sent.Length && Environment.TickCount64 < deadline)
            total += port.Read(received.AsSpan(total), timeoutMs: 200);
        Assert.Equal(sent, received.AsSpan(0, total).ToArray());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(4)]
    public async Task Large_write_is_echoed_to_the_input_manager(int readQueueBufferCount)
    {
        using CdcAcmSerialPort port = OpenEchoPort();
        byte[] sent = Pattern(64 * 1024);
        var received = new MemoryStream();
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var reader = new SerialInputManager(
            port,
            data =>
            {
                received.Write(data);
                if (received.Length >= sent.Length)
                    done.TrySetResult();
            },
            e => done.TrySetException(e))
        { ReadQueueBufferCount = readQueueBufferCount };
        reader.Start();

        port.Write(sent, timeoutMs: 10_000);
        await done.Task.WaitAsync(s_echoTimeout, TestContext.Current.CancellationToken);

        reader.Stop();
        port.Close();
        Assert.Equal(sent, received.ToArray());
    }

    private CdcAcmSerialPort OpenEchoPort()
    {
        Assert.SkipUnless(TestOptions.Current.Echo, "Needs an echo device: run with -e echo true");
        CdcAcmSerialPort port = fixture.OpenPort();
        port.Dtr = true;
        Drain(port);
        return port;
    }

    private static void Drain(CdcAcmSerialPort port)
    {
        byte[] buffer = new byte[port.ReadEndpoint!.MaxPacketSize];
        while (port.Read(buffer, timeoutMs: 100) > 0)
        {
        }
    }

    private static byte[] Pattern(int length)
    {
        byte[] data = new byte[length];
        for (int i = 0; i < data.Length; i++)
            data[i] = (byte)(i * 7 + (i >> 8));
        return data;
    }
}
