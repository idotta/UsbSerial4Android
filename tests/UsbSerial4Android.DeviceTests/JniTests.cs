using System.Runtime.CompilerServices;
using Java.Nio;

namespace UsbSerial4Android.DeviceTests;

/// <summary>JNI helpers; need Android but no USB device.</summary>
[Trait("Requires", "None")]
public sealed class JniTests
{
    [Fact]
    public void JavaByteArray_round_trips_bytes()
    {
        using var array = new JavaByteArray(16);
        byte[] source = [1, 2, 3, 250, 255];
        byte[] destination = new byte[source.Length];

        array.CopyFrom(source);
        array.CopyTo(destination);

        Assert.Equal(source, destination);
    }

    [Fact]
    public void JavaByteArray_rejects_spans_larger_than_capacity()
    {
        using var array = new JavaByteArray(4);

        Assert.Throws<ArgumentOutOfRangeException>(() => array.CopyFrom(new byte[5]));
        Assert.Throws<ArgumentOutOfRangeException>(() => array.CopyTo(new byte[5]));
    }

    [Fact]
    public void JavaByteArray_Ensure_reuses_until_capacity_is_exceeded()
    {
        JavaByteArray? array = null;
        try
        {
            JavaByteArray first = JavaByteArray.Ensure(ref array, 10);
            JavaByteArray smaller = JavaByteArray.Ensure(ref array, 5);
            JavaByteArray larger = JavaByteArray.Ensure(ref array, 20);

            Assert.Same(first, smaller);
            Assert.NotSame(first, larger);
            Assert.Same(larger, array);
            Assert.Equal(20, larger.Capacity);
        }
        finally
        {
            array?.Dispose();
        }
    }

    [Fact]
    public void CopyFromDirect_copies_from_buffer_start_regardless_of_position()
    {
        using ByteBuffer buffer = ByteBuffer.AllocateDirect(8)!;
        buffer.Put([10, 20, 30, 40, 50]);
        byte[] destination = new byte[3];

        JniUsb.CopyFromDirect(buffer, destination);

        Assert.Equal([10, 20, 30], destination);
    }

    [Fact]
    public void CopyFromDirect_rejects_heap_buffers()
    {
        using ByteBuffer buffer = ByteBuffer.Allocate(8)!;

        Assert.Throws<InvalidOperationException>(() => JniUsb.CopyFromDirect(buffer, new byte[1]));
    }

    [Fact]
    public void BulkTransfer_method_is_found() =>
        RuntimeHelpers.RunClassConstructor(typeof(JniUsb).TypeHandle);
}
