# UsbSerial4Android

USB serial for .NET for Android, limited to **CDC ACM** devices (the generic USB serial class used by
Arduino-style boards, STM32/ESP32 native USB, most modems, etc.). It is a C# port of the CDC ACM part of
[usb-serial-for-android](https://github.com/mik3y/usb-serial-for-android), tracking upstream `master`
after release 3.12.0.

Vendor-specific chips (FTDI, CP210x, CH34x, PL2303) are not supported.

Targets `net10.0-android`, minimum Android 8.0 (API 26).

## Usage

```csharp
using UsbSerial4Android;

var usbManager = (UsbManager)context.GetSystemService(Context.UsbService)!;
CdcAcmDriver? driver = CdcAcmDriver.FindAll(usbManager).FirstOrDefault();
if (driver is null || !await usbManager.RequestPermissionAsync(context, driver.Device))
    return;

using CdcAcmSerialPort port = driver.Ports[0];
port.Open(usbManager.OpenDevice(driver.Device)!);
port.SetParameters(115200, 8, StopBits.One, Parity.None);
port.Dtr = true;

port.Write("hello\r\n"u8, timeoutMs: 1000);

Span<byte> buffer = stackalloc byte[port.ReadEndpoint!.MaxPacketSize];
int n = port.Read(buffer, timeoutMs: 1000);
```

Continuous reading on a background thread:

```csharp
var reader = new SerialInputManager(port,
    onData: data => Process(data),          // ReadOnlySpan<byte>, valid only during the call
    onError: e => Log.Warn("serial", e.Message));
reader.Start();
// ...
reader.Stop();
port.Close();                               // unblocks a pending read with timeout 0
```

Devices that speak CDC ACM without advertising it can be matched by id:

```csharp
CdcAcmDriver.FindAll(usbManager, d => d.VendorId == 0x1234 && d.ProductId == 0x0001);
```

## Notes

- `Read` with `timeoutMs: 0` (infinite) uses an async USB request and is the recommended mode; finite
  timeouts use `bulkTransfer`, which can lose data at high baud rates.
- `SetReadQueue` keeps extra read requests queued in the kernel for high-throughput streams.
- Transfers reuse JNI arrays and direct buffers, so steady-state reads and writes do not allocate.
- One thread may read while others write, change control lines or close the port.

## Building

Needs the .NET 10 SDK, the Android workload, a JDK (17+) and the Android SDK. `InstallAndroidDependencies`
downloads the JDK and Android SDK packages if they are missing:

```sh
dotnet workload install android
dotnet build src/UsbSerial4Android -t:InstallAndroidDependencies \
  -p:AndroidSdkDirectory="$HOME/Android/Sdk" -p:JavaSdkDirectory="$HOME/.jdk" -p:AcceptAndroidSDKLicenses=True
dotnet build -p:AndroidSdkDirectory="$HOME/Android/Sdk" -p:JavaSdkDirectory="$HOME/.jdk"
dotnet test
```

The protocol code (`CdcAcmProtocol`) has no Android dependencies and is unit-tested on plain `net10.0`.
