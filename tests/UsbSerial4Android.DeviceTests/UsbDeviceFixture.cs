using Android.Content;
using Android.Hardware.Usb;

namespace UsbSerial4Android.DeviceTests;

/// <summary>The CDC ACM device under test, with USB permission granted. Fails if none is attached.</summary>
public sealed class UsbDeviceFixture : IAsyncLifetime
{
    private static readonly TimeSpan s_permissionTimeout = TimeSpan.FromSeconds(60);

    public UsbManager UsbManager { get; private set; } = null!;

    public UsbDevice Device { get; private set; } = null!;

    public async ValueTask InitializeAsync()
    {
        TestOptions options = TestOptions.Current;
        UsbManager = (UsbManager)TestOptions.Context.GetSystemService(Context.UsbService)!;
        Func<UsbDevice, bool> match = d =>
            (options.VendorId is not { } vid || d.VendorId == vid) && (options.ProductId is not { } pid || d.ProductId == pid);
        CdcAcmDriver driver = CdcAcmDriver.FindAll(UsbManager, match).FirstOrDefault(d => match(d.Device))
            ?? throw new InvalidOperationException("No CDC ACM device attached (or none matching -e vid/-e pid)");
        Device = driver.Device;

        using var timeout = new CancellationTokenSource(s_permissionTimeout);
        if (!await UsbManager.RequestPermissionAsync(TestOptions.Context, Device, timeout.Token))
            throw new InvalidOperationException($"USB permission denied for {Device.DeviceName}");
    }

    /// <summary>Opens a new port object on the device, so tests may dispose it.</summary>
    public CdcAcmSerialPort OpenPort()
    {
        CdcAcmSerialPort port = new CdcAcmDriver(Device).Ports[TestOptions.Current.PortIndex];
        port.Open(UsbManager.OpenDevice(Device) ?? throw new IOException($"Could not open {Device.DeviceName}"));
        port.SetParameters(TestOptions.Current.BaudRate);
        return port;
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

[CollectionDefinition(Name)]
public sealed class UsbDeviceGroup : ICollectionFixture<UsbDeviceFixture>
{
    public const string Name = "UsbDevice";
}
