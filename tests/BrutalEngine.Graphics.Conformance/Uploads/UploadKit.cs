using BrutalEngine.Core;
using Xunit;

namespace BrutalEngine.Graphics.Conformance.Uploads;

/// <summary>Buffers, byte patterns and readback shared by the Uploads and Passes categories.</summary>
internal static class UploadKit
{
    /// <summary>Creates a GPU buffer; creation must succeed.</summary>
    public static BufferHandle CreateBuffer(GraphicsDevice device, long size, BufferUsage usage, string name)
    {
        Result<BufferHandle> created = device.CreateBuffer(new BufferDescription { Size = size, Usage = usage, DebugName = name });
        Assert.True(created.IsSuccess, created.ToString());
        return created.Value;
    }

    /// <summary>Creates a <see cref="MemoryIntent.Readback"/> buffer that copies and writes can target.</summary>
    public static BufferHandle CreateReadback(GraphicsDevice device, long size)
    {
        Result<BufferHandle> created = device.CreateBuffer(new BufferDescription
        {
            Size = size,
            Usage = BufferUsage.CopyDestination,
            Memory = MemoryIntent.Readback,
            DebugName = "readback",
        });
        Assert.True(created.IsSuccess, created.ToString());
        return created.Value;
    }

    /// <summary>Returns <paramref name="length"/> bytes that differ for every <paramref name="seed"/> and position.</summary>
    public static byte[] Pattern(int length, int seed)
    {
        byte[] bytes = new byte[length];
        for (int i = 0; i < length; i++)
        {
            bytes[i] = (byte)((i * 31) + (seed * 17) + (i >> 8) + 1);
        }

        return bytes;
    }

    /// <summary>Asserts a call succeeded, naming its error otherwise.</summary>
    public static void Succeeded(Result result) => Assert.True(result.IsSuccess, result.ToString());

    /// <summary>Waits for the GPU, then reads a readback buffer's first <paramref name="length"/> bytes.</summary>
    public static byte[] Read(GraphicsDevice device, BufferHandle readback, int length)
    {
        Succeeded(device.WaitIdle());
        byte[] read = new byte[length];
        Assert.True(device.TryReadBuffer(readback, 0, read), "TryReadBuffer returned false after WaitIdle.");
        return read;
    }
}
