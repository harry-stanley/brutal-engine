using System;
using System.Linq;
using System.Numerics;
using System.Runtime.CompilerServices;
using BrutalEngine.Core;
using BrutalEngine.Core.Memory;
using BrutalEngine.Graphics;
using BrutalEngine.Rendering2D.Internal.Planning;
using Xunit;

namespace BrutalEngine.Rendering2D.Tests.Planning;

public sealed partial class FramePlanTests
{
    private const string MaxViews = "Renderer2DOptions.MaxViews";
    private const string MaxInstances = "Renderer2DOptions.MaxInstancesPerFrame";

    private static readonly LayerSortMode[] _batched = new LayerSortMode[RenderLayer.Count];

    [Theory]
    [InlineData(new[] { 5, -1, 5, 0 }, new[] { 1, 3, 0, 2 })]
    [InlineData(new[] { int.MaxValue, int.MinValue, 0 }, new[] { 1, 2, 0 })]
    [InlineData(new[] { 3, 3, 3 }, new[] { 0, 1, 2 })]
    [InlineData(new int[0], new int[0])]
    public void Views_AreOrdered(int[] orders, int[] expected)
    {
        using FramePlan plan = new(new PlanningAllocator(), 4, 10);
        using FramePacket2D packet = Packet(At(1f));

        // View i has a target of 100 + i pixels, so its area shows which view it is, and that it got its own size.
        plan.Plan(
            [.. orders.Select(order => View(packet) with { Order = order })],
            [.. orders.Select((_, i) => new TargetSize(100 + i, 50))],
            _batched);

        Assert.Equal(expected, Enumerable.Range(0, plan.Count).Select(place => plan[place].Camera.Area.Width - 100));
        Assert.Equal(expected, Enumerable.Range(0, plan.Count).Select(plan.IndexOf));
        Assert.Equal(expected.Select(i => orders[i]), Enumerable.Range(0, plan.Count).Select(place => plan[place].View.Order));
        Assert.All(Enumerable.Range(0, plan.Count), place => Assert.Equal(packet.Version, plan[place].PacketVersion));
    }

    [Fact]
    public void Views_KeepTheirOwnPlan()
    {
        // Two groups of sprites, around x = 5 and x = 60, on layers 0 and 1.
        using FramePacket2D packet = Packet(
            At(2f, 1), At(4f, 2, 1), At(60f, 1), At(6f, 2), At(61.13f, 1, 1), At(8f, 1), At(62f, 2), At(3f, 2, 1));

        // The left half of its target, layer 0 only: x from 0 to 50.
        RenderView2D left = View(packet) with { Viewport = new Rect2D(0f, 0f, 0.5f, 1f), Layers = 1 };

        // The right half, every layer, 20 units around x = 55 at 4 * 2 virtual pixels per unit.
        RenderView2D right = View(packet) with
        {
            Viewport = new Rect2D(0.5f, 0f, 0.5f, 1f),
            Camera = new Camera2D
            {
                Scaling = CameraScaling.PixelPerfect,
                Position = new Vector2(55f, 0f),
                ReferenceSize = new Vector2(160f, 160f),
                PixelsPerUnit = 4f,
                Zoom = 2f,
            },
        };
        using FramePlan plan = new(new PlanningAllocator(), 2, 6);

        plan.Plan([left, right], [new(100, 100), new(640, 320)], _batched);

        Assert.Equal((2, 6), (plan.Count, plan.InstanceCount));
        Assert.Equal([0u, 5u, 3u], plan.GetPlan(0).Order.ToArray());
        Assert.Equal([Batch(0, 2, 1), Batch(2, 1, 2)], plan.GetPlan(0).Batches.ToArray());
        Assert.Equal([2u, 6u, 4u], plan.GetPlan(1).Order.ToArray());
        Assert.Equal([Batch(0, 1, 1), Batch(1, 1, 2), Batch(2, 1, 1)], plan.GetPlan(1).Batches.ToArray());
        using SpritePlanScratch scratch = new(new PlanningAllocator(), 1);
        AssertPlanned(left, new TargetSize(100, 100), _batched, scratch, plan, 0);
        scratch.BeginFrame();
        AssertPlanned(right, new TargetSize(640, 320), _batched, scratch, plan, 1);
    }

    [Fact]
    public void PixelPerfect_ScaleIsWorkedOutInDouble()
    {
        // 0.1 * 3 rounds differently as a float, which moves some of the 300 snapped positions, up to x = 5,173.
        using FramePacket2D packet = Packet([.. Enumerable.Range(0, 300).Select(i => At(17.3f * i))]);
        Camera2D camera = new()
        {
            Scaling = CameraScaling.PixelPerfect,
            Position = new Vector2(2_600f, 0f),
            ReferenceSize = new Vector2(2_048f, 64f),
            PixelsPerUnit = 0.1f,
            Zoom = 3f,
        };
        using FramePlan plan = new(new PlanningAllocator(), 1, 300);
        using SpritePlanScratch scratch = new(new PlanningAllocator(), 1);

        plan.Plan([View(packet) with { Camera = camera }], [new(2_048, 64)], _batched);

        Assert.Equal(300, plan.InstanceCount);
        AssertPlanned(View(packet) with { Camera = camera }, new TargetSize(2_048, 64), _batched, scratch, plan, 0);
    }

    [Theory]
    [InlineData(0UL, 64)]
    [InlineData(ulong.MaxValue, 64)]
    [InlineData((1UL << 63) | 1, 2)]
    [InlineData(1UL << 5, 1)]
    public void LayerMask_Selects(ulong layers, int count)
    {
        // Entry i is on layer 63 - i.
        using FramePacket2D packet = Packet([.. Enumerable.Range(0, 64).Select(i => At(1f, 1, 63 - i))]);
        using FramePlan plan = new(new PlanningAllocator(), 1, 64);

        plan.Plan([View(packet) with { Layers = layers }], [new(10, 10)], _batched);

        int[] expected = [.. Enumerable.Range(0, 64).Where(layer => layers == 0 || ((layers >> layer) & 1) != 0)];
        Assert.Equal(count, expected.Length);
        Assert.Equal(expected, plan.GetPlan(0).Order.ToArray().Select(i => 63 - (int)i));
    }

    [Theory]
    // Views against MaxViews (32), then drawn sprites of two views together against MaxInstancesPerFrame (10).
    [InlineData(32, 0, 0, null)]
    [InlineData(33, 0, 0, MaxViews)]
    [InlineData(2, 4, 6, null)]
    [InlineData(2, 4, 7, MaxInstances)]
    [InlineData(2, 11, 0, MaxInstances)]
    public void Limits_BothSides(int views, int first, int second, string? option)
    {
        // Each packet also has culled sprites and sprites on a layer that no view draws, which don't count.
        using FramePacket2D one = Drawn(first);
        using FramePacket2D two = Drawn(second);
        using FramePlan plan = new(new PlanningAllocator(), 32, 10);
        plan.Plan([View(one) with { Layers = 0b10 }], [new(10, 10)], _batched);
        Assert.Equal((1, 0), (plan.Count, plan.InstanceCount));

        void Plan() => plan.Plan(
            [.. Enumerable.Range(0, views).Select(i => View(i == 0 ? one : two) with { Layers = 1 })],
            [.. Enumerable.Repeat(new TargetSize(10, 10), views)],
            _batched);

        if (option is null)
        {
            Plan();
            Assert.Equal((views, first + second), (plan.Count, plan.InstanceCount));
            return;
        }

        InvalidOperationException e = Assert.Throws<InvalidOperationException>(Plan);
        Assert.Contains(option, e.Message, StringComparison.Ordinal);
        AssertNoPlan(plan);

        // The plan still works, up to the limit.
        using FramePacket2D ten = Drawn(10);
        plan.Plan([View(ten) with { Layers = 1 }], [new(10, 10)], _batched);
        Assert.Equal((1, 10), (plan.Count, plan.InstanceCount));

        static FramePacket2D Drawn(int count) =>
            Packet([.. Enumerable.Repeat(At(1f), count), .. Enumerable.Repeat(At(50f), 3), .. Enumerable.Repeat(At(1f, 1, 2), 3)]);
    }

    [Theory]
    [InlineData("packet", "it has no packet", null)]
    [InlineData("target", "it has no target", null)]
    [InlineData("zoom", "Camera2D.Zoom is NaN", "Zoom")]
    [InlineData("viewport", "normalizedViewport.X is 2", "normalizedViewport")]
    [InlineData("size", "at least 1 pixel", "targetHeight")]
    [InlineData("material", "entry 1 of packet 'Hud'", null)]
    public void InvalidView_NamesItsIndex(string fault, string message, string? innerParameter)
    {
        using FramePacket2D good = Packet(At(1f));

        // The bad entry is one the view doesn't draw: another layer, and outside its bounds.
        using FramePacket2D hud = Packet(At(1f), At(50f, 1, 1) with { Material = new MaterialHandle(3, 1) });
        RenderView2D view = View(good) with { Layers = 1 };
        RenderView2D bad = fault switch
        {
            "packet" => view with { Packet = null! },
            "target" => view with { Target = default },
            "zoom" => view with { Camera = Camera2D.Default with { Zoom = float.NaN } },
            "viewport" => view with { Viewport = new Rect2D(2f, 0f, 1f, 1f) },
            "material" => view with { Packet = hud },
            _ => view,
        };
        using FramePlan plan = new(new PlanningAllocator(), 4, 10);
        plan.Plan([view], [new(10, 10)], _batched);
        Assert.Equal(1, plan.Count);

        // View 3 is invalid too and would be drawn first, but the views are checked in the order they are given in.
        Exception e = Assert.ThrowsAny<Exception>(() => plan.Plan(
            [view, view, bad, view with { Packet = null!, Order = -5 }],
            [new(10, 10), new(10, 10), new(10, fault == "size" ? 0 : 10), new(10, 10)],
            _batched));

        Assert.Equal(fault == "material" ? typeof(StaleHandleException) : typeof(ArgumentException), e.GetType());
        Assert.StartsWith("views[2]: ", e.Message, StringComparison.Ordinal);
        Assert.Contains(message, e.Message, StringComparison.Ordinal);
        Assert.Equal(innerParameter, (e.InnerException as ArgumentException)?.ParamName);
        AssertNoPlan(plan);
    }

    [Theory]
    [InlineData(new[] { 0, 1, 1 }, "views[1]: entry 1 ")]
    [InlineData(new[] { 0, 0, 1 }, "views[2]: entry 1 ")]
    [InlineData(new[] { 0, 2, 0, 1 }, "views[3]: entry 1 ")]
    public void SharedPacket_NamesTheFirstViewThatHasIt(int[] packets, string message)
    {
        // Packet 1 has the entry with a stale material.
        using FramePacket2D zero = Packet(At(1f), At(1f));
        using FramePacket2D one = Packet(At(1f), At(1f) with { Material = new MaterialHandle(3, 1) });
        using FramePacket2D two = Packet(At(1f), At(1f));
        using FramePlan plan = new(new PlanningAllocator(), 4, 10);

        StaleHandleException e = Assert.Throws<StaleHandleException>(() => plan.Plan(
            [.. packets.Select(packet => View(packet == 0 ? zero : packet == 1 ? one : two))], [.. packets.Select(_ => new TargetSize(10, 10))], _batched));

        Assert.StartsWith(message, e.Message, StringComparison.Ordinal);
        AssertNoPlan(plan);
    }

    [Fact]
    public void Plan_DisposedPacketOrWrongLengths_LeavesNoPlan()
    {
        using FramePacket2D packet = Packet(At(1f));
        FramePacket2D disposed = Packet();
        disposed.Dispose();
        using FramePlan plan = new(new PlanningAllocator(), 4, 10);

        Refused<ObjectDisposedException>(() => plan.Plan([View(packet), View(disposed)], [new(10, 10), new(10, 10)], _batched));
        Assert.Equal("sizes", Refused<ArgumentException>(() => plan.Plan([View(packet)], [], _batched)).ParamName);
        Assert.Equal("sizes", Refused<ArgumentException>(() => plan.Plan([View(packet)], new TargetSize[2], _batched)).ParamName);
        Assert.Equal("layerModes", Refused<ArgumentException>(() => plan.Plan([View(packet)], [new(10, 10)], new LayerSortMode[63])).ParamName);
        Assert.Equal("layerModes", Refused<ArgumentException>(() => plan.Plan([View(packet)], [new(10, 10)], new LayerSortMode[65])).ParamName);

        // A packet disposed since it was planned keeps its version, so its own check has to refuse it.
        plan.Plan([View(packet)], [new(10, 10)], _batched);
        packet.Dispose();
        Assert.Equal(packet.Version, plan[0].PacketVersion);
        Assert.Throws<ObjectDisposedException>(() => plan.GetPlan(0).Order.Length);
        Assert.Throws<ObjectDisposedException>(() => plan.PlanView(0, new TargetSize(10, 10)));
        AssertNoPlan(plan);

        T Refused<T>(Action call)
            where T : Exception
        {
            plan.Plan([View(packet)], [new(10, 10)], _batched);
            Assert.Equal(1, plan.Count);
            T e = Assert.Throws<T>(call);
            AssertNoPlan(plan);
            return e;
        }
    }

    [Fact]
    public void ViewWithoutAPixel_IsKeptEmpty()
    {
        // A thousandth of 100 pixels rounds to none. The sprite is where the view would be.
        using FramePacket2D packet = Packet(At(0f));
        using FramePlan plan = new(new PlanningAllocator(), 2, 10);

        plan.Plan([View(packet) with { Viewport = new Rect2D(0f, 0f, 0.001f, 1f) }, View(packet)], [new(100, 100), new(100, 100)], _batched);

        Assert.Equal((2, 1), (plan.Count, plan.InstanceCount));
        Assert.Equal((0, 0), (plan.GetPlan(0).Order.Length, plan.GetPlan(0).Batches.Length));
        Assert.Equal([0u], plan.GetPlan(1).Order.ToArray());
    }

    [Fact]
    public void ManyBatches_GrowTheStorage()
    {
        // 50 batches a view, so the storage, which starts with room for 64, grows in the second and in the third view.
        PlanningAllocator allocator = new();
        using FramePacket2D packet = Packet([.. Enumerable.Range(0, 50).Select(i => At(1f, (ulong)(i % 2)) with { Order = (short)i })]);
        using FramePlan plan = new(allocator, 3, 150);
        long blocks = allocator.TotalAllocations;

        // Without the memory to grow there is no plan, and the next one has all it needs.
        allocator.FailAfter = 0;
        Assert.Same(allocator.Failure, Assert.ThrowsAny<OutOfMemoryException>(Plan));
        AssertNoPlan(plan);
        Plan();

        Assert.Equal(blocks + 2, allocator.TotalAllocations);
        SpriteBatch[] expected = [.. Enumerable.Range(0, 50).Select(i => Batch(i, 1, (ulong)(i % 2)))];
        Assert.All(Enumerable.Range(0, 3), place => Assert.Equal(expected, plan.GetPlan(place).Batches.ToArray()));

        void Plan() => plan.Plan([.. Enumerable.Repeat(View(packet), 3)], [.. Enumerable.Repeat(new TargetSize(10, 10), 3)], _batched);
    }

    [Theory]
    [InlineData("Clear")]
    [InlineData("Dispose")]
    [InlineData("Plan")]
    public void Clear_ReleasesPackets(string call)
    {
        FramePlan plan = new(new PlanningAllocator(), 3, 10);
        using FramePacket2D other = Packet();

        // The views before a refused one don't stay either.
        Assert.False(IsAlive(PlanAPacket(plan, other, refused: true), 20));

        // The plan alone keeps the packet alive, in its last view.
        WeakReference packet = PlanAPacket(plan, other, refused: false);
        Assert.True(IsAlive(packet, 2));

        switch (call)
        {
            case "Clear":
                plan.Clear();
                break;
            case "Dispose":
                plan.Dispose();
                break;
            default:
                plan.Plan([View(other)], [new(10, 10)], _batched);
                break;
        }

        Assert.False(IsAlive(packet, 20));
        Assert.Equal(call == "Plan" ? 1 : 0, plan.Count);
        plan.Dispose();
    }

    [Fact]
    public void Dispose_FreesEverything()
    {
        // The scratch's five blocks, the indices and the batches. Whichever one the allocator can't provide, and however it
        // says so, the others are freed.
        const int Blocks = 7;
        foreach (Exception failure in new Exception[] { new InsufficientMemoryException("Injected."), new NotSupportedException("Injected.") })
        {
            for (int succeeded = 0; succeeded < Blocks; succeeded++)
            {
                PlanningAllocator failing = new() { FailAfter = succeeded, Failure = failure };
                Assert.Same(failure, Assert.ThrowsAny<Exception>(() => new FramePlan(failing, 2, 10)));
                Assert.Equal(succeeded, failing.TotalAllocations);
                failing.ThrowIfLeaks();
            }
        }

        PlanningAllocator allocator = new();
        using FramePacket2D packet = Packet([.. Enumerable.Range(0, 100).Select(i => At(1f, (ulong)(i % 2)) with { Order = (short)i })]);
        FramePlan plan = new(allocator, 2, 100);
        plan.Plan([View(packet)], [new(10, 10)], _batched);
        Assert.Equal((1, 100), (plan.Count, plan.InstanceCount));

        // It has grown, and every block it grew out of is already freed.
        Assert.True(allocator.TotalAllocations > Blocks);
        Assert.Equal(Blocks, allocator.LiveAllocations);
        plan.Dispose();
        allocator.ThrowIfLeaks();
        AssertNoPlan(plan);
        plan.Dispose();
        Assert.Throws<ObjectDisposedException>(() => plan.Plan([], [], _batched));
    }

    [Fact]
    public void Plan_DoesNotAllocate()
    {
        // Eight views on two packets, most of a few sprites and one of 100, in every kind of camera the planner treats
        // differently. The batches' storage grows inside the window.
        using FramePacket2D few = Packet([.. Enumerable.Range(0, 8).Select(i => At(i, (ulong)(i % 3), i % 4))]);
        using FramePacket2D many = Packet([.. Enumerable.Range(0, 100).Select(i => At(i % 10, (ulong)(i % 5), i % 4) with { Order = (short)(i % 7) })]);
        Camera2D pixelPerfect = new() { Scaling = CameraScaling.PixelPerfect, ReferenceSize = new Vector2(80f, 80f), PixelsPerUnit = 4f, Zoom = 1f };
        var views = new RenderView2D[8];
        var sizes = new TargetSize[8];
        for (int i = 0; i < views.Length; i++)
        {
            views[i] = View(i == 3 ? many : few) with { Order = -i, Layers = i == 4 ? 0b11UL : 0, Camera = i % 2 == 0 ? pixelPerfect : Camera2D.Default };
            sizes[i] = new TargetSize(100, 100 + i);
        }

        HeapAllocator allocator = new();
        using FramePlan warm = new(allocator, 8, 1_000);
        _ = Frames(warm, views, sizes, 20);
        using FramePlan plan = new(allocator, 8, 1_000);
        GC.Collect();
        long before = GC.GetAllocatedBytesForCurrentThread();

        long checksum = Frames(plan, views, sizes, 1_000);

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0, allocated);
        Assert.NotEqual(0, checksum);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static long Frames(FramePlan plan, RenderView2D[] views, TargetSize[] sizes, int frames)
    {
        long checksum = 0;
        for (int frame = 0; frame < frames; frame++)
        {
            plan.Plan(views, sizes, _batched);
            plan.PlanView(frame % views.Length, new TargetSize(40 + (frame % 60), 100));
            for (int place = 0; place < plan.Count; place++)
            {
                checksum += plan[place].FirstInstance + ((long)plan.GetPlan(place).Batches.Length * plan.InstanceCount);
            }

            plan.Clear();
        }

        return checksum;
    }

    // Plans three views, the last on a packet that nothing else keeps, or is refused because of a view after it.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference PlanAPacket(FramePlan plan, FramePacket2D other, bool refused)
    {
        FramePacket2D packet = Packet(At(1f));
        if (refused)
        {
            Assert.Throws<ArgumentException>(() => plan.Plan([View(other), View(packet), default], [new(10, 10), new(10, 10), new(10, 10)], _batched));
        }
        else
        {
            plan.Plan([View(other), View(other), View(packet)], [new(10, 10), new(10, 10), new(10, 10)], _batched);
        }

        packet.Dispose();
        return new WeakReference(packet);
    }

    private static bool IsAlive(WeakReference packet, int collections)
    {
        for (int i = 0; i < collections && packet.IsAlive; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }

        return packet.IsAlive;
    }

    // What a view got equals the planner's own plan for it over the scratch's slots, the instances it writes included.
    private static void AssertPlanned(
        in RenderView2D view, TargetSize size, LayerSortMode[] modes, SpritePlanScratch scratch, FramePlan plan, int place, string where = "")
    {
        CameraView2D camera = view.Camera.ComputeView(size.Width, size.Height, view.Viewport);
        double pixelsPerUnit = view.Camera.Scaling == CameraScaling.PixelPerfect ? (double)view.Camera.PixelsPerUnit * view.Camera.Zoom : 0;
        SpritePlan expected = SpritePlanner.Plan(view.Packet.Sprites, camera.VisibleBounds, pixelsPerUnit, modes, scratch, view.Layers);
        SpritePlan actual = plan.GetPlan(place);
        Assert.Equal(camera, plan[place].Camera);
        Assert.True(
            expected.Order.SequenceEqual(actual.Order) && expected.Batches.SequenceEqual(actual.Batches),
            $"{where} place {place}: expected [{string.Join(", ", expected.Order.ToArray())}], got [{string.Join(", ", actual.Order.ToArray())}]");
        byte[] instances = new byte[expected.Order.Length * SpriteInstance.Size];
        byte[] written = new byte[instances.Length];
        expected.WriteInstances(instances);
        actual.WriteInstances(written);
        Assert.Equal(instances, written);
    }

    private static void AssertNoPlan(FramePlan plan)
    {
        Assert.Equal((0, 0), (plan.Count, plan.InstanceCount));
        Assert.Throws<ArgumentOutOfRangeException>(() => plan[0].InstanceCount);
        Assert.Throws<ArgumentOutOfRangeException>(() => plan.IndexOf(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => plan.GetPlan(0).Order.Length);
    }

    // A view of the whole target at one pixel per unit, from the origin.
    private static RenderView2D View(FramePacket2D packet) =>
        new() { Camera = Camera2D.Default, Target = RenderTarget2D.Swapchain(Unsafe.BitCast<ulong, SwapchainHandle>(1)), Packet = packet };

    private static FramePacket2D Packet(params Sprite2D[] sprites)
    {
        FramePacket2D packet = new(new FramePacket2DOptions { Name = "Hud", InitialCapacity = Math.Max(sprites.Length, 1) });
        sprites.CopyTo(packet.Append(sprites.Length));
        return packet;
    }

    // A unit square with its left top at (x, 0).
    private static Sprite2D At(float x, ulong texture = 1, int layer = 0) => new()
    {
        Transform = Matrix3x2.CreateTranslation(x, 0f),
        Quad = new Rect2D(0f, 0f, 1f, 1f),
        Texture = Unsafe.BitCast<ulong, TextureViewHandle>(texture),
        Layer = new RenderLayer(layer),
    };

    private static SpriteBatch Batch(int first, int count, ulong texture) =>
        new(first, count, Unsafe.BitCast<ulong, TextureViewHandle>(texture), default, BatchKind.Sprites);
}
