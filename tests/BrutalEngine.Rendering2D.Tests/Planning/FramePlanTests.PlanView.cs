using System;
using System.Linq;
using System.Numerics;
using BrutalEngine.Core;
using BrutalEngine.Rendering2D.Internal.Planning;
using CsCheck;
using Xunit;

namespace BrutalEngine.Rendering2D.Tests.Planning;

/// <summary>Planning one view again, and random frames against the planner itself.</summary>
public sealed partial class FramePlanTests
{
    private const ulong Seed = 0x2D_F4A3_E91A;
    private const uint Samples = 200;

    private static readonly TargetSize[] _sizes = [new(64, 64), new(32, 64), new(100, 40), new(12, 12), new(200, 160)];
    private static readonly Rect2D[] _viewports = [default, new(0f, 0f, 0.5f, 1f), new(0.5f, 0.25f, 0.5f, 0.75f), new(0f, 0f, 0.001f, 1f)];

    [Fact]
    public void PlanView_ReplansOne()
    {
        // The first view sees x from 5 and gives texture 3 the first slot, the second x from 0, and the third another packet.
        using FramePacket2D packet = Packet(At(1f, 1), At(30f, 2), At(5f, 3), At(40f, 5));
        using FramePacket2D other = Packet(At(1f, 5), At(2f, 2), At(3f, 1));
        RenderView2D[] views = [View(packet) with { Camera = Camera2D.Default with { Position = new Vector2(5f, 0f) } }, View(packet), View(other)];
        TargetSize[] sizes = [new(3, 4), new(10, 10), new(10, 10)];
        using FramePlan plan = new(new PlanningAllocator(), 3, 8);
        plan.Plan(views, sizes, _batched);
        AssertOrders([2], [2, 0], [2, 0, 1]);

        // Larger, up to exactly the limit of 8 sprites: textures 2 and 5 get their slots in this view's order, as in a new
        // plan, though the third view saw them the other way around.
        Replan(new TargetSize(100, 10));
        AssertOrders([2], [2, 0, 1, 3], [2, 0, 1]);

        // Smaller than ever, then as it was.
        Replan(new TargetSize(4, 4));
        AssertOrders([2], [0], [2, 0, 1]);
        Replan(new TargetSize(10, 10));
        AssertOrders([2], [2, 0], [2, 0, 1]);

        void Replan(TargetSize size)
        {
            plan.PlanView(1, size);
            sizes[1] = size;
            using FramePlan fresh = new(new PlanningAllocator(), 3, 8);
            fresh.Plan(views, sizes, _batched);
            AssertSame(fresh, plan, 1);
            Assert.Equal(fresh.InstanceCount, plan.InstanceCount);
        }

        void AssertOrders(params uint[][] orders)
        {
            Assert.Equal(orders, Enumerable.Range(0, 3).Select(place => plan.GetPlan(place).Order.ToArray()));
            Assert.All(Enumerable.Range(0, 3), place => Assert.Equal(orders[place].Length, plan.GetPlan(place).Batches.Length));
            Assert.Equal(orders.Sum(order => order.Length), plan.InstanceCount);
        }
    }

    [Fact]
    public void PlanView_Refused()
    {
        using FramePacket2D packet = Packet(At(1f), At(20f), At(30f));
        using FramePlan plan = new(new PlanningAllocator(), 2, 3);
        Plan();

        // A place without a view changes nothing.
        Assert.Equal("place", Assert.Throws<ArgumentOutOfRangeException>(() => plan.PlanView(-1, new TargetSize(10, 10))).ParamName);
        Assert.Equal("place", Assert.Throws<ArgumentOutOfRangeException>(() => plan.PlanView(2, new TargetSize(10, 10))).ParamName);
        Assert.Equal([0u], plan.GetPlan(1).Order.ToArray());

        // One sprite more than the limit.
        InvalidOperationException tooMany = Assert.Throws<InvalidOperationException>(() => plan.PlanView(1, new TargetSize(100, 10)));
        Assert.Contains(MaxInstances, tooMany.Message, StringComparison.Ordinal);
        AssertNoPlan(plan);

        // The view is named by its index in the span: place 0 holds view 1.
        Plan();
        ArgumentException badSize = Assert.Throws<ArgumentException>(() => plan.PlanView(0, new TargetSize(0, 10)));
        Assert.StartsWith("views[1]: ", badSize.Message, StringComparison.Ordinal);
        Assert.Equal("targetWidth", Assert.IsType<ArgumentOutOfRangeException>(badSize.InnerException).ParamName);
        AssertNoPlan(plan);

        // An entry added since with a material.
        Plan();
        packet.Add(At(1f) with { Material = new MaterialHandle(3, 1) });
        Assert.StartsWith(
            "views[0]: entry 3 of packet 'Hud'", Assert.Throws<StaleHandleException>(() => plan.PlanView(1, new TargetSize(10, 10))).Message, StringComparison.Ordinal);
        AssertNoPlan(plan);

        void Plan() => plan.Plan([View(packet) with { Order = 1 }, View(packet)], [new(10, 10), new(10, 10)], _batched);
    }

    [Fact]
    public void PlanView_OutOfMemory_LeavesNoPlan()
    {
        // 40 batches of the first view and 10 of the second fit the 64 the storage starts with. 40 of each don't, while the
        // planner's scratch, which holds one view, still has room: only the storage has to grow.
        PlanningAllocator allocator = new();
        using FramePacket2D packet = Packet([.. Enumerable.Range(0, 40).Select(i => At(i, (ulong)(i % 2)) with { Order = (short)i })]);
        using FramePlan plan = new(allocator, 2, 80);
        Plan();
        long blocks = allocator.TotalAllocations;

        allocator.FailAfter = 0;
        Assert.Same(allocator.Failure, Assert.ThrowsAny<OutOfMemoryException>(() => plan.PlanView(1, new TargetSize(40, 10))));
        AssertNoPlan(plan);

        // The memory is there again, and so is the plan.
        Plan();
        plan.PlanView(1, new TargetSize(40, 10));
        Assert.Equal(blocks + 1, allocator.TotalAllocations);
        Assert.Equal((80, 40), (plan.InstanceCount, plan.GetPlan(1).Batches.Length));

        void Plan() => plan.Plan([View(packet), View(packet)], [new(40, 10), new(10, 10)], _batched);
    }

    [Fact]
    public void PlanView_ReadsThePacketNowAndTheModesOfThePlan()
    {
        var modes = new LayerSortMode[RenderLayer.Count];
        modes[0] = LayerSortMode.Submission;
        using FramePacket2D first = Packet(At(1f));
        using FramePacket2D packet = Packet(At(1f, 1), At(2f, 2), At(3f, 1));
        using FramePlan plan = new(new PlanningAllocator(), 2, 10);
        plan.Plan([View(first), View(packet)], [new(10, 10), new(10, 10)], modes);
        modes[0] = LayerSortMode.Batched;
        ulong planned = first.Version;
        first.Add(At(2f) with { Material = new MaterialHandle(3, 1) });
        packet.Add(At(4f, 2));
        Assert.NotEqual(packet.Version, plan[1].PacketVersion);

        plan.PlanView(1, new TargetSize(20, 10));

        Assert.Equal([0u, 1u, 2u, 3u], plan.GetPlan(1).Order.ToArray());
        Assert.Equal((packet.Version, 20), (plan[1].PacketVersion, plan[1].Camera.Area.Width));

        // The view before it keeps its plan, and with it the version that shows that its packet has changed since. Its new
        // entry, which a new Plan would refuse for its material, didn't stop this one.
        Assert.Equal((1, planned), (plan.GetPlan(0).Order.Length, plan[0].PacketVersion));
    }

    [Fact]
    public void RandomViews_MatchThePlanner()
    {
        // Both plans and the scratch serve every frame, so each also starts from the last one's memory.
        using FramePlan plan = new(new PlanningAllocator(), 6, 1_200);
        using FramePlan fresh = new(new PlanningAllocator(), 6, 1_200);
        using SpritePlanScratch scratch = new(new PlanningAllocator(), 1);
        (int Mixed, int Grew, int Shrank, int Reordered) reach = default;
        for (uint stream = 0; stream < Samples; stream++)
        {
            PCG pcg = new(stream, Seed);
            (FramePacket2D first, LayerSortMode[] modes) = RandomPacket(pcg);
            (FramePacket2D second, _) = RandomPacket(pcg);
            using (first)
            using (second)
            {
                RenderView2D[] views = [.. Enumerable.Range(0, 1 + Next(pcg, 6)).Select(_ => RandomView(pcg, Next(pcg, 3) == 0 ? second : first))];
                TargetSize[] sizes = [.. views.Select(_ => _sizes[Next(pcg, _sizes.Length)])];
                plan.Plan(views, sizes, modes);

                // Every view against the planner's own plan, over one frame's slots in drawing order.
                int[] places = Places(views);
                scratch.BeginFrame();
                Assert.Equal(views.Length, plan.Count);
                Assert.All(places, (index, place) => AssertPlanned(views[index], sizes[index], modes, scratch, plan, place, $"PCG stream {stream},"));
                uint[][] orders = [.. places.Select((_, place) => plan.GetPlan(place).Order.ToArray())];
                SpriteBatch[][] batches = [.. places.Select((_, place) => plan.GetPlan(place).Batches.ToArray())];
                Assert.Equal(orders.Sum(order => order.Length), plan.InstanceCount);
                reach.Mixed += orders.Count(order => order.Length > 0) > 1 ? 1 : 0;

                // Four times one view gets another size: its plan is that of a new Plan, and the others stay.
                for (int replan = 0; replan < 4; replan++)
                {
                    int place = Next(pcg, views.Length);
                    int index = places[place];
                    sizes[index] = _sizes[Next(pcg, _sizes.Length)];
                    plan.PlanView(place, sizes[index]);
                    fresh.Plan(views, sizes, modes);
                    AssertSame(fresh, plan, place);
                    int change = plan.GetPlan(place).Order.Length - orders[place].Length;
                    reach.Grew += change > 0 && place < views.Length - 1 ? 1 : 0;
                    reach.Shrank += change < 0 && place < views.Length - 1 ? 1 : 0;
                    orders[place] = plan.GetPlan(place).Order.ToArray();
                    batches[place] = plan.GetPlan(place).Batches.ToArray();
                    for (int kept = 0; kept < views.Length; kept++)
                    {
                        Assert.True(plan.GetPlan(kept).Order.SequenceEqual(orders[kept]), $"PCG stream {stream}, order at place {kept}");
                        Assert.True(plan.GetPlan(kept).Batches.SequenceEqual(batches[kept]), $"PCG stream {stream}, batches at place {kept}");
                        reach.Reordered += fresh.GetPlan(kept).Order.SequenceEqual(orders[kept]) ? 0 : 1;
                    }

                    Assert.Equal(orders.Sum(order => order.Length), plan.InstanceCount);
                }
            }
        }

        // Reach, in the 200 frames: several views that draw something; and in their 800 new sizes: a view before others that
        // grew or shrank, and views that a new plan would sort another way because the slots before them changed.
        TestContext.Current.TestOutputHelper?.WriteLine(reach.ToString());
        Assert.True(reach.Mixed > Samples / 2 && Math.Min(reach.Grew, reach.Shrank) > Samples / 5 && reach.Reordered > 0, reach.ToString());
    }

    private static void AssertSame(FramePlan expected, FramePlan actual, int place)
    {
        Assert.Equal(expected[place].Camera, actual[place].Camera);
        Assert.Equal(expected.GetPlan(place).Order.ToArray(), actual.GetPlan(place).Order.ToArray());
        Assert.Equal(expected.GetPlan(place).Batches.ToArray(), actual.GetPlan(place).Batches.ToArray());
    }

    // The index of the view at each place: LINQ's OrderBy is stable.
    private static int[] Places(RenderView2D[] views) => [.. Enumerable.Range(0, views.Length).OrderBy(i => views[i].Order)];

    // The planner tests' random entries, over x and y from -20 to 20, all with the built-in material.
    private static (FramePacket2D Packet, LayerSortMode[] Modes) RandomPacket(PCG pcg)
    {
        var random = PlannerSortModelTests.Packet.Random(pcg);
        PlannerPropertyTests.Place(random.Sprites, pcg);
        return (Packet([.. random.Sprites.Select(sprite => sprite with { Material = default })]), random.Modes);
    }

    private static RenderView2D RandomView(PCG pcg, FramePacket2D packet) => View(packet) with
    {
        Order = Next(pcg, 3) - 1,
        Layers = Next(pcg, 2) == 0 ? 0 : 1UL | ((ulong)Next(pcg, 2) << 1) | ((ulong)Next(pcg, 2) << 31),
        Viewport = _viewports[Next(pcg, 10) == 0 ? 3 : Next(pcg, 3)],
        Camera = new Camera2D
        {
            Scaling = (CameraScaling)Next(pcg, 5),
            Position = new Vector2((Next(pcg, 80) - 40) / 4f, (Next(pcg, 80) - 40) / 4f),
            Zoom = 1f + Next(pcg, 4),
            ReferenceSize = new Vector2(24f, 16f),
            PixelsPerUnit = 2f,
        },
    };

    private static int Next(PCG pcg, int count) => Gen.Int[0, count - 1].Generate(pcg, null, out _);
}
