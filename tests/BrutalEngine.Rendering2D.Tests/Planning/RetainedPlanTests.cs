using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using BrutalEngine.Core;
using BrutalEngine.Core.Memory;
using BrutalEngine.Graphics;
using BrutalEngine.Rendering2D.Internal.Planning;
using CsCheck;
using Xunit;
using Xunit.Sdk;

namespace BrutalEngine.Rendering2D.Tests.Planning;

/// <summary>Plans of packets that hold retained draws beside sprites (docs/design/rendering2d.md, section 8).</summary>
public sealed class RetainedPlanTests
{
    private const ulong Seed = 0x2D_0975_D4A3;
    private const uint Samples = 500;

    private static readonly LayerSortMode[] _batched = new LayerSortMode[RenderLayer.Count];
    private static readonly Rect2D _view = new(0f, 0f, 10f, 10f);

    // The model is the sprites' own: a retained draw stands in it as a sprite whose quad is the batch's bounds, worked out here
    // by hand, and the batches are cut from its order one entry at a time.
    [Fact]
    public void MixedPackets_MatchModel()
    {
        // No instance, a square, two squares apart, and one without a height, which only shows when it's turned.
        Rect2D[] bounds = [default, new(0f, 0f, 2f, 2f), new(-3f, -2f, 8f, 4f), new(1f, 1f, 4f, 0f)];
        using RetainedBatch2D none = NewBatch();
        using RetainedBatch2D square = NewBatch(Square(0f, 0f, 2f));
        using RetainedBatch2D apart = NewBatch(Square(-3f, 1f, 1f), Square(4f, -2f, 1f));
        using RetainedBatch2D flat = NewBatch(new Sprite2D { Transform = Matrix3x2.Identity, Quad = new Rect2D(1f, 1f, 4f, 0f) });
        RetainedBatch2D[] batches = [none, square, apart, flat];
        using FramePacket2D packet = new(new FramePacket2DOptions { InitialCapacity = 1 });
        using SpritePlanScratch scratch = new(new PlanningAllocator(), 1);
        int between = 0;
        int culled = 0;
        int empty = 0;
        int tied = 0;
        for (uint stream = 0; stream < Samples; stream++)
        {
            PCG pcg = new(stream, Seed);
            var model = PlannerSortModelTests.Packet.Random(pcg);
            Sprite2D[] entries = model.Sprites;
            PlannerPropertyTests.Place(entries, pcg);

            // One entry in four becomes a retained draw. Each keeps its index among its own kind.
            int[] batchOf = new int[entries.Length];
            int[] indexOf = new int[entries.Length];
            packet.Clear();
            for (int i = 0; i < entries.Length; i++)
            {
                ref Sprite2D entry = ref entries[i];
                batchOf[i] = Next(pcg, 4) == 0 ? Next(pcg, batches.Length) : -1;
                if (batchOf[i] < 0)
                {
                    indexOf[i] = packet.Count;
                    packet.Append(1)[0] = entry;
                    continue;
                }

                indexOf[i] = packet.RetainedCount;
                (entry.Quad, entry.Flags) = (bounds[batchOf[i]], SpriteFlags.None);
                packet.AddRetained(batches[batchOf[i]], new RetainedDraw2D
                {
                    Texture = entry.Texture,
                    Transform = entry.Transform,
                    Layer = entry.Layer,
                    Order = entry.Order,
                    Color = entry.Color,
                    Material = entry.Material,
                    PickId = entry.PickId,
                });
            }

            Rect2D view = new(Next(pcg, 80) * -0.25f, Next(pcg, 80) * -0.25f, 4f + Next(pcg, 16), 4f + Next(pcg, 16));
            double pixelsPerUnit = Next(pcg, 2) * 2.0;
            ulong layers = Next(pcg, 3) == 0 ? 0x8000_0000_8000_0001UL : 0;
            uint[] visible =
            [
                .. PlannerPropertyTests.Visible(entries, view, pixelsPerUnit).Where(i => IsDrawn(entries[i])),
            ];
            uint[] drawn = (model with { Visible = visible }).ReferenceOrder();
            List<uint> order = [];
            List<SpriteBatch> cut = [];
            foreach (uint i in drawn)
            {
                Sprite2D entry = entries[i];
                if (batchOf[i] >= 0)
                {
                    cut.Add(new SpriteBatch(indexOf[i], 0, entry.Texture, entry.Material, BatchKind.Retained));
                    continue;
                }

                if (cut.Count > 0 && cut[^1] is { Kind: BatchKind.Sprites } last && last.Texture == entry.Texture && last.Material == entry.Material)
                {
                    cut[^1] = last with { Count = last.Count + 1 };
                }
                else
                {
                    cut.Add(new SpriteBatch(order.Count, 1, entry.Texture, entry.Material, BatchKind.Sprites));
                }

                order.Add((uint)indexOf[i]);
            }

            scratch.BeginFrame();
            SpritePlan plan = SpritePlanner.Plan(packet.Sprites, view, pixelsPerUnit, model.Modes, scratch, layers, packet.Retained);

            if (!plan.Order.SequenceEqual(order.ToArray()) || !plan.Batches.SequenceEqual(cut.ToArray()))
            {
                throw new XunitException(
                    $"PCG stream {stream} (seed 0x{Seed:X}): expected [{string.Join(", ", order)}] in {string.Join(", ", cut)}, " +
                    $"got [{string.Join(", ", plan.Order.ToArray())}] in {string.Join(", ", plan.Batches.ToArray())}");
            }

            // What this packet covers.
            int[] hidden = [.. Enumerable.Range(0, entries.Length).Where(i => batchOf[i] >= 0 && IsDrawn(entries[i]) && !visible.Contains((uint)i))];
            between += Enumerable.Range(1, Math.Max(cut.Count - 2, 0)).Any(i => cut[i].Kind == BatchKind.Retained
                && cut[i - 1].Kind == BatchKind.Sprites && cut[i + 1].Kind == BatchKind.Sprites
                && (cut[i - 1].Texture, cut[i - 1].Material) == (cut[i + 1].Texture, cut[i + 1].Material)) ? 1 : 0;
            culled += hidden.Any(i => batchOf[i] > 0) ? 1 : 0;
            empty += hidden.Any(i => batchOf[i] == 0) ? 1 : 0;
            tied += drawn.Zip(drawn.Skip(1)).Any(pair => batchOf[pair.First] >= 0 != batchOf[pair.Second] >= 0
                && model.CompareFields(entries[pair.First], entries[pair.Second]) == 0) ? 1 : 0;

            bool IsDrawn(in Sprite2D entry) => layers == 0 || ((layers >> entry.Layer.Value) & 1) != 0;
        }

        // Reach, in packets of the 500: a draw between two runs of one texture and material, one culled by its bounds, one
        // without instances, and one with the same key as the sprite beside it.
        string reach = $"between {between}, culled {culled}, empty {empty}, tied {tied}";
        TestContext.Current.TestOutputHelper?.WriteLine(reach);
        Assert.True(Math.Min(Math.Min(between, culled), Math.Min(empty, tied)) > Samples / 5, reach);
    }

    [Theory]
    [InlineData(LayerSortMode.Batched)]
    [InlineData(LayerSortMode.Submission)]
    [InlineData(LayerSortMode.YSort)]
    public void RetainedDraw_SplitsARun(LayerSortMode mode)
    {
        // Every entry has the same key, but for the last sprite, which draws first.
        LayerSortMode[] modes = [mode, .. _batched[1..]];
        using RetainedBatch2D batch = NewBatch(Square(0f, 3f, 1f), Square(0f, 0f, 1f));
        using FramePacket2D packet = new(new FramePacket2DOptions());
        packet.Add(At(1f));
        packet.Add(At(2f));
        packet.AddRetained(batch, DrawAt(3f));
        packet.Add(At(4f));
        packet.AddRetained(batch, DrawAt(5f));
        packet.AddRetained(batch, DrawAt(6f));
        packet.Add(At(7f));
        packet.Add(At(8f) with { Order = -1 });
        using SpritePlanScratch scratch = new(new PlanningAllocator(), 1);

        SpritePlan plan = SpritePlanner.Plan(packet.Sprites, _view, 0, modes, scratch, 0, packet.Retained);

        // The first run is one of three sprites, and the instances of the runs lie side by side.
        Assert.Equal([4u, 0u, 1u, 2u, 3u], plan.Order.ToArray());
        Assert.Equal([Sprites(0, 3), Retained(0), Sprites(3, 1), Retained(1), Retained(2), Sprites(4, 1)], plan.Batches.ToArray());
        var instances = new SpriteInstance[5];
        plan.WriteInstances(MemoryMarshal.AsBytes(instances.AsSpan()));
        Assert.Equal([8f, 1f, 2f, 4f, 7f], instances.Select(instance => instance.Row2.X));
    }

    [Fact]
    public void RetainedDraw_KeepsItsTextureAndMaterial()
    {
        // In a Batched layer a draw sorts by its own texture and material, whose slots come in the order they are met.
        using RetainedBatch2D batch = NewBatch(Square(0f, 0f, 1f));
        using FramePacket2D packet = new(new FramePacket2DOptions());
        RetainedDraw2D other = DrawAt(1f) with { Texture = Texture(9), Material = new MaterialHandle(4, 2) };
        packet.AddRetained(batch, other);
        packet.Add(At(2f));
        packet.AddRetained(batch, DrawAt(3f) with { Texture = Texture(9) });
        packet.Add(At(4f) with { Texture = Texture(9) });
        packet.Add(At(5f));
        using SpritePlanScratch scratch = new(new PlanningAllocator(), 1);

        SpritePlan plan = SpritePlanner.Plan(packet.Sprites, _view, 0, _batched, scratch, 0, packet.Retained);

        Assert.Equal([1u, 0u, 2u], plan.Order.ToArray());
        Assert.Equal(
            [
                new SpriteBatch(0, 0, other.Texture, other.Material, BatchKind.Retained),
                new SpriteBatch(1, 0, Texture(9), default, BatchKind.Retained),
                new SpriteBatch(0, 1, Texture(9), default, BatchKind.Sprites),
                Sprites(1, 2),
            ],
            plan.Batches.ToArray());
    }

    [Fact]
    public void RetainedDraw_SortsByOrderMaterialAndItsLayersMode()
    {
        // Layer 0 is Batched: draw 0 comes last by its order, and draw 1 behind both sprites by its material alone. Layer 1 is
        // a YSort layer: draw 2 is below the sprite.
        LayerSortMode[] modes = [LayerSortMode.Batched, LayerSortMode.YSort, .. _batched[2..]];
        using RetainedBatch2D batch = NewBatch(Square(0f, 0f, 1f));
        using FramePacket2D packet = new(new FramePacket2DOptions());
        var material = new MaterialHandle(4, 2);
        packet.AddRetained(batch, DrawAt(1f) with { Order = 1 });
        packet.Add(At(2f));
        packet.AddRetained(batch, DrawAt(3f) with { Material = material });
        packet.Add(At(4f));
        packet.AddRetained(batch, DrawAt(5f, 5f) with { Layer = new RenderLayer(1) });
        packet.Add(At(6f) with { Layer = new RenderLayer(1) });
        using SpritePlanScratch scratch = new(new PlanningAllocator(), 1);

        SpritePlan plan = SpritePlanner.Plan(packet.Sprites, _view, 0, modes, scratch, 0, packet.Retained);

        Assert.Equal([0u, 1u, 2u], plan.Order.ToArray());
        Assert.Equal([Sprites(0, 2), Retained(1) with { Material = material }, Retained(0), Sprites(2, 1), Retained(2)], plan.Batches.ToArray());
    }

    // The batch is a square of 2 units at (20, 20) in its own space, outside the view from (0, 0) to (10, 10): only the draw's
    // own transform brings it in.
    [Theory]
    [InlineData("moved in", true)]
    [InlineData("not moved", false)]
    [InlineData("touching the edge", false)]
    [InlineData("over the edge", true)]
    [InlineData("beside, whole pixels", true)]
    [InlineData("past the pixel beside, whole pixels", false)]
    [InlineData("its layer drawn", true)]
    [InlineData("its layer not drawn", false)]
    [InlineData("no instances", false)]
    [InlineData("no transform", false)]
    [InlineData("too large", false)]
    [InlineData("not finite", false)]
    public void Culling(string what, bool isKept)
    {
        using RetainedBatch2D batch = NewBatch(Square(20f, 20f, 2f));
        RetainedDraw2D draw = DrawAt(-15f, -15f) with { Layer = new RenderLayer(3) };
        ulong layers = 0;
        double pixelsPerUnit = 0;
        List<RetainedDraw2D> draws = [];
        switch (what)
        {
            case "moved in":
                break;
            case "not moved":
                draw = draw with { Transform = Matrix3x2.Identity };
                break;
            case "touching the edge":
                draw = draw with { Transform = Matrix3x2.CreateTranslation(-22f, -15f) };
                break;
            case "over the edge":
                draw = draw with { Transform = Matrix3x2.CreateTranslation(-21.875f, -15f) };
                break;
            case "beside, whole pixels":
                (draw, pixelsPerUnit) = (draw with { Transform = Matrix3x2.CreateTranslation(-15f, -22.125f) }, 4);
                break;
            case "past the pixel beside, whole pixels":
                (draw, pixelsPerUnit) = (draw with { Transform = Matrix3x2.CreateTranslation(-15f, -22.25f) }, 4);
                break;
            case "its layer drawn":
                layers = 1UL << 3;
                break;
            case "its layer not drawn":
                layers = ~(1UL << 3);
                break;
            case "no instances":
                batch.SetInstances([]);
                break;
            case "no transform":
                draw = new RetainedDraw2D { Texture = Texture(1), Layer = new RenderLayer(3) };
                break;
            case "too large":
                // From the view's edge to infinity.
                batch.SetInstance(0, Square(0f, 0f, 2f));
                draw = draw with { Transform = Matrix3x2.CreateScale(3e38f, 1f) };
                break;
            default:
                foreach (float value in (float[])[float.NaN, float.PositiveInfinity, float.NegativeInfinity])
                {
                    for (int field = 0; field < 6; field++)
                    {
                        Matrix3x2 transform = draw.Transform;
                        MemoryMarshal.Cast<Matrix3x2, float>(new Span<Matrix3x2>(ref transform))[field] = value;
                        draws.Add(draw with { Transform = transform });
                    }
                }

                break;
        }

        // A sprite on each side, on the same layer.
        using FramePacket2D packet = new(new FramePacket2DOptions());
        packet.Add(At(1f) with { Layer = new RenderLayer(3) });
        foreach (RetainedDraw2D each in draws.DefaultIfEmpty(draw))
        {
            packet.AddRetained(batch, each);
        }

        packet.Add(At(2f) with { Layer = new RenderLayer(3) });
        LayerSortMode[] modes = [.. Enumerable.Repeat(LayerSortMode.YSort, RenderLayer.Count)];
        using SpritePlanScratch scratch = new(new PlanningAllocator(), 1);

        SpritePlan plan = SpritePlanner.Plan(packet.Sprites, _view, pixelsPerUnit, modes, scratch, layers, packet.Retained);

        Assert.Equal(what == "its layer not drawn" ? 0 : 2, plan.Order.Length);
        Assert.Equal(isKept ? 1 : 0, plan.Batches.ToArray().Count(cut => cut.Kind == BatchKind.Retained));

        // Its bounds are read again in each plan.
        if (what == "moved in")
        {
            batch.SetInstance(0, Square(30f, 20f, 2f));
            Assert.Equal(1, SpritePlanner.Plan(packet.Sprites, _view, 0, modes, scratch, 0, packet.Retained).Batches.Length);
        }
    }

    [Theory]
    [InlineData("disposed", false)]
    [InlineData("disposed", true)]
    [InlineData("material", false)]
    [InlineData("material", true)]
    public void StaleDraws_Throw(string what, bool byPlanView)
    {
        // The second view's packet has the faulty draw behind a good one, on a layer the view doesn't draw.
        using RetainedBatch2D good = NewBatch(Square(0f, 0f, 1f));
        using RetainedBatch2D bad = NewBatch(Square(0f, 0f, 1f));
        using FramePacket2D first = new(new FramePacket2DOptions { Name = "Hud" });
        first.Add(At(1f));
        first.AddRetained(good, DrawAt(1f));
        using FramePacket2D second = new(new FramePacket2DOptions { Name = "Tiles" });
        second.Add(At(1f));
        second.AddRetained(good, DrawAt(1f));
        RenderView2D[] views = [View(first), View(second) with { Layers = 1 }];
        TargetSize[] sizes = [new(10, 10), new(10, 10)];
        using FramePlan plan = new(new PlanningAllocator(), 2, 10);
        RetainedDraw2D hidden = DrawAt(1f) with { Layer = new RenderLayer(5) };
        MaterialHandle stale = new(3, 1);
        second.AddRetained(bad, what == "material" && !byPlanView ? hidden with { Material = stale } : hidden);
        if (byPlanView)
        {
            plan.Plan(views, sizes, _batched);
            Assert.Equal((2, 2), (plan.Count, plan.InstanceCount));
            if (what == "material")
            {
                second.Clear();
                second.AddRetained(good, hidden);
                second.AddRetained(bad, hidden with { Material = stale });
            }
        }

        if (what == "disposed")
        {
            bad.Dispose();
            ObjectDisposedException e = Assert.Throws<ObjectDisposedException>(Prepare);
            Assert.Equal(typeof(RetainedBatch2D).FullName, e.ObjectName);
            Assert.Contains("views[1]: the batch of retained draw 1 of packet 'Tiles' is disposed.", e.Message, StringComparison.Ordinal);
        }
        else
        {
            StaleHandleException e = Assert.Throws<StaleHandleException>(Prepare);
            Assert.Contains($"views[1]: retained draw 1 of packet 'Tiles' has the stale material {stale}.", e.Message, StringComparison.Ordinal);
        }

        Assert.Equal((0, 0), (plan.Count, plan.InstanceCount));

        // Without the draw the views can be planned again. With a stale sprite too, that one is named.
        second.Clear();
        plan.Plan(views, sizes, _batched);
        Assert.Equal((2, 1), (plan.Count, plan.InstanceCount));
        second.AddRetained(good, hidden with { Material = stale });
        second.Add(At(1f) with { Material = stale });
        Assert.Contains("views[1]: entry 0 of packet", Assert.Throws<StaleHandleException>(() => plan.Plan(views, sizes, _batched)).Message, StringComparison.Ordinal);

        void Prepare()
        {
            if (byPlanView)
            {
                plan.PlanView(1, new TargetSize(20, 20));
            }
            else
            {
                plan.Plan(views, sizes, _batched);
            }
        }
    }

    [Fact]
    public void PlanView_AfterABatchBeforeItIsDisposed_Throws()
    {
        using RetainedBatch2D batch = NewBatch(Square(0f, 0f, 1f));
        using FramePacket2D first = new(new FramePacket2DOptions());
        first.AddRetained(batch, DrawAt(1f));
        using FramePacket2D second = new(new FramePacket2DOptions());
        using FramePlan plan = new(new PlanningAllocator(), 2, 10);
        plan.Plan([View(first), View(second)], [new(10, 10), new(10, 10)], _batched);
        batch.Dispose();

        ObjectDisposedException e = Assert.Throws<ObjectDisposedException>(() => plan.PlanView(1, new TargetSize(20, 20)));

        Assert.Equal((typeof(RetainedBatch2D).FullName, 0), (e.ObjectName, plan.Count));
    }

    [Fact]
    public void ManyDraws_TakeNoInstances()
    {
        // 200 draws on two layers in turn, 10 units apart, with one sprite among them: more batches than the plan has room for
        // at first, in a plan with room for one sprite.
        using RetainedBatch2D batch = NewBatch(Square(0f, 0f, 1f));
        using FramePacket2D packet = new(new FramePacket2DOptions());
        for (int i = 0; i < 200; i++)
        {
            if (i == 77)
            {
                packet.Add(At(5f));
            }

            packet.AddRetained(batch, DrawAt(10f * i) with { Layer = new RenderLayer(i % 2) });
        }

        using FramePlan plan = new(new PlanningAllocator(), 2, 1);
        RenderView2D[] views = [View(packet), View(packet) with { Layers = 2 }];

        plan.Plan(views, [new(2_000, 10), new(2_000, 10)], _batched);

        Assert.Equal((1, 1, 0), (plan.InstanceCount, plan[0].InstanceCount, plan[1].InstanceCount));
        SpriteBatch[] even = [.. Enumerable.Range(0, 100).Select(i => Retained(2 * i))];
        SpriteBatch[] odd = [.. Enumerable.Range(0, 100).Select(i => Retained((2 * i) + 1))];
        Assert.Equal([.. even[..39], Sprites(0, 1), .. even[39..], .. odd], plan.GetPlan(0).Batches.ToArray());
        Assert.Equal(odd, plan.GetPlan(1).Batches.ToArray());

        // With 95 pixels the first view shows ten draws, 0 to 9. The second view's batches move down.
        plan.PlanView(0, new TargetSize(95, 10));
        Assert.Equal([.. even[..5], Sprites(0, 1), .. odd[..5]], plan.GetPlan(0).Batches.ToArray());
        Assert.Equal(odd, plan.GetPlan(1).Batches.ToArray());
    }

    [Fact]
    public void Frames_DoNotAllocate()
    {
        HeapAllocator allocator = new();
        using RetainedBatch2D first = new(new RetainedBatch2DOptions { Capacity = 100 }, allocator);
        using RetainedBatch2D second = new(new RetainedBatch2DOptions { Capacity = 100 }, allocator);
        using FramePacket2D packet = new(new FramePacket2DOptions { Allocator = allocator });
        using FramePlan plan = new(allocator, 2, 1_000);
        RenderView2D[] views = [View(packet), View(packet) with { Order = -1, Layers = 2 }];
        Sprite2D[] instances = [.. Enumerable.Range(0, 100).Select(i => Square(i, i % 10, 1f))];
        RetainedBatch2D[] batches = [first, second];

        // The packet's room for 32 retained draws is managed memory: the warm-up makes it.
        long warm = Frames(batches, packet, plan, views, instances, 2);
        GC.Collect();
        long before = GC.GetAllocatedBytesForCurrentThread();

        long checksum = Frames(batches, packet, plan, views, instances, 1_000);

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0, allocated);
        Assert.True(checksum > warm && warm > 0);
    }

    // Each frame edits the batches, fills the packet with 40 sprites and 20 draws, and plans two views, one of them again.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static long Frames(
        RetainedBatch2D[] batches, FramePacket2D packet, FramePlan plan, RenderView2D[] views, Sprite2D[] instances, int frames)
    {
        long checksum = 0;
        for (int frame = 0; frame < frames; frame++)
        {
            batches[0].SetInstances(instances.AsSpan(frame % 50));
            batches[1].SetInstances(instances);
            batches[1].SetInstance(frame % 100, instances[0]);
            packet.Clear();
            for (int i = 0; i < 20; i++)
            {
                packet.Append(2).Fill(instances[i]);
                packet.AddRetained(batches[i % 2], new RetainedDraw2D
                {
                    Transform = Matrix3x2.CreateTranslation(i * 8f, 0f),
                    Texture = Texture((ulong)i % 3),
                    Layer = new RenderLayer(i % 2),
                });
            }

            plan.Plan(views, [new(100, 100), new(100, 100)], _batched);
            plan.PlanView(1, new TargetSize(50 + (frame % 50), 100));
            checksum += plan.InstanceCount + plan.GetPlan(0).Batches.Length + plan.GetPlan(1).Batches.Length + packet.RetainedCount;
        }

        return checksum;
    }

    private static RetainedBatch2D NewBatch(params ReadOnlySpan<Sprite2D> instances)
    {
        RetainedBatch2D batch = new(new RetainedBatch2DOptions { Capacity = 4 }, new HeapAllocator());
        batch.SetInstances(instances);
        return batch;
    }

    private static Sprite2D Square(float x, float y, float size) =>
        new() { Transform = Matrix3x2.Identity, Quad = new Rect2D(x, y, size, size) };

    // A unit square with its left top at (x, 0) and texture 1.
    private static Sprite2D At(float x) =>
        new() { Transform = Matrix3x2.CreateTranslation(x, 0f), Quad = new Rect2D(0f, 0f, 1f, 1f), Texture = Texture(1) };

    private static RetainedDraw2D DrawAt(float x, float y = 0f) =>
        new() { Transform = Matrix3x2.CreateTranslation(x, y), Texture = Texture(1) };

    private static SpriteBatch Sprites(int first, int count) => new(first, count, Texture(1), default, BatchKind.Sprites);

    private static SpriteBatch Retained(int index) => new(index, 0, Texture(1), default, BatchKind.Retained);

    private static TextureViewHandle Texture(ulong value) => Unsafe.BitCast<ulong, TextureViewHandle>(value);

    // A view of the whole target at one pixel per unit, from the origin.
    private static RenderView2D View(FramePacket2D packet) =>
        new() { Camera = Camera2D.Default, Target = RenderTarget2D.Swapchain(Unsafe.BitCast<ulong, SwapchainHandle>(1)), Packet = packet };

    private static int Next(PCG pcg, int count) => Gen.Int[0, count - 1].Generate(pcg, null, out _);
}
