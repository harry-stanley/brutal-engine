using System;
using System.Numerics;
using System.Runtime.CompilerServices;
using BrutalEngine.Graphics;
using BrutalEngine.Rendering2D.Internal.Planning;
using Xunit;

namespace BrutalEngine.Rendering2D.Tests.Planning;

/// <summary>The slot rules, through the scratch for textures and materials alike, with synthetic handle values.</summary>
public sealed class SlotTableTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FirstSeenDense(bool materials)
    {
        using SpritePlanScratch scratch = new(new PlanningAllocator(), 1);

        // Value 0 is the null texture and the built-in material, a key like any other: here it's first in the frame.
        AssertSlots(scratch, materials, [0, 9, 0, 5, 9, 0x1_0005, 0, 5], [0, 1, 0, 2, 1, 3, 0, 2]);

        // And here it comes after another value.
        scratch.BeginFrame();
        AssertSlots(scratch, materials, [5, 0, 5, 0], [0, 1, 0, 1]);
    }

    [Fact]
    public void TexturesAndMaterials_HaveSeparateSlots()
    {
        using SpritePlanScratch scratch = new(new PlanningAllocator(), 1);

        AssertSlots(scratch, false, [7, 8], [0, 1]);
        AssertSlots(scratch, true, [8, 9, 7], [0, 1, 2]);
        AssertSlots(scratch, false, [9, 8], [2, 1]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SharedLastSlot(bool materials)
    {
        using SpritePlanScratch scratch = new(new PlanningAllocator(), 1);
        for (int i = 0; i < 65_535; i++)
        {
            Assert.Equal(i, Assign(scratch, materials, Value(materials, i)));
        }

        // The 65,536th value and every later one share the last slot, however often they come back.
        for (int i = 65_535; i < 65_540; i++)
        {
            Assert.Equal(65_535, Assign(scratch, materials, Value(materials, i)));
            Assert.Equal(65_535, Assign(scratch, materials, Value(materials, i)));
        }

        // The values that have their own slots keep them.
        for (int i = 0; i < 65_535; i++)
        {
            Assert.Equal(i, Assign(scratch, materials, Value(materials, i)));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Growth_WithinFrame(bool materials)
    {
        PlanningAllocator allocator = new();
        using SpritePlanScratch scratch = new(allocator, 1);

        // A table starts with room for 128 values: 1,000 grow it three times.
        AssertFrame(scratch, materials, 0, 1_000);

        Assert.Equal(5 + 3, allocator.TotalAllocations);
        Assert.Equal(5, allocator.LiveAllocations);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BeginFrame_LargeSmallLarge_SlotsStartAgain(bool materials)
    {
        using SpritePlanScratch scratch = new(new PlanningAllocator(), 1);

        // Each frame starts at another value, so every value the frames share gets another slot than before.
        AssertFrame(scratch, materials, 0, 1_000);
        scratch.BeginFrame();
        AssertFrame(scratch, materials, 700, 3);
        scratch.BeginFrame();
        AssertFrame(scratch, materials, 300, 1_000);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Growth_AllocatorFails_KeepsSlots(bool materials)
    {
        PlanningAllocator allocator = new();
        using SpritePlanScratch scratch = new(allocator, 1);
        AssertFrame(scratch, materials, 0, 128);
        allocator.FailAfter = 0;

        Assert.Throws<InsufficientMemoryException>(() => Assign(scratch, materials, Value(materials, 128)));

        // Every slot is still there, and the value that failed gets the next one.
        AssertFrame(scratch, materials, 0, 129);
    }

    [Fact]
    public void Capacity_DoublesPastHalfFull_UpToTheMaximum()
    {
        PlanningAllocator allocator = new();
        SlotMap map = SlotTable.Create(allocator, 4);
        try
        {
            for (int count = 1; count <= 70_000; count++)
            {
                _ = SlotTable.Assign(ref map, allocator, (ulong)count);

                // The smallest power of two that the stored values fill to at most half; values past 65,535 aren't stored.
                int stored = Math.Min(count, 65_535);
                Assert.Equal(stored, map.Count);
                Assert.Equal(Math.Max(4, (int)BitOperations.RoundUpToPowerOf2((uint)stored * 2)), map.Capacity);
            }

            Assert.Equal(131_072, map.Capacity);
            Assert.Equal(SlotTable.MaxCapacity, map.Capacity);
            Assert.Equal(1, allocator.LiveAllocations);
        }
        finally
        {
            SlotTable.Free(ref map, allocator);
        }

        // Freed and reset: a second Free finds nothing.
        SlotTable.Free(ref map, allocator);
        allocator.ThrowIfLeaks();
    }

    // Assigns `count` distinct values from `first` on, expects slots 0 to count - 1, then asks for each again.
    private static void AssertFrame(SpritePlanScratch scratch, bool materials, int first, int count)
    {
        for (int round = 0; round < 2; round++)
        {
            for (int i = 0; i < count; i++)
            {
                Assert.Equal(i, Assign(scratch, materials, Value(materials, first + i)));
            }
        }
    }

    private static void AssertSlots(SpritePlanScratch scratch, bool materials, ulong[] values, int[] slots)
    {
        int[] actual = Array.ConvertAll(values, value => Assign(scratch, materials, value));
        Assert.Equal(slots, actual);
    }

    // Distinct per i. Textures repeat 50 indices, so only the generation, bits 63-32, tells many of them apart.
    private static ulong Value(bool materials, int i) => materials ? (uint)i : ((ulong)(i + 1) << 32) | (uint)(i % 50);

    private static int Assign(SpritePlanScratch scratch, bool materials, ulong value) => materials
        ? scratch.AssignMaterialSlot(Unsafe.BitCast<uint, MaterialHandle>((uint)value))
        : scratch.AssignTextureSlot(Unsafe.BitCast<ulong, TextureViewHandle>(value));
}
