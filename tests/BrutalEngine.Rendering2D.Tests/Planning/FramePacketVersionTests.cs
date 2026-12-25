using System;
using BrutalEngine.Core.Memory;
using Xunit;

namespace BrutalEngine.Rendering2D.Tests.Planning;

public sealed class FramePacketVersionTests
{
    [Fact]
    public void Version_FollowsMutations()
    {
        PlanningAllocator allocator = new();
        using FramePacket2D packet = new(new FramePacket2DOptions { Allocator = allocator, InitialCapacity = 2, MaxCapacity = 6 });
        ulong version = packet.Version;

        // Every call that changes the packet, growth inside Add and Append included.
        Changes(() => packet.Add(default));
        Changes(() => packet.Append(1));
        Changes(() => packet.Add(default));
        Assert.Equal(4, packet.Capacity);
        Changes(() => packet.Append(3));
        Assert.Equal(6, packet.Capacity);
        Changes(packet.Clear);
        using RetainedBatch2D batch = new(new RetainedBatch2DOptions { Capacity = 1 }, new HeapAllocator());
        Changes(() => packet.AddRetained(batch, default));
        Changes(packet.Clear);

        // The rule is by call: these change nothing and count too.
        Changes(packet.Clear);
        Changes(() => packet.Append(0));

        // Reads, and writes through the span Append gave and to a batch the packet draws.
        Span<Sprite2D> added = packet.Append(2);
        packet.AddRetained(batch, default);
        version = packet.Version;
        added[1].Order = 5;
        batch.SetInstances(new Sprite2D[1]);
        Assert.Equal((5, 2, 1, 6, "Packet"), (packet.Sprites[1].Order, packet.Count, packet.RetainedCount, packet.Capacity, packet.Name));
        Assert.Equal(version, packet.Version);

        // A call that throws leaves the packet as it was: past its maximum, a bad argument, and no memory to grow.
        Assert.Throws<InvalidOperationException>(() => packet.Append(5));
        Assert.Throws<ArgumentOutOfRangeException>(() => packet.Append(-1));
        Assert.Throws<ArgumentNullException>(() => packet.AddRetained(null!, default));
        Assert.Equal(version, packet.Version);
        using FramePacket2D full = new(new FramePacket2DOptions { Allocator = allocator, InitialCapacity = 1, MaxCapacity = 2 });
        full.Add(default);
        version = full.Version;
        allocator.FailAfter = 0;
        Assert.Throws<InsufficientMemoryException>(() => full.Add(default));
        full.Dispose();
        Assert.Equal(version, full.Version);

        void Changes(Action call)
        {
            call();
            Assert.NotEqual(version, packet.Version);
            Assert.True(packet.Version > version, "The version only rises.");
            version = packet.Version;
        }
    }
}
