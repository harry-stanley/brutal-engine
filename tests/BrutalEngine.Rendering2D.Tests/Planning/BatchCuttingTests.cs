using System;
using System.Linq;
using System.Numerics;
using System.Runtime.CompilerServices;
using BrutalEngine.Graphics;
using BrutalEngine.Rendering2D.Internal.Planning;
using Xunit;

namespace BrutalEngine.Rendering2D.Tests.Planning;

public sealed class BatchCuttingTests
{
    private static readonly Rect2D _view = new(0f, 0f, 100f, 100f);

    [Fact]
    public void BreaksOnTextureAndMaterial()
    {
        // In packet order. The second texture and the second material differ from the first in the generation only, and the
        // null texture and the built-in material are values like any other.
        TextureViewHandle first = Texture(0x1_0000_0001);
        TextureViewHandle second = Texture(0x2_0000_0001);
        MaterialHandle builtIn = default;
        MaterialHandle custom = new(0, 1);
        Sprite2D[] sprites =
        [
            Entry(first, builtIn), Entry(first, builtIn), Entry(first, builtIn),
            Entry(second, builtIn),
            Entry(second, custom), Entry(second, custom),
            Entry(first, custom),
            Entry(default, custom), Entry(default, custom),
            Entry(default, builtIn),
        ];
        using SpritePlanScratch scratch = new(new PlanningAllocator(), 1);

        SpritePlan plan = SpritePlanner.Plan(sprites, _view, 0, Modes(LayerSortMode.Submission), scratch);

        Assert.Equal(Enumerable.Range(0, 10).Select(i => (uint)i), plan.Order.ToArray());
        Assert.Equal(
            [
                new SpriteBatch(0, 3, first, builtIn, BatchKind.Sprites),
                new SpriteBatch(3, 1, second, builtIn, BatchKind.Sprites),
                new SpriteBatch(4, 2, second, custom, BatchKind.Sprites),
                new SpriteBatch(6, 1, first, custom, BatchKind.Sprites),
                new SpriteBatch(7, 2, default, custom, BatchKind.Sprites),
                new SpriteBatch(9, 1, default, builtIn, BatchKind.Sprites),
            ],
            plan.Batches.ToArray());
    }

    [Fact]
    public void LayerChangeAlone_NoBreak()
    {
        // Three layers with three sort modes, and every order, flip, colour and position its own.
        LayerSortMode[] modes = Modes(LayerSortMode.Batched);
        (modes[1], modes[2]) = (LayerSortMode.YSort, LayerSortMode.Submission);
        var sprites = new Sprite2D[9];
        for (int i = 0; i < sprites.Length; i++)
        {
            sprites[i] = Entry(Texture(5), new MaterialHandle(3, 1));
            sprites[i].Layer = new RenderLayer(2 - (i % 3));
            sprites[i].Order = (short)-i;
            sprites[i].Transform.M32 = 50f + i;
            sprites[i].Flags = (SpriteFlags)(i % 4);
            sprites[i].Color = (uint)i;
        }

        using SpritePlanScratch scratch = new(new PlanningAllocator(), 9);

        SpritePlan plan = SpritePlanner.Plan(sprites, _view, 0, modes, scratch);

        // Layer 0 holds entries 2, 5 and 8, layer 1 entries 1, 4 and 7, layer 2 the rest; the largest index comes first.
        Assert.Equal([8u, 5u, 2u, 7u, 4u, 1u, 6u, 3u, 0u], plan.Order.ToArray());
        Assert.Equal([new SpriteBatch(0, 9, Texture(5), new MaterialHandle(3, 1), BatchKind.Sprites)], plan.Batches.ToArray());
    }

    [Fact]
    public void SharedSlot_BreaksOnRealTexture()
    {
        // 65,535 textures and as many materials take every slot of their own. The last five entries' textures and materials
        // are new, so all share the last slots and have equal keys: only the handles tell their batches apart, first by the
        // texture, then by the material.
        const int Own = SlotTable.SharedSlot;
        var sprites = new Sprite2D[Own + 5];
        for (int i = 0; i < Own; i++)
        {
            sprites[i] = Entry(Texture((ulong)i), Material(i));
        }

        (int Texture, int Material)[] shared = [(Own, Own), (Own, Own), (Own + 1, Own), (Own + 1, Own + 1), (Own, Own)];
        for (int i = 0; i < shared.Length; i++)
        {
            sprites[Own + i] = Entry(Texture((ulong)shared[i].Texture), Material(shared[i].Material));
        }

        using SpritePlanScratch scratch = new(new PlanningAllocator(), 1);

        SpritePlan plan = SpritePlanner.Plan(sprites, _view, 0, Modes(LayerSortMode.Batched), scratch);

        // Slots follow the packet, so the order does too. One batch per entry, but for the two equal neighbours: the batch
        // list has grown from 64 to over 65,000, and every batch is checked.
        SpriteBatch[] expected =
        [
            .. Enumerable.Range(0, Own).Select(i => new SpriteBatch(i, 1, Texture((ulong)i), Material(i), BatchKind.Sprites)),
            new SpriteBatch(Own, 2, Texture(Own), Material(Own), BatchKind.Sprites),
            new SpriteBatch(Own + 2, 1, Texture(Own + 1), Material(Own), BatchKind.Sprites),
            new SpriteBatch(Own + 3, 1, Texture(Own + 1), Material(Own + 1), BatchKind.Sprites),
            new SpriteBatch(Own + 4, 1, Texture(Own), Material(Own), BatchKind.Sprites),
        ];
        Assert.True(plan.Batches.SequenceEqual(expected));
    }

    [Fact]
    public void Plan_CulledEntries_LeaveNoGapOrBreak()
    {
        // Entry 1 is outside the view, so the entries around it are one batch.
        Sprite2D[] sprites = [Entry(Texture(1), default), Entry(Texture(2), default), Entry(Texture(1), default)];
        sprites[1].Transform.M31 = 200f;
        using SpritePlanScratch scratch = new(new PlanningAllocator(), 3);

        SpritePlan plan = SpritePlanner.Plan(sprites, _view, 0, Modes(LayerSortMode.Submission), scratch);

        Assert.Equal([0u, 2u], plan.Order.ToArray());
        Assert.Equal([new SpriteBatch(0, 2, Texture(1), default, BatchKind.Sprites)], plan.Batches.ToArray());
    }

    [Fact]
    public void Plan_PixelsPerUnit_ReachTheCulling()
    {
        // Half a virtual pixel left of the view, at 4 pixels per unit.
        Sprite2D sprite = Entry(Texture(1), default);
        sprite.Transform.M31 = -1.125f;
        using SpritePlanScratch scratch = new(new PlanningAllocator(), 1);

        Assert.Equal(1, SpritePlanner.Plan([sprite], _view, 4, Modes(LayerSortMode.Batched), scratch).Order.Length);
        Assert.Equal(0, SpritePlanner.Plan([sprite], _view, 0, Modes(LayerSortMode.Batched), scratch).Order.Length);
    }

    [Fact]
    public void TwoPlans_OneScratch_TheSecondReplacesTheFirst()
    {
        Sprite2D[] sprites = [Entry(Texture(1), default), Entry(Texture(2), default), Entry(Texture(3), default)];
        LayerSortMode[] modes = Modes(LayerSortMode.Batched);
        using SpritePlanScratch scratch = new(new PlanningAllocator(), 1);
        Assert.Equal(3, SpritePlanner.Plan(sprites, _view, 0, modes, scratch).Batches.Length);

        SpritePlan second = SpritePlanner.Plan(sprites.AsSpan(1, 1), _view, 0, modes, scratch);

        Assert.Equal([0u], second.Order.ToArray());
        Assert.Equal([new SpriteBatch(0, 1, Texture(2), default, BatchKind.Sprites)], second.Batches.ToArray());

        // A view that keeps nothing, then an empty packet, after a plan that had batches.
        foreach (int count in new[] { 3, 0 })
        {
            SpritePlan nothing = SpritePlanner.Plan(sprites.AsSpan(0, count), default, 0, modes, scratch);
            Assert.True(nothing.Order.IsEmpty && nothing.Batches.IsEmpty);
        }
    }

    [Fact]
    public void Plan_BatchGrowthFails_ThrowsAndCanPlanAgain()
    {
        PlanningAllocator allocator = new();
        using SpritePlanScratch scratch = new(allocator, 100);
        Sprite2D[] sprites = [.. Enumerable.Range(0, 65).Select(i => Entry(Texture((ulong)i), default))];
        LayerSortMode[] modes = Modes(LayerSortMode.Batched);
        allocator.FailAfter = 0;

        Assert.Throws<InsufficientMemoryException>(() => SpritePlanner.Plan(sprites, _view, 0, modes, scratch).Batches.Length);

        // The failure is over: the same plan now works.
        Assert.Equal(sprites.Select(s => s.Texture), SpritePlanner.Plan(sprites, _view, 0, modes, scratch).Batches.ToArray().Select(b => b.Texture));
    }

    [Fact]
    public void Plan_InvalidModes_Throw()
    {
        using SpritePlanScratch scratch = new(new PlanningAllocator(), 1);
        Sprite2D[] sprites = [Entry(Texture(1), default)];

        Assert.Equal("layerModes", Assert.Throws<ArgumentException>(() => SpritePlanner.Plan(sprites, _view, 0, new LayerSortMode[63], scratch).Order.Length).ParamName);
        Assert.Throws<ArgumentOutOfRangeException>(() => SpritePlanner.Plan(sprites, _view, 0, Modes((LayerSortMode)3), scratch).Order.Length);
    }

    // A unit quad in the middle of the view.
    private static Sprite2D Entry(TextureViewHandle texture, MaterialHandle material) => new()
    {
        Transform = Matrix3x2.CreateTranslation(50f, 50f),
        Quad = new Rect2D(0f, 0f, 1f, 1f),
        Texture = texture,
        Material = material,
    };

    private static LayerSortMode[] Modes(LayerSortMode mode) => [.. Enumerable.Repeat(mode, RenderLayer.Count)];

    private static TextureViewHandle Texture(ulong value) => Unsafe.BitCast<ulong, TextureViewHandle>(value);

    private static MaterialHandle Material(int value) => Unsafe.BitCast<int, MaterialHandle>(value);
}
