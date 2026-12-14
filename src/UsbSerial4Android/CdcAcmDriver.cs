using Android.Hardware.Usb;

namespace UsbSerial4Android;

/// <summary>
/// A USB device driven as CDC ACM serial (USB Communications Device Class, Abstract Control Model).
/// Composite devices can expose several ports.
/// </summary>
/// <remarks>
/// Ported from <c>CdcAcmSerialDriver</c> in https://github.com/mik3y/usb-serial-for-android.
/// </remarks>
public sealed class CdcAcmDriver
{
    /// <summary>
    /// Creates a driver for <paramref name="device"/>. Devices that do not advertise CDC ACM interfaces
    /// (for example vendor-specific devices that speak ACM on a single interface) get one port that uses
    /// the single-interface fallback, so this can be used to force a device onto the CDC driver.
    /// </summary>
    public CdcAcmDriver(UsbDevice device)
    {
        ArgumentNullException.ThrowIfNull(device);
        Device = device;
        int count = device.AcmPortCount;
        Ports = count == 0
            ? [new CdcAcmSerialPort(this, CdcAcmSerialPort.SingleInterfacePortNumber)]
            : [.. Enumerable.Range(0, count).Select(i => new CdcAcmSerialPort(this, i))];
    }

    public UsbDevice Device { get; }

    public IReadOnlyList<CdcAcmSerialPort> Ports { get; }

    /// <summary>True if <paramref name="device"/> exposes at least one CDC ACM control + data interface pair.</summary>
    public static bool Probe(UsbDevice device)
    {
        ArgumentNullException.ThrowIfNull(device);
        return device.AcmPortCount > 0;
    }

    /// <summary>
    /// Returns a driver for every attached CDC ACM device. Needs no USB permission, as no device is opened.
    /// </summary>
    /// <param name="usbManager">The system USB manager.</param>
    /// <param name="include">
    /// Optional extra match, e.g. on vendor and product id, for devices that speak CDC ACM
    /// without advertising it in their interface descriptors.
    /// </param>
    public static IReadOnlyList<CdcAcmDriver> FindAll(UsbManager usbManager, Func<UsbDevice, bool>? include = null)
    {
        ArgumentNullException.ThrowIfNull(usbManager);
        if (usbManager.DeviceList is not { } devices)
            return [];
        return [.. devices.Values.Where(d => d.AcmPortCount > 0 || (include?.Invoke(d) ?? false)).Select(d => new CdcAcmDriver(d))];
    }

    public override string ToString() =>
        $"CdcAcmDriver {Device.DeviceName} ({Device.VendorId:X4}:{Device.ProductId:X4}), {Ports.Count} port(s)";
}

internal static class UsbDescriptorExtensions
{
    extension(UsbInterface usbInterface)
    {
        public bool IsAcmControl =>
            (int)usbInterface.InterfaceClass == CdcAcmProtocol.ClassComm
            && (int)usbInterface.InterfaceSubclass == CdcAcmProtocol.SubclassAcm;

        public bool IsCdcData => (int)usbInterface.InterfaceClass == CdcAcmProtocol.ClassCdcData;
    }

    extension(UsbDevice device)
    {
        /// <summary>Number of CDC ACM control + data interface pairs.</summary>
        public int AcmPortCount
        {
            get
            {
                int control = 0, data = 0;
                for (int i = 0; i < device.InterfaceCount; i++)
                {
                    UsbInterface usbInterface = device.GetInterface(i);
                    if (usbInterface.IsAcmControl)
                        control++;
                    if (usbInterface.IsCdcData)
                        data++;
                }
                return Math.Min(control, data);
            }
        }
    }
}
