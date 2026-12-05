using System;
using System.Linq;
using System.Runtime.CompilerServices;
using BrutalEngine.Graphics.Vulkan.Recording;
using Xunit;

namespace BrutalEngine.Graphics.Vulkan.Tests.Recording;

/// <summary>
/// The backend's texel-size table (<see cref="CopyRegionMapping.TexelSize"/>) is a copy of the front end's
/// (<c>TextureFormatInfo.TexelSize</c>); each is pinned by its own literal test, so this row compares the two directly,
/// so that one table can't change without the other. The front end's method is internal to Graphics and reached with
/// <see cref="UnsafeAccessorAttribute"/>, which binds when first called: a renamed method fails this test with
/// <see cref="MissingMethodException"/>, not the build.
/// </summary>
public sealed class TexelSizeTablesTests
{
    [Fact]
    public void TexelSize_MatchesFrontEnd_EveryConcreteFormat()
    {
        TextureFormat[] concrete = [.. Enum.GetValues<TextureFormat>().Where(f => f != TextureFormat.Undefined)];

        Assert.Equal(16, concrete.Length);
        Assert.Equal(concrete.Select(f => FrontEndTexelSize(null, f)), concrete.Select(CopyRegionMapping.TexelSize));
    }

    /// <summary><c>TextureFormatInfo.TexelSize(TextureFormat format)</c>.</summary>
    [UnsafeAccessor(UnsafeAccessorKind.StaticMethod, Name = "TexelSize")]
    private static extern int FrontEndTexelSize([UnsafeAccessorType("BrutalEngine.Graphics.TextureFormatInfo, BrutalEngine.Graphics")] object? type, TextureFormat format);
}
