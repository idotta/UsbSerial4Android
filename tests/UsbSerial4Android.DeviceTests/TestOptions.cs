using System.Globalization;
using Android.Content;

namespace UsbSerial4Android.DeviceTests;

/// <summary>
/// Instrumentation arguments (<c>-e name value</c>):
/// <c>vid</c>/<c>pid</c> pick the device (hex, default: first CDC ACM device), <c>port</c> its port index (default 0),
/// <c>baud</c> the baud rate (default 115200), <c>echo true</c> enables tests that need a device echoing what it
/// receives, and <c>xunit</c> passes runner arguments such as <c>"-trait Requires=None"</c>.
/// </summary>
internal sealed record TestOptions(int? VendorId, int? ProductId, int PortIndex, int BaudRate, bool Echo, string[] XunitArguments)
{
    public static TestOptions Current { get; set; } = From(null);

    public static Context Context { get; set; } = null!;

    public static TestOptions From(Bundle? arguments) => new(
        Hex(arguments?.GetString("vid")),
        Hex(arguments?.GetString("pid")),
        int.Parse(arguments?.GetString("port") ?? "0", CultureInfo.InvariantCulture),
        int.Parse(arguments?.GetString("baud") ?? "115200", CultureInfo.InvariantCulture),
        bool.Parse(arguments?.GetString("echo") ?? "false"),
        arguments?.GetString("xunit")?.Split(' ', StringSplitOptions.RemoveEmptyEntries) ?? []);

    private static int? Hex(string? value) =>
        value is null ? null : int.Parse(value.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? value[2..] : value, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
}
