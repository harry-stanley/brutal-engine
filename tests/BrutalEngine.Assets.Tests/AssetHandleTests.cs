using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using BrutalEngine.Core;
using Xunit;

namespace BrutalEngine.Assets.Tests;

public sealed class AssetHandleTests
{
    // Iterations for the allocation window: enough that one stray allocation per call can't hide in rounding.
    private const int AllocationIterations = 1_000;

    [Fact]
    public void Layout_EightBytesUnmanaged()
    {
        FieldInfo field = Assert.Single(typeof(AssetHandle<TextureAsset>)
            .GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic));

        Assert.Equal(typeof(Handle), field.FieldType);
        Assert.Equal(8, SizeOfUnmanaged<AssetHandle<TextureAsset>>());
        Assert.False(RuntimeHelpers.IsReferenceOrContainsReferences<AssetHandle<TextureAsset>>());
    }

    [Fact]
    public void AssetType_MustBeAReferenceType()
    {
        Type parameter = Assert.Single(typeof(AssetHandle<>).GetGenericArguments());

        Assert.Equal(
            GenericParameterAttributes.ReferenceTypeConstraint,
            parameter.GenericParameterAttributes & GenericParameterAttributes.SpecialConstraintMask);
    }

    [Fact]
    public void Default_IsNull_NonNull_IsNot()
    {
        Assert.True(default(AssetHandle<TextureAsset>).IsNull);
        Assert.True(new AssetHandle<TextureAsset>(Handle.Null).IsNull);
        Assert.Equal(Handle.Null, default(AssetHandle<TextureAsset>).Value);

        // Index 0 with generation 1 is the first handle an allocator issues: not null, although its index is 0.
        Handle[] nonNull = [new(0, 1), new(7, 1), new(0, 3), new(uint.MaxValue, uint.MaxValue), new(12, 0x8000_0000)];
        foreach (Handle value in nonNull)
        {
            AssetHandle<TextureAsset> handle = new(value);

            Assert.False(handle.IsNull, $"A handle over {value} must not be null.");
            Assert.Equal(value, handle.Value);
        }
    }

    [Theory]
    // Generation 0 stands for the null handle.
    [InlineData(5u, 9u, 5u, 9u, true)]
    [InlineData(5u, 9u, 6u, 9u, false)] // only the index differs
    [InlineData(5u, 9u, 5u, 10u, false)] // only the generation differs
    [InlineData(3u, 1u, 1u, 3u, false)] // the same two numbers, swapped
    [InlineData(0u, 1u, 0u, 0u, false)] // the first handle an allocator issues, and null
    [InlineData(0u, 0u, 0u, 0u, true)]
    [InlineData(uint.MaxValue, uint.MaxValue, uint.MaxValue, uint.MaxValue, true)]
    [InlineData(uint.MaxValue, 1u, uint.MaxValue, 0x8000_0001u, false)] // only the generation's top bit differs
    public void Equality_AgreesWithHandle(uint leftIndex, uint leftGeneration, uint rightIndex, uint rightGeneration, bool equal)
    {
        Handle leftValue = HandleOf(leftIndex, leftGeneration);
        Handle rightValue = HandleOf(rightIndex, rightGeneration);
        AssetHandle<TextureAsset> left = new(leftValue);
        AssetHandle<TextureAsset> right = new(rightValue);

        Assert.Equal(equal, leftValue == rightValue);
        Assert.Equal(equal, left.Equals(right));
        Assert.Equal(equal, right.Equals(left));
        Assert.Equal(equal, left.Equals((object)right));
        Assert.Equal(equal, left == right);
        Assert.Equal(!equal, left != right);
        Assert.Equal(leftValue.GetHashCode(), left.GetHashCode());
        Assert.Equal(rightValue.GetHashCode(), right.GetHashCode());
    }

    [Fact]
    public void Equals_OtherAssetTypeOrObject_False()
    {
        Handle value = new(3, 4);
        AssetHandle<TextureAsset> handle = new(value);

        Assert.True(handle.Equals((object)new AssetHandle<TextureAsset>(value)));
        Assert.False(handle.Equals((object)new AssetHandle<InputMapAsset>(value)));
        Assert.False(handle.Equals((object)value));
        Assert.False(handle.Equals(null));

        // Two null handles of different asset types aren't equal either.
        Assert.False(default(AssetHandle<TextureAsset>).Equals((object)default(AssetHandle<InputMapAsset>)));
    }

    [Fact]
    public void ToString_HandleAndNull()
    {
        Assert.Equal("Asset<TextureAsset>(3:1)", new AssetHandle<TextureAsset>(new Handle(3, 1)).ToString());
        Assert.Equal("Asset<TextureAsset>(0:7)", new AssetHandle<TextureAsset>(new Handle(0, 7)).ToString());
        Assert.Equal(
            "Asset<InputMapAsset>(4294967295:4294967295)",
            new AssetHandle<InputMapAsset>(new Handle(uint.MaxValue, uint.MaxValue)).ToString());
        Assert.Equal("Asset<TextureAsset>(null)", default(AssetHandle<TextureAsset>).ToString());
        Assert.Equal("Asset<InputMapAsset>(null)", default(AssetHandle<InputMapAsset>).ToString());
    }

    [Fact]
    public void ToString_GenericAssetType_WritesTheShortName()
    {
        Assert.Equal("Asset<List`1>(3:1)", new AssetHandle<List<int>>(new Handle(3, 1)).ToString());
        Assert.Equal("Asset<List`1>(null)", default(AssetHandle<List<int>>).ToString());
    }

    [Fact]
    public void Members_DoNotAllocate()
    {
        object boxed = new AssetHandle<TextureAsset>(new Handle(1, 2));

        // Warm up every measured call, so first-use runtime work stays out of the window.
        long checksum = Exercise(1, boxed);

        long before = GC.GetAllocatedBytesForCurrentThread();
        checksum += Exercise(AllocationIterations, boxed);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(0, allocated);
        Assert.NotEqual(0, checksum);
    }

    /// <summary>
    /// Calls every member except <c>ToString</c>, on a handle and on the null handle, folding each result into a
    /// checksum so none is dropped.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static long Exercise(int iterations, object boxed)
    {
        long checksum = 0;
        for (int i = 0; i < iterations; i++)
        {
            AssetHandle<TextureAsset> handle = new(new Handle((uint)i, (uint)i + 1));
            AssetHandle<TextureAsset> next = new(new Handle((uint)i + 1, (uint)i + 1));
            AssetHandle<TextureAsset> none = default;

            checksum += (long)handle.Value.RawValue;
            checksum += handle.IsNull ? 1 : 2;
            checksum += none.IsNull ? 1 : 2;
            checksum += handle.Equals(next) ? 1 : 2;
            checksum += handle.Equals(boxed) ? 1 : 2;
            checksum += handle.Equals(null) ? 1 : 2;
            checksum += handle == next ? 1 : 2;
            checksum += handle != next ? 1 : 2;
            checksum += handle.GetHashCode();
            checksum += none.GetHashCode();
        }

        return checksum;
    }

    private static Handle HandleOf(uint index, uint generation) => generation == 0 ? Handle.Null : new Handle(index, generation);

    // The constraint makes the compiler check that the closed handle type is unmanaged.
    private static int SizeOfUnmanaged<TValue>()
        where TValue : unmanaged => Unsafe.SizeOf<TValue>();

    // Asset types of the tests' own: only their names and their being classes matter.
    private sealed class TextureAsset;

    private sealed class InputMapAsset;
}
