using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using Xunit;

namespace BrutalEngine.Assets.Tests;

/// <summary>The value (docs/design/assets.md section 1). <c>LoadByReferenceTests</c> has what a database does with it.</summary>
public sealed class AssetRefTests
{
    private const string First = "0f8fad5b-d9cb-469f-a165-70867728950e";

    // The other ids differ from the first in one digit of one half.
    [Theory]
    [InlineData(First, First, true)]
    [InlineData(First, "1f8fad5b-d9cb-469f-a165-70867728950e", false)]
    [InlineData(First, "0f8fad5b-d9cb-469f-a165-70867728950f", false)]
    [InlineData(First, null, false)]
    [InlineData(null, null, true)]
    public void Equality_FollowsTheId(string? leftId, string? rightId, bool equal)
    {
        AssetId id = Parse(leftId);
        AssetRef<TextureAsset> left = new(id);
        AssetRef<TextureAsset> right = new(Parse(rightId));

        Assert.Equal((id, leftId is null), (left.Id, left.IsNone));
        Assert.Equal(leftId is null, left == default);
        Assert.Equal(equal, left.Equals(right));
        Assert.Equal(equal, right.Equals(left));
        Assert.Equal(equal, left.Equals((object)right));
        Assert.Equal(equal, left == right);
        Assert.Equal(!equal, left != right);
        Assert.Equal(id.GetHashCode(), left.GetHashCode());

        // A reference of another asset type isn't equal, nor is the id itself.
        Assert.False(left.Equals((object)new AssetRef<InputMapAsset>(id)));
        Assert.False(left.Equals((object)id));
        Assert.False(left.Equals(null));
    }

    [Theory]
    [InlineData(First, "0f8fad5b-d9cb-469f-a165-70867728950e")]
    [InlineData("0F8FAD5B-D9CB-469F-A165-70867728950E", "0f8fad5b-d9cb-469f-a165-70867728950e")]
    [InlineData(null, "none")]
    public void ToString_Forms(string? id, string text)
    {
        Assert.Equal($"AssetRef<TextureAsset>({text})", new AssetRef<TextureAsset>(Parse(id)).ToString());
        Assert.Equal($"AssetRef<InputMapAsset>({text})", new AssetRef<InputMapAsset>(Parse(id)).ToString());
        Assert.Equal($"AssetRef<List`1>({text})", new AssetRef<List<int>>(Parse(id)).ToString());
    }

    [Fact]
    public void IsUnmanagedAndSixteenBytes()
    {
        FieldInfo field = Assert.Single(typeof(AssetRef<TextureAsset>)
            .GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic));

        Assert.Equal(typeof(AssetId), field.FieldType);
        Assert.Equal(16, SizeOfUnmanaged<AssetRef<TextureAsset>>());
        Assert.False(RuntimeHelpers.IsReferenceOrContainsReferences<AssetRef<TextureAsset>>());
        Assert.Equal(
            GenericParameterAttributes.ReferenceTypeConstraint,
            Assert.Single(typeof(AssetRef<>).GetGenericArguments()).GenericParameterAttributes & GenericParameterAttributes.SpecialConstraintMask);
    }

    // No warm-up: the first calls count too.
    [Fact]
    public void Members_DoNotAllocate()
    {
        AssetId id = Parse(First);
        object boxed = new AssetRef<TextureAsset>(id);
        int equal = 0;

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1_000; i++)
        {
            AssetRef<TextureAsset> reference = new(id);
            equal += reference == new AssetRef<TextureAsset>(reference.Id) ? 1 : 0;
            equal += reference != default ? 1 : 0;
            equal += reference.Equals(boxed) ? 1 : 0;
            equal += reference.IsNone || reference.GetHashCode() != id.GetHashCode() ? 0 : 1;
        }

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal((0, 4_000), (allocated, equal));
    }

    private static AssetId Parse(string? id) => id is null ? default : AssetId.Parse(id);

    // The constraint makes the compiler check that the closed type is unmanaged.
    private static int SizeOfUnmanaged<TValue>()
        where TValue : unmanaged => Unsafe.SizeOf<TValue>();

    // Asset types of the tests' own: only their names and their being classes matter.
    private sealed class TextureAsset;

    private sealed class InputMapAsset;
}
