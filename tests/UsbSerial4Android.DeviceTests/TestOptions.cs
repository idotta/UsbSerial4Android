using System.Globalization;
using Android.Content;
using Xunit.Runner.Common;

namespace UsbSerial4Android.DeviceTests;

/// <summary>
/// Instrumentation arguments (<c>-e name value</c>):
/// <c>vid</c>/<c>pid</c> pick the device (hex, default: first CDC ACM device), <c>port</c> its port index (default 0),
/// <c>baud</c> the baud rate (default 115200), <c>echo true</c> enables tests that need a device echoing what it
/// receives. <c>trait</c> (<c>Requires=None</c>), <c>class</c> and <c>method</c> select tests.
/// </summary>
internal sealed record TestOptions(
    int? VendorId, int? ProductId, int PortIndex, int BaudRate, bool Echo, string? Trait, string? Class, string? Method)
{
    public static TestOptions Current { get; set; } = From(null);

    public static Context Context { get; set; } = null!;

    public static TestOptions From(Bundle? arguments) => new(
        Hex(arguments?.GetString("vid")),
        Hex(arguments?.GetString("pid")),
        int.Parse(arguments?.GetString("port") ?? "0", CultureInfo.InvariantCulture),
        int.Parse(arguments?.GetString("baud") ?? "115200", CultureInfo.InvariantCulture),
        bool.Parse(arguments?.GetString("echo") ?? "false"),
        arguments?.GetString("trait"),
        arguments?.GetString("class"),
        arguments?.GetString("method"));

    public void AddFilters(XunitFilters filters)
    {
        if (Trait?.Split('=', 2) is [var name, var value])
            filters.AddIncludedTraitFilter(name, value);
        if (Class is not null)
            filters.AddIncludedClassFilter(Class);
        if (Method is not null)
            filters.AddIncludedMethodFilter(Method);
    }

    private static int? Hex(string? value) =>
        value is null ? null : int.Parse(value.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? value[2..] : value, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
}
