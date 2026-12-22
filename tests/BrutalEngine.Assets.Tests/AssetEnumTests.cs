using System;
using System.Globalization;
using Xunit;

namespace BrutalEngine.Assets.Tests;

/// <summary>The members and values of the asset enums, written from docs/design/assets.md sections 2 to 4.</summary>
public sealed class AssetEnumTests
{
    [Fact]
    public void AssetState_Values()
    {
        AssertMembers<AssetState>(("Loading", 1), ("Loaded", 2), ("Failed", 3));

        // The members start at 1, so the default value is none of them.
        Assert.False(Enum.IsDefined(default(AssetState)));
    }

    [Fact]
    public void Priority_MatchesTable()
    {
        // The runtime lists a negative value after the others.
        AssertMembers<AssetPriority>(("Normal", 0), ("High", 1), ("Low", -1));
    }

    [Fact]
    public void AssetLoadThread_Values()
    {
        AssertMembers<AssetLoadThread>(("Worker", 0), ("OwnerThread", 1));
    }

    [Fact]
    public void AssetContentMode_Values()
    {
        AssertMembers<AssetContentMode>(("Bytes", 0), ("Stream", 1));
    }

    [Fact]
    public void AssetReleaseReason_Values()
    {
        AssertMembers<AssetReleaseReason>(("Unloaded", 0), ("Replaced", 1), ("DeviceLost", 2), ("DatabaseDisposed", 3));
    }

    /// <summary>Asserts an enum's whole member list, in value order, names that share a value included.</summary>
    private static void AssertMembers<T>(params (string Name, int Value)[] expected)
        where T : struct, Enum
    {
        Assert.Equal(typeof(int), Enum.GetUnderlyingType(typeof(T)));
        string[] names = Enum.GetNames<T>();
        var actual = new (string, int)[names.Length];
        for (int i = 0; i < names.Length; i++)
        {
            actual[i] = (names[i], Convert.ToInt32(Enum.Parse<T>(names[i]), CultureInfo.InvariantCulture));
        }

        Assert.Equal(expected, actual);
    }
}
