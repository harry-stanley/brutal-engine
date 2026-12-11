using System.Numerics;
using System.Runtime.InteropServices;

namespace BrutalEngine.Graphics.Conformance.FrameGraph;

/// <summary>
/// sample.slang's uniform block, 32 bytes as the shader reads it: the fragment writes
/// <c>sample * Scale + Offset</c>, so the output colour shows which block a binding selected.
/// </summary>
/// <param name="Scale">The factor each sampled channel is multiplied by.</param>
/// <param name="Offset">What is added to each channel after the scale.</param>
[StructLayout(LayoutKind.Sequential)]
internal readonly record struct Tint(Vector4 Scale, Vector4 Offset)
{
    /// <summary>The block's size in bytes.</summary>
    public const int Size = 32;

    /// <summary>Gets the block that leaves the sample unchanged.</summary>
    public static Tint Identity => new(Vector4.One, Vector4.Zero);

    /// <summary>Returns the block's 32 bytes.</summary>
    public byte[] ToBytes()
    {
        byte[] bytes = new byte[Size];
        MemoryMarshal.Write(bytes, this);
        return bytes;
    }

    /// <summary>Returns the 8-bit unorm channels the fragment writes for a sampled colour of 8-bit channels.</summary>
    public int[] Apply(int[] sampled)
    {
        Vector4 color = (new Vector4(sampled[0], sampled[1], sampled[2], sampled[3]) / 255 * Scale) + Offset;
        Vector4 clamped = Vector4.Clamp(color, Vector4.Zero, Vector4.One) * 255;
        return [(int)System.Math.Round(clamped.X), (int)System.Math.Round(clamped.Y), (int)System.Math.Round(clamped.Z), (int)System.Math.Round(clamped.W)];
    }
}
