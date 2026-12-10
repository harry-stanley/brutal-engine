using System;
using BrutalEngine.Graphics.Vulkan.Timing;
using Xunit;

namespace BrutalEngine.Graphics.Vulkan.Tests.Timing;

/// <summary>
/// The valid-bits mask (docs/design/graphics-vulkan.md section 11, "Reads, never waiting"), against literals: all ones
/// for 64 bits, where <c>(1UL &lt;&lt; 64) - 1</c> would be 0 because C# masks the shift count to 6 bits.
/// </summary>
public sealed class TimestampMaskTests
{
    [Theory]
    [InlineData(64, 0xFFFF_FFFF_FFFF_FFFFUL)]
    [InlineData(63, 0x7FFF_FFFF_FFFF_FFFFUL)]
    [InlineData(36, 0x0000_000F_FFFF_FFFFUL)]
    [InlineData(1, 0x0000_0000_0000_0001UL)]
    public void Mask_Cases(int validBits, ulong expected) => Assert.Equal(expected, TimestampMask.For(validBits));

    [Theory]
    [InlineData(0)]
    [InlineData(65)]
    [InlineData(-1)]
    [InlineData(int.MinValue)]
    public void Mask_OutOfRange_Throws(int validBits) =>
        Assert.Equal("validBits", Assert.Throws<ArgumentOutOfRangeException>(() => TimestampMask.For(validBits)).ParamName);
}
