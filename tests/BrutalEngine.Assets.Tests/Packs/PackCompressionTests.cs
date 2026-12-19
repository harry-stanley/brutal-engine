using System;
using System.Linq;
using Xunit;
using ReaderCompression = BrutalEngine.Assets.Packs.PackCompression;

namespace BrutalEngine.Assets.Tests.Packs;

public sealed class PackCompressionTests
{
    [Fact]
    public void Values_MatchTheNote()
    {
        // Section 6's entry table: Compression 0 none, 1 Deflate, 2 Brotli, in one byte.
        Assert.Equal(typeof(byte), Enum.GetUnderlyingType(typeof(ReaderCompression)));
        Assert.Equal(
            [("None", 0), ("Deflate", 1), ("Brotli", 2)],
            Enum.GetValues<ReaderCompression>().Select(v => (v.ToString(), (int)v)));
    }
}
