using System.Text;
using Android.Runtime;
using Android.Util;
using Xunit.Runner.InProc.SystemConsole;

[assembly: Xunit.v3.Parallelization(Mode = Xunit.Sdk.ParallelMode.None)]

namespace UsbSerial4Android.DeviceTests;

/// <summary>
/// Runs the xUnit tests in this app: <c>adb shell am instrument -w [-e name value ...] PACKAGE/usbserial4android.devicetests.TestRunner</c>.
/// Output goes to logcat (tag <c>UsbSerialTests</c>) and to the instrumentation result.
/// </summary>
[Instrumentation(Name = "usbserial4android.devicetests.TestRunner", TargetPackage = "com.idotta.usbserial4android.devicetests")]
public sealed class TestRunner(IntPtr handle, JniHandleOwnership transfer) : Instrumentation(handle, transfer)
{
    public override void OnCreate(Bundle? arguments)
    {
        base.OnCreate(arguments);
        TestOptions.Current = TestOptions.From(arguments);
        Start();
    }

    public override void OnStart()
    {
        base.OnStart();
        TestOptions.Context = TargetContext!;
        ProvideTestAssemblyFile();
        using var output = new LogcatWriter();
        int exitCode;
        try
        {
            using var runner = new ConsoleRunner(["-noColor", "-noLogo", .. TestOptions.Current.XunitArguments], typeof(TestRunner).Assembly);
            exitCode = runner.EntryPoint(TextReader.Null, output).GetAwaiter().GetResult();
        }
        catch (Exception e)
        {
            output.WriteLine(e.ToString());
            exitCode = -1;
        }
        output.WriteLine($"exit code {exitCode}");

        using var results = new Bundle();
        results.PutString(ReportKeyStreamresult, output.ToString());
        Finish(exitCode == 0 ? Result.Ok : Result.Canceled, results);
    }

    /// <summary>
    /// xUnit requires the test assembly to exist as a file. On Android it lives in the APK and its
    /// <see cref="System.Reflection.Assembly.Location"/> is a bare file name, resolved against the current directory,
    /// so an empty file stands in for it there. xUnit finds the tests by reflection on the loaded assembly.
    /// </summary>
    private void ProvideTestAssemblyFile()
    {
#pragma warning disable IL3000 // xUnit reads this same value, so it is the name it looks for
        string location = typeof(TestRunner).Assembly.Location;
#pragma warning restore IL3000
        Directory.SetCurrentDirectory(TargetContext!.CacheDir!.AbsolutePath);
        if (!File.Exists(location))
            File.WriteAllBytes(location, []);
    }

    /// <summary>Logs each line to logcat and keeps the whole text.</summary>
    private sealed class LogcatWriter : TextWriter
    {
        private const string Tag = "UsbSerialTests";
        private readonly StringBuilder _all = new();
        private readonly StringBuilder _line = new();

        public override Encoding Encoding => Encoding.UTF8;

        public override void Write(char value)
        {
            lock (_all)
            {
                _all.Append(value);
                if (value == '\n')
                {
                    Log.Info(Tag, _line.ToString());
                    _line.Clear();
                }
                else if (value != '\r')
                {
                    _line.Append(value);
                }
            }
        }

        public override string ToString()
        {
            lock (_all)
                return _all.ToString();
        }
    }
}
