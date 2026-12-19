using System;
using System.Runtime.CompilerServices;
using BrutalEngine.Core.Memory;
using Xunit;

namespace BrutalEngine.Rendering2D.Tests;

public sealed class FramePacket2DOptionsTests
{
    // Name lengths the theories use: -1 stands for a null name.
    private const int NullName = -1;

    [Fact]
    public void Defaults()
    {
        FramePacket2DOptions options = new();

        Assert.Null(options.Allocator);
        Assert.Equal(1024, options.InitialCapacity);
        Assert.Equal(1_048_576, options.MaxCapacity);
        Assert.Equal("Packet", options.Name);
        options.Validate();
    }

    [Fact]
    public void Allocator_IsKeptAsGiven()
    {
        HeapAllocator allocator = new();
        FramePacket2DOptions options = new() { Allocator = allocator };

        Assert.Same(allocator, options.Allocator);
        options.Validate();
    }

    [Theory]
    // MaxCapacity: below 1 and above 16,777,216. InitialCapacity is 1 so only MaxCapacity is broken.
    [InlineData("MaxCapacity", 1, 0, 6)]
    [InlineData("MaxCapacity", 1, -1, 6)]
    [InlineData("MaxCapacity", 1, int.MinValue, 6)]
    [InlineData("MaxCapacity", 1, 16_777_217, 6)]
    [InlineData("MaxCapacity", 1, int.MaxValue, 6)]
    // InitialCapacity: below 1 and above MaxCapacity, at the default MaxCapacity and at others.
    [InlineData("InitialCapacity", 0, 1_048_576, 6)]
    [InlineData("InitialCapacity", -1, 1_048_576, 6)]
    [InlineData("InitialCapacity", int.MinValue, 1_048_576, 6)]
    [InlineData("InitialCapacity", 1_048_577, 1_048_576, 6)]
    [InlineData("InitialCapacity", 2, 1, 6)]
    [InlineData("InitialCapacity", 17, 16, 6)]
    [InlineData("InitialCapacity", 16_777_217, 16_777_216, 6)]
    [InlineData("InitialCapacity", int.MaxValue, 16_777_216, 6)]
    // Name: null, empty and 65 characters.
    [InlineData("Name", 1024, 1_048_576, NullName)]
    [InlineData("Name", 1024, 1_048_576, 0)]
    [InlineData("Name", 1024, 1_048_576, 65)]
    [InlineData("Name", 1024, 1_048_576, 1_000)]
    // Several broken at once: the documented order names the first. MaxCapacity 0 with the default InitialCapacity
    // (1,024) breaks both capacities; a broken capacity with a broken name names the capacity.
    [InlineData("MaxCapacity", 1024, 0, 6)]
    [InlineData("MaxCapacity", 1024, 16_777_217, NullName)]
    [InlineData("InitialCapacity", 0, 1_048_576, NullName)]
    [InlineData("InitialCapacity", 0, 1_048_576, 65)]
    public void Validate_Rejects(string option, int initialCapacity, int maxCapacity, int nameLength)
    {
        FramePacket2DOptions options = Create(initialCapacity, maxCapacity, nameLength);

        ArgumentException exception = Assert.ThrowsAny<ArgumentException>(options.Validate);

        Assert.Equal("options", exception.ParamName);
        Assert.Contains("FramePacket2DOptions." + option + " must ", exception.Message, StringComparison.Ordinal);
        if (option == "Name")
        {
            Assert.IsType<ArgumentException>(exception, exactMatch: true);
            Assert.Contains("from 1 to 64 characters", exception.Message, StringComparison.Ordinal);
        }
        else
        {
            ArgumentOutOfRangeException outOfRange = Assert.IsType<ArgumentOutOfRangeException>(exception, exactMatch: true);
            Assert.Equal(option == "MaxCapacity" ? maxCapacity : initialCapacity, outOfRange.ActualValue);
        }
    }

    [Fact]
    public void Validate_InitialCapacityAboveMax_MessageStatesTheMax()
    {
        FramePacket2DOptions options = new() { InitialCapacity = 17, MaxCapacity = 16 };

        ArgumentOutOfRangeException exception = Assert.Throws<ArgumentOutOfRangeException>(options.Validate);

        Assert.Contains("from 1 to MaxCapacity (16)", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    // InitialCapacity 1 and MaxCapacity, at the default MaxCapacity, the smallest and the largest.
    [InlineData(1, 1_048_576, 6)]
    [InlineData(1_048_576, 1_048_576, 6)]
    [InlineData(1, 1, 6)]
    [InlineData(1, 16_777_216, 6)]
    [InlineData(16_777_216, 16_777_216, 6)]
    [InlineData(16, 16, 6)]
    // Name lengths 1 and 64.
    [InlineData(1024, 1_048_576, 1)]
    [InlineData(1024, 1_048_576, 64)]
    public void Validate_Edges_Accepted(int initialCapacity, int maxCapacity, int nameLength)
    {
        FramePacket2DOptions options = Create(initialCapacity, maxCapacity, nameLength);

        options.Validate();

        Assert.Equal(initialCapacity, options.InitialCapacity);
        Assert.Equal(maxCapacity, options.MaxCapacity);
        Assert.Equal(nameLength, options.Name.Length);
    }

    [Fact]
    public void Validate_Valid_DoesNotAllocate()
    {
        FramePacket2DOptions options = new() { InitialCapacity = 1, MaxCapacity = 16_777_216, Name = new string('n', 64) };

        // Warm-up: the measured call once, so first-use runtime work stays outside the window.
        Exercise(options, 1);
        GC.Collect();
        long before = GC.GetAllocatedBytesForCurrentThread();

        Exercise(options, 1_000);

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0, allocated);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Exercise(FramePacket2DOptions options, int rounds)
    {
        for (int i = 0; i < rounds; i++)
        {
            options.Validate();
        }
    }

    private static FramePacket2DOptions Create(int initialCapacity, int maxCapacity, int nameLength) => new()
    {
        InitialCapacity = initialCapacity,
        MaxCapacity = maxCapacity,
        Name = nameLength == NullName ? null! : new string('n', nameLength),
    };
}
