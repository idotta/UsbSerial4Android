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

## Releasing

Publishing a GitHub release tagged `vX.Y.Z` builds, tests and packs that version and pushes it to NuGet
(`Publish to NuGet` workflow, using the `NUGET_API_KEY` repository secret).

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

### Device tests

`tests/UsbSerial4Android.DeviceTests` is an Android app that runs xUnit tests on a phone with a CDC ACM device
attached (USB OTG). CI only builds it. Install it and run it with `am instrument`; accept the USB permission
prompt on the phone:

```sh
dotnet build tests/UsbSerial4Android.DeviceTests -t:Install
adb shell am instrument -w \
  com.idotta.usbserial4android.devicetests/usbserial4android.devicetests.TestRunner
```

Options, each as `-e name value` before the component name:

| Option | Default | |
|---|---|---|
| `vid`, `pid` | first CDC ACM device | Device to test, hex (`0x2E8A`) |
| `port` | `0` | Port index on a composite device |
| `baud` | `115200` | Baud rate |
| `echo` | `false` | `true` runs the tests that need a device echoing back what it receives |
| `trait` | | Run only tests with this trait, e.g. `Requires=None` for those that need no USB device |
| `class`, `method` | | Run only this test class (full name) or method |

Output is printed at the end of the run, ending with `exit code 0` when all selected tests passed, and streamed to
logcat (`adb logcat -s UsbSerialTests`).

The tests that need no USB device run on Android emulators (API 26 and 35) in the **Emulator tests** workflow:
start it from the Actions tab. It also runs on pull requests that change `JniUsb.cs` or the device tests.
