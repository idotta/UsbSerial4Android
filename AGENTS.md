# AGENTS.md

CDC ACM USB serial for .NET for Android (`net10.0-android`, C# 14, min API 26): a port of the CDC ACM part of
[mik3y/usb-serial-for-android](https://github.com/mik3y/usb-serial-for-android). NuGet: `IDotta.Android.UsbSerial`.

## Layout

- `src/UsbSerial4Android`: the library. `CdcAcmProtocol.cs` and `SerialTypes.cs` must stay free of Android types,
  because the unit tests compile them on plain `net10.0`.
- `tests/UsbSerial4Android.Tests`: xUnit v3 unit tests (`net10.0`) for the protocol code; they link those two files.
- `tests/UsbSerial4Android.DeviceTests`: Android test app that hosts xUnit v3 in an `Instrumentation`, run with
  `am instrument` (README). Traits: `Requires=None` (JNI helpers, no device), `UsbDevice`, `EchoDevice`.
- `.github/workflows`: `ci.yml` (every push/PR), `emulator-tests.yml` (manual, and PRs touching `JniUsb.cs` or the
  device tests), `publish.yml` (GitHub release).

## Build loop

- The library and device tests need the Android workload, a JDK and the Android SDK (README). Without them only the
  unit tests build: `dotnet test --project tests/UsbSerial4Android.Tests`. CI is the authoritative build.
- Run `dotnet format` before committing; CI runs it with `--verify-no-changes`. Warnings are errors, analyzers run at
  `latest-recommended`, and code style is enforced in the build.
- To type-check library code without the workload: compile the sources on `net10.0` against the reference assemblies
  in `Microsoft.Android.Ref.36` (`Mono.Android.dll`, `Java.Interop.dll`) and suppress CA1416. Match .NET for
  Android's implicit usings exactly: `Android.App`, `Android.Widget` and `Bundle = Android.OS.Bundle`, nothing else.
  This catches most errors; CI still has the last word.

## Conventions

- Port behaviour from upstream master. Note deliberate differences in the PR and, if user-visible, the README.
- Transfers don't allocate in steady state: use `JavaByteArray`/`JniUsb` for bulk transfers and direct `ByteBuffer`s
  for request reads, never the generated `byte[]` bindings on hot paths.
- A port's open state lives in `CdcAcmSerialPort.Session`, swapped atomically. `Close` must stay safe from any thread
  and unblock a pending `Read`.
- A queued `UsbRequest` holds a JNI global reference until `requestWait` reaps it; cancelling doesn't release it.
  Reap everything queued before closing the connection.
- Behaviour that only shows on a device gets a test in the device tests, even though CI cannot run it.

## Releasing

- Publish a GitHub release tagged `vX.Y.Z`. `publish.yml` builds, tests and packs that version and pushes it with NuGet
  trusted publishing (nuget.org policy: owner `idotta`, repository `UsbSerial4Android`, workflow `publish.yml`).
- The package must not carry the device tests' `InternalsVisibleTo` (the assembly is unsigned). Packing turns it off;
  never pack with `--no-build` after a normal build. CI checks the packed assembly.
