using System;
using System.Globalization;
using System.Linq;
using BrutalEngine.Rendering2D.Atlases;
using Xunit;

namespace BrutalEngine.Rendering2D.Tests.Atlases;

public sealed class AtlasValueTests
{
    [Fact]
    public void Enums_MatchTheNote()
    {
        // Written from docs/design/rendering2d.md section 5: enum SpriteRegionKind { Member = 0, Frame, Slice } and
        // enum SpriteTagDirection { Forward = 0, Reverse, PingPong, PingPongReverse }.
        AssertMembers<SpriteRegionKind>([("Member", 0), ("Frame", 1), ("Slice", 2)]);
        AssertMembers<SpriteTagDirection>([("Forward", 0), ("Reverse", 1), ("PingPong", 2), ("PingPongReverse", 3)]);
    }

    private static void AssertMembers<T>((string Name, int Value)[] expected)
        where T : struct, Enum
    {
        Assert.Equal(typeof(int), Enum.GetUnderlyingType(typeof(T)));
        Assert.Equal(expected, Enum.GetValues<T>().Select(v => (v.ToString(), Convert.ToInt32(v, CultureInfo.InvariantCulture))));
    }
}
