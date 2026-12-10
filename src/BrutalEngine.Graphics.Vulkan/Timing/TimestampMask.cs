using System;

namespace BrutalEngine.Graphics.Vulkan.Timing;

/// <summary>
/// The mask that keeps a timestamp's valid bits (docs/design/graphics-vulkan.md section 11, "Reads, never waiting"): a
/// queue family writes <c>timestampValidBits</c> meaningful low bits and the rest of each 64-bit result is undefined.
/// </summary>
/// <remarks>
/// C# masks a <see langword="ulong"/> shift count to its low 6 bits, so <c>(1UL &lt;&lt; 64) - 1</c> is 0, not all ones:
/// 64 valid bits take <see cref="ulong.MaxValue"/> directly. Stateless and thread-safe; allocates nothing except the
/// exception.
/// </remarks>
internal static class TimestampMask
{
    /// <summary>Gets the mask for a number of valid bits.</summary>
    /// <param name="validBits">The queue family's <c>timestampValidBits</c>, from 1 to 64.</param>
    /// <returns><see cref="ulong.MaxValue"/> for 64, otherwise the low <paramref name="validBits"/> bits set.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="validBits"/> is outside 1 to 64.</exception>
    public static ulong For(int validBits)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(validBits, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(validBits, 64);
        return validBits == 64 ? ulong.MaxValue : (1UL << validBits) - 1;
    }
}
