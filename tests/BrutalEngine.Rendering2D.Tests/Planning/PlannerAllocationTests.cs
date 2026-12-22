using System;
using System.Numerics;
using System.Runtime.CompilerServices;
using BrutalEngine.Core.Memory;
using BrutalEngine.Graphics;
using BrutalEngine.Rendering2D.Internal.Planning;
using Xunit;

namespace BrutalEngine.Rendering2D.Tests.Planning;

public sealed class PlannerAllocationTests
{
    private static readonly Rect2D _view = new(0f, 0f, 100f, 100f);

    [Fact]
    public void Plan100k_DoesNotAllocate()
    {
        var modes = new LayerSortMode[RenderLayer.Count];
        (modes[1], modes[2]) = (LayerSortMode.YSort, LayerSortMode.Submission);
        Sprite2D[] sprites = Sprites(100_000);
        byte[] instances = new byte[sprites.Length * SpriteInstance.Size];

        // Warm-up: the same calls once on another scratch. The measured scratch starts with room for one entry, so all of
        // its growth is inside the window: the entries, both slot tables and the batches.
        HeapAllocator allocator = new();
        long warm = Frames(new SpritePlanScratch(allocator, 1), sprites, modes, instances);
        SpritePlanScratch scratch = new(allocator, 1);
        GC.Collect();
        long before = GC.GetAllocatedBytesForCurrentThread();

        long checksum = Frames(scratch, sprites, modes, instances);

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0, allocated);
        Assert.Equal(warm, checksum);
        Assert.NotEqual(0, checksum);
    }

    [Fact]
    public void Scratch_FreesEverything()
    {
        PlanningAllocator allocator = new();
        SpritePlanScratch scratch = new(allocator, 1);
        Sprite2D[] sprites = Sprites(1_000);
        var modes = new LayerSortMode[RenderLayer.Count];

        Assert.InRange(SpritePlanner.Plan(sprites, _view, 0, modes, scratch).Batches.Length, SpritePlanScratch.InitialBatchCapacity + 1, 1_000);

        // The entries, the counters, the two tables and the batches; every block they grew out of is already freed.
        Assert.Equal(5, allocator.LiveAllocations);
        scratch.Dispose();
        allocator.ThrowIfLeaks();

        // An empty packet needs no room, and the disposed scratch is still refused.
        Assert.Throws<ObjectDisposedException>(() => SpritePlanner.Plan([], _view, 0, modes, scratch).Order.Length);
    }

    // Three frames of two views each, the second pixel-perfect, planned and written, then Dispose.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static long Frames(SpritePlanScratch scratch, Sprite2D[] sprites, LayerSortMode[] modes, Span<byte> instances)
    {
        long checksum = 0;
        for (int frame = 0; frame < 3; frame++)
        {
            scratch.BeginFrame();
            for (int view = 0; view < 2; view++)
            {
                SpritePlan plan = SpritePlanner.Plan(sprites, _view, view == 0 ? 0.0 : 4.0, modes, scratch);
                plan.WriteInstances(instances);
                foreach (SpriteBatch batch in plan.Batches)
                {
                    // The second byte of the batch's first instance's y.
                    checksum += ((long)batch.FirstInstance * plan.Order[batch.FirstInstance]) + instances[(batch.FirstInstance * SpriteInstance.Size) + 21];
                }
            }
        }

        scratch.Dispose();
        return checksum;
    }

    // Flipped, turned and scaled sprites over 4 layers, 300 textures and 200 materials. Half are outside the view, and one
    // in 64 has a NaN.
    private static Sprite2D[] Sprites(int count)
    {
        var sprites = new Sprite2D[count];
        for (int i = 0; i < count; i++)
        {
            uint random = unchecked((uint)i * 2_654_435_761u) >> 4;
            sprites[i].Transform = Matrix3x2.CreateRotation(i) * Matrix3x2.CreateTranslation(i % 200, random % 64 == 0 ? float.NaN : random % 100);
            sprites[i].Quad = new Rect2D(-1f, -1f, 2f, 2f);
            sprites[i].Flags = (SpriteFlags)(random % 4);
            sprites[i].Layer = new RenderLayer((int)(random % 4));
            sprites[i].Order = (short)(random >> 12);
            sprites[i].Texture = Unsafe.BitCast<ulong, TextureViewHandle>(random % 300);
            sprites[i].Material = new MaterialHandle((ushort)(random % 200), 0);
        }

        return sprites;
    }
}
