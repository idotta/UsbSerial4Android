using System.Runtime.CompilerServices;

namespace UsbSerial4Android.DeviceTests;

/// <summary>Tests that need a CDC ACM device, whatever it does with the data.</summary>
[Collection(UsbDeviceGroup.Name)]
[Trait("Requires", "UsbDevice")]
public sealed class PortTests(UsbDeviceFixture fixture)
{
    [Fact]
    public void Opens_and_closes_repeatedly()
    {
        for (int i = 0; i < 20; i++)
        {
            using CdcAcmSerialPort port = fixture.OpenPort();
            Assert.True(port.IsOpen);
            Assert.NotNull(port.ReadEndpoint);
            Assert.NotNull(port.WriteEndpoint);

            port.Close();
            port.Close();

            Assert.False(port.IsOpen);
        }
    }

    [Theory]
    [InlineData(9600, 8, StopBits.One, Parity.None)]
    [InlineData(115200, 7, StopBits.Two, Parity.Even)]
    public void Accepts_line_coding(int baudRate, int dataBits, StopBits stopBits, Parity parity)
    {
        using CdcAcmSerialPort port = fixture.OpenPort();

        port.SetParameters(baudRate, dataBits, stopBits, parity);
    }

    [Fact]
    public void Control_lines_report_dtr_and_rts_as_set()
    {
        using CdcAcmSerialPort port = fixture.OpenPort();

        port.SetControlLines(ControlLines.Dtr | ControlLines.Rts);
        Assert.Equal(ControlLines.Dtr | ControlLines.Rts, port.GetControlLines() & (ControlLines.Dtr | ControlLines.Rts));

        port.Dtr = false;
        Assert.False(port.Dtr);
        Assert.True(port.Rts);
        Assert.Equal(ControlLines.Rts, port.GetControlLines() & (ControlLines.Dtr | ControlLines.Rts));
    }

    [Fact]
    public Task Close_ends_a_blocked_read() => AssertReaderEndsOn(port => port.Close(), queueCount: 0);

    [Fact]
    public Task Close_ends_a_blocked_queued_read() => AssertReaderEndsOn(port => port.Close(), queueCount: 4);

    [Fact]
    public Task Dispose_ends_a_blocked_read() => AssertReaderEndsOn(port => port.Dispose(), queueCount: 0);

    [Fact]
    public Task Dispose_ends_a_blocked_queued_read() => AssertReaderEndsOn(port => port.Dispose(), queueCount: 4);

    [Fact]
    public void Close_releases_cancelled_read_queue_requests()
    {
        List<Java.Lang.Ref.WeakReference> requests = QueueReadsThenClose(8);

        for (int i = 0; i < 20 && requests.Any(IsAlive); i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            Java.Lang.Runtime.GetRuntime()!.Gc();
            Thread.Sleep(100);
        }

        Assert.Equal(0, requests.Count(IsAlive));
    }

    [Fact]
    public void Failed_read_queue_setup_closes_the_port()
    {
        using CdcAcmSerialPort port = fixture.OpenPort();

        // usbfs caps memory for in-flight transfers (usbfs_memory_mb, 16 MiB by default), so this fails part way.
        Exception? e = Record.Exception(() => port.SetReadQueue(64, 1024 * 1024));
        if (e is null)
            Assert.Skip("Queueing 64 MiB of reads succeeded; cannot make read queue setup fail on this device");

        Assert.IsType<IOException>(e);
        Assert.False(port.IsOpen);
    }

    private async Task AssertReaderEndsOn(Action<CdcAcmSerialPort> end, int queueCount)
    {
        CdcAcmSerialPort port = fixture.OpenPort();
        try
        {
            if (queueCount > 0)
                port.SetReadQueue(queueCount);
            byte[] buffer = new byte[Math.Max(port.ReadEndpoint!.MaxPacketSize, port.ReadQueueBufferSize)];
            var reading = new TaskCompletionSource();
            Task reader = Task.Factory.StartNew(
                () =>
                {
                    reading.SetResult();
                    while (true)
                        port.Read(buffer);
                },
                TestContext.Current.CancellationToken,
                TaskCreationOptions.LongRunning,
                TaskScheduler.Default);
            await reading.Task;
            await Task.Delay(300, TestContext.Current.CancellationToken);

            end(port);

            Exception e = await Assert.ThrowsAnyAsync<Exception>(() => reader.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
            Assert.True(e is IOException or ObjectDisposedException, e.ToString());
        }
        finally
        {
            port.Dispose();
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private List<Java.Lang.Ref.WeakReference> QueueReadsThenClose(int count)
    {
        using CdcAcmSerialPort port = fixture.OpenPort();
        port.SetReadQueue(count);
        List<Java.Lang.Ref.WeakReference> requests = [.. port.ReadQueueRequests.Select(r => new Java.Lang.Ref.WeakReference(r))];
        Assert.Equal(count, requests.Count);
        port.Close();
        return requests;
    }

    private static bool IsAlive(Java.Lang.Ref.WeakReference reference)
    {
        using Java.Lang.Object? target = reference.Get();
        return target is not null;
    }
}
