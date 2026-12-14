using System.Reflection;
using System.Text;
using Android.Runtime;
using Android.Util;
using Xunit.Runner.Common;
using Xunit.Runner.InProc.SystemConsole;
using Xunit.Sdk;

[assembly: Xunit.v3.Parallelization(Mode = ParallelMode.None)]

namespace UsbSerial4Android.DeviceTests;

/// <summary>
/// Runs the xUnit tests in this app: <c>adb shell am instrument -w [-e name value ...] PACKAGE/usbserial4android.devicetests.TestRunner</c>.
/// Output goes to logcat (tag <c>UsbSerialTests</c>) and to the instrumentation result, which ends with
/// <c>exit code 0</c> when every selected test passed.
/// </summary>
/// <remarks>
/// Uses xUnit's in-process engine directly: its <c>ConsoleRunner</c> needs <c>Console.CancelKeyPress</c>, which Android
/// does not support.
/// </remarks>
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
        using var output = new LogcatWriter();
        int exitCode;
        try
        {
            exitCode = RunTestsAsync(output).GetAwaiter().GetResult() ? 0 : 1;
        }
        catch (Exception e)
        {
            output.WriteLine(e.ToString());
            exitCode = 2;
        }
        output.WriteLine($"exit code {exitCode}");

        using var results = new Bundle();
        results.PutString(ReportKeyStreamresult, output.ToString());
        Finish(exitCode == 0 ? Result.Ok : Result.Canceled, results);
    }

    private static async Task<bool> RunTestsAsync(TextWriter output)
    {
        Assembly assembly = typeof(TestRunner).Assembly;
        var projectAssembly = new XunitProjectAssembly(new XunitProject(), assembly.GetName().Name + ".dll", new AssemblyMetadata(3, null))
        {
            Assembly = assembly,
        };
        TestOptions.Current.AddFilters(projectAssembly.Configuration.Filters);

        await using IRunnerReporterMessageHandler reporter = await new DefaultRunnerReporter().CreateMessageHandler(new WriterLogger(output), null);
        var results = new ResultSink(reporter);
        using var cancellation = new CancellationTokenSource();
        await ConsoleRunnerInProcess.Run(results, null, projectAssembly, cancellation);
        return results.Succeeded;
    }

    /// <summary>Forwards to the reporter and records whether the run passed.</summary>
    private sealed class ResultSink(IMessageSink reporter) : IMessageSink
    {
        private int _errors;
        private ITestAssemblyFinished? _finished;

        /// <summary>The assembly finished with tests run, and no failures or errors.</summary>
        public bool Succeeded => _finished is { TestsTotal: > 0, TestsFailed: 0 } && Volatile.Read(ref _errors) == 0;

        public bool OnMessage(IMessageSinkMessage message)
        {
            if (message is IErrorMessage)
                Interlocked.Increment(ref _errors);
            else if (message is ITestAssemblyFinished finished)
                _finished = finished;
            return reporter.OnMessage(message);
        }
    }

    private sealed class WriterLogger(TextWriter writer) : IRunnerLogger
    {
        public object LockObject { get; } = new();

        public void LogMessage(StackFrameInfo stackFrame, string message) => writer.WriteLine(message);

        public void LogImportantMessage(StackFrameInfo stackFrame, string message) => writer.WriteLine(message);

        public void LogWarning(StackFrameInfo stackFrame, string message) => writer.WriteLine("warning: " + message);

        public void LogError(StackFrameInfo stackFrame, string message) => writer.WriteLine("error: " + message);

        public void LogRaw(string message) => writer.WriteLine(message);

        public void WaitForAcknowledgment()
        {
        }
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
