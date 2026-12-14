using Android.Hardware.Usb;
using Java.Interop;
using Java.Nio;

namespace UsbSerial4Android;

/// <summary>
/// A Java <c>byte[]</c> held as a JNI global reference, reused across transfers.
/// </summary>
/// <remarks>
/// The generated <c>UsbDeviceConnection.BulkTransfer(UsbEndpoint, byte[], ...)</c> binding allocates a new
/// Java array and copies the whole managed array in and out on every call. Keeping one Java array per
/// direction and copying only the transferred bytes avoids that.
/// </remarks>
internal sealed class JavaByteArray : IDisposable
{
    private JniObjectReference _array;

    public JavaByteArray(int capacity)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);
        JniObjectReference local = JniEnvironment.Arrays.NewByteArray(capacity);
        _array = local.NewGlobalRef();
        JniObjectReference.Dispose(ref local);
        Capacity = capacity;
    }

    public int Capacity { get; }

    public JniObjectReference Reference => _array;

    public unsafe void CopyFrom(ReadOnlySpan<byte> source)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(source.Length, Capacity, nameof(source));
        fixed (byte* p = source)
            JniEnvironment.Arrays.SetByteArrayRegion(_array, 0, source.Length, (sbyte*)p);
    }

    public unsafe void CopyTo(Span<byte> destination)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(destination.Length, Capacity, nameof(destination));
        fixed (byte* p = destination)
            JniEnvironment.Arrays.GetByteArrayRegion(_array, 0, destination.Length, (sbyte*)p);
    }

    /// <summary>Returns <paramref name="array"/> if it holds at least <paramref name="capacity"/> bytes, else replaces it.</summary>
    public static JavaByteArray Ensure(ref JavaByteArray? array, int capacity)
    {
        if (array is null || array.Capacity < capacity)
        {
            array?.Dispose();
            array = new JavaByteArray(capacity);
        }
        return array;
    }

    public void Dispose() => JniObjectReference.Dispose(ref _array);
}

/// <summary>Allocation-free wrappers over <see cref="UsbDeviceConnection"/> and direct <see cref="ByteBuffer"/>s.</summary>
internal static class JniUsb
{
    private static readonly JniType s_connectionType = new("android/hardware/usb/UsbDeviceConnection");
    private static readonly JniMethodInfo s_bulkTransfer =
        s_connectionType.GetInstanceMethod("bulkTransfer", "(Landroid/hardware/usb/UsbEndpoint;[BII)I");

    /// <summary><c>UsbDeviceConnection.bulkTransfer(endpoint, array, length, timeout)</c> without marshalling copies.</summary>
    public static unsafe int BulkTransfer(UsbDeviceConnection connection, UsbEndpoint endpoint, JavaByteArray buffer, int length, int timeoutMs)
    {
        JniArgumentValue* args = stackalloc JniArgumentValue[4];
        args[0] = new JniArgumentValue(endpoint.PeerReference);
        args[1] = new JniArgumentValue(buffer.Reference);
        args[2] = new JniArgumentValue(length);
        args[3] = new JniArgumentValue(timeoutMs);
        int result = JniEnvironment.InstanceMethods.CallIntMethod(connection.PeerReference, s_bulkTransfer, args);
        GC.KeepAlive(connection);
        GC.KeepAlive(endpoint);
        GC.KeepAlive(buffer);
        return result;
    }

    /// <summary>Copies the first <paramref name="destination"/>.Length bytes of a direct buffer, ignoring its position.</summary>
    public static unsafe void CopyFromDirect(ByteBuffer buffer, Span<byte> destination)
    {
        IntPtr address = JniEnvironment.IO.GetDirectBufferAddress(buffer.PeerReference);
        if (address == IntPtr.Zero)
            throw new InvalidOperationException("Not a direct buffer");
        new ReadOnlySpan<byte>((void*)address, destination.Length).CopyTo(destination);
        GC.KeepAlive(buffer);
    }
}
