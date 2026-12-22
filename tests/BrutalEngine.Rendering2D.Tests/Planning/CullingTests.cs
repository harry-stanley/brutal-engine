using System;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using BrutalEngine.Rendering2D.Internal.Planning;
using Xunit;

namespace BrutalEngine.Rendering2D.Tests.Planning;

public sealed class CullingTests
{
    private const double VirtualPixelsPerUnit = 4.0;

    // x from 10 to 40, y from 20 to 60.
    private static readonly Rect2D _view = new(10f, 20f, 30f, 40f);

    // Each side of the view: its edge, and the direction into the view.
    public static TheoryData<string, float, int> Sides => new()
    {
        { "left", 10f, 1 },
        { "right", 40f, -1 },
        { "top", 20f, 1 },
        { "bottom", 60f, -1 },
    };

    [Theory]
    [MemberData(nameof(Sides))]
    public void Edges_OneUlp(string side, float edge, int inwards)
    {
        float outside = inwards > 0 ? float.BitDecrement(edge) : float.BitIncrement(edge);
        float inside = inwards > 0 ? float.BitIncrement(edge) : float.BitDecrement(edge);

        Assert.False(Keeps(Beside(side, outside), _view));
        Assert.False(Keeps(Beside(side, edge), _view));
        Assert.True(Keeps(Beside(side, inside), _view));
    }

    [Theory]
    [MemberData(nameof(Sides))]
    public void PixelPerfect_OneVirtualPixelMoreOnEachSide(string side, float edge, int inwards)
    {
        // A virtual pixel is a quarter of a unit. Half a pixel outside, snapping can bring the sprite into the view.
        Sprite2D half = Beside(side, edge - (inwards * 0.125f));
        Assert.True(Keeps(half, _view, VirtualPixelsPerUnit));
        Assert.False(Keeps(half, _view));

        // A whole pixel outside it only touches the larger bounds; a 64th of a pixel closer it overlaps them.
        Assert.False(Keeps(Beside(side, edge - (inwards * 0.25f)), _view, VirtualPixelsPerUnit));
        Assert.True(Keeps(Beside(side, edge - (inwards * (0.25f - (0.25f / 64f)))), _view, VirtualPixelsPerUnit));
    }

    [Theory]
    [InlineData(0UL, new uint[] { 0, 1, 3 })]
    [InlineData(1UL << 63, new uint[] { 0, 3 })]
    [InlineData(~(1UL << 63), new uint[] { 1 })]
    [InlineData(1UL << 62, new uint[0])]
    public void Layers_KeepTheirEntries(ulong layers, uint[] expected)
    {
        // Entry 2 is on a layer of the mask and outside the view.
        Sprite2D[] sprites = [Beside("left", 11f), Beside("left", 11f), Beside("left", 9f), Beside("left", 11f)];
        (sprites[0].Layer, sprites[2].Layer, sprites[3].Layer) = (new RenderLayer(63), new RenderLayer(63), new RenderLayer(63));
        using SpritePlanScratch scratch = new(new PlanningAllocator(), 1);

        Assert.Equal(expected, SpritePlanner.Cull(sprites, _view, 0, scratch, layers).ToArray());
    }

    [Fact]
    public void Rotated_AabbOverlapKept()
    {
        // Turned by 45 degrees and scaled by sqrt(2), the unit square's corners are (0, 0), (1, 1), (-1, 1) and (0, 2). The
        // first view lies in the empty corner of their bounds, beyond the edge from (1, 1) to (0, 2); the second beside them.
        Sprite2D diamond = Entry(new Rect2D(0f, 0f, 1f, 1f), new Matrix3x2(1f, 1f, -1f, 1f, 0f, 0f));
        Assert.True(Keeps(diamond, new Rect2D(0.75f, 1.75f, 1f, 1f)));
        Assert.False(Keeps(diamond, new Rect2D(1f, 1.75f, 1f, 1f)));

        // A 10 by 1 bar turned by 90 degrees clockwise covers x from -1 to 0 and y from 0 to 10, and with the scale of 2
        // x from -2 to 0 and y from 0 to 20.
        Sprite2D bar = Entry(new Rect2D(0f, 0f, 10f, 1f), new Matrix3x2(0f, 2f, -2f, 0f, 0f, 0f));
        Assert.True(Keeps(bar, new Rect2D(-3f, 18f, 1.5f, 1f)));
        Assert.False(Keeps(bar, new Rect2D(5f, 0f, 1f, 1f)));
    }

    [Theory]
    // Which way the 4 by 5 quad, 2 right of and 3 below its pivot, ends up from the pivot.
    [InlineData(SpriteFlags.None, 1, 1)]
    [InlineData(SpriteFlags.FlipX, -1, 1)]
    [InlineData(SpriteFlags.FlipY, 1, -1)]
    [InlineData(SpriteFlags.FlipX | SpriteFlags.FlipY, -1, -1)]
    public void Flips_MirrorTheQuadAboutThePivot(SpriteFlags flags, int x, int y)
    {
        Sprite2D sprite = Entry(new Rect2D(2f, 3f, 4f, 5f), Matrix3x2.CreateTranslation(100f, 200f));
        sprite.Flags = flags;

        // The quad's middle is (4, 5.5) from the pivot, and its far corner (6, 8).
        foreach ((int sideX, int sideY) in new[] { (1, 1), (-1, 1), (1, -1), (-1, -1) })
        {
            Assert.Equal((sideX, sideY) == (x, y), Keeps(sprite, Around(100f + (sideX * 4f), 200f + (sideY * 5.5f))));
        }

        Assert.True(Keeps(sprite, Around(100f + (x * 6.25f), 200f + (y * 8.25f))));
        Assert.False(Keeps(sprite, Around(100f + (x * 6.5f), 200f + (y * 5.5f))));
        Assert.False(Keeps(sprite, Around(100f + (x * 4f), 200f + (y * 8.5f))));
    }

    [Theory]
    // By the field's offset in the entry: the transform's six floats from 0 and the quad's four from 48.
    [InlineData(0)] // M11
    [InlineData(4)] // M12
    [InlineData(8)] // M21
    [InlineData(12)] // M22
    [InlineData(16)] // M31
    [InlineData(20)] // M32
    [InlineData(48)] // X
    [InlineData(52)] // Y
    [InlineData(56)] // Width
    [InlineData(60)] // Height
    public void NaN_Culled(int offset)
    {
        AssertCulledWith(offset, float.NaN);
        AssertCulledWith(offset, float.PositiveInfinity);
        AssertCulledWith(offset, float.NegativeInfinity);
    }

    [Theory]
    // On both axes, with the quad from -1 to 4 on each: 1.5e38 puts the near edge at -1.5e38 and the far one past the
    // largest float, 3.4e38; -1.5e38 the other way round; at 0.8e38 both edges are finite and only their distance isn't.
    [InlineData(1.5e38f)]
    [InlineData(-1.5e38f)]
    [InlineData(0.8e38f)]
    public void Overflow_Culled(float scale)
    {
        AssertCulledWith(0, scale);
        AssertCulledWith(12, scale);
    }

    [Theory]
    [InlineData(0f, 0f)]
    [InlineData(30f, 0f)]
    [InlineData(0f, 40f)]
    [InlineData(-30f, 40f)]
    public void EmptyView_CullsEverything(float width, float height)
    {
        // The sprite covers every one of these views and a virtual pixel around them.
        Sprite2D sprite = Entry(new Rect2D(-100f, -100f, 200f, 200f), Matrix3x2.Identity);
        Rect2D view = new(10f, 20f, width, height);

        Assert.False(Keeps(sprite, view));
        Assert.False(Keeps(sprite, view, VirtualPixelsPerUnit));
        Assert.True(Keeps(sprite, _view, VirtualPixelsPerUnit));
    }

    [Fact]
    public void Cull_KeptIndices_InPacketOrder()
    {
        // 100 entries, every third outside the view, in a scratch with room for one.
        Sprite2D[] sprites = [.. Enumerable.Range(0, 100).Select(i => Beside("right", i % 3 == 0 ? 50f : 30f))];
        using SpritePlanScratch scratch = new(new PlanningAllocator(), 1);

        uint[] kept = [.. SpritePlanner.Cull(sprites, _view, 0, scratch)];

        Assert.Equal(Enumerable.Range(0, 100).Where(i => i % 3 != 0).Select(i => (uint)i), kept);
        Assert.Equal(kept, scratch.Indices[..kept.Length].ToArray());
        Assert.Equal(128, scratch.Capacity);

        // Nothing kept, and nothing to keep.
        Assert.True(SpritePlanner.Cull([sprites[0], sprites[3]], _view, 0, scratch).IsEmpty);
        Assert.True(SpritePlanner.Cull([], _view, 0, scratch).IsEmpty);
    }

    [Fact]
    public void Cull_GrowthFails_LeavesTheScratchAsItWas()
    {
        PlanningAllocator allocator = new();
        using SpritePlanScratch scratch = new(allocator, 2);
        scratch.Indices.Fill(7);
        allocator.FailAfter = 0;

        // Room is made for every entry of the packet, before the first index is written.
        Assert.Throws<InsufficientMemoryException>(
            () => SpritePlanner.Cull([Beside("right", 30f), Beside("right", 50f), Beside("right", 50f)], _view, 0, scratch).Length);

        Assert.Equal(2, scratch.Capacity);
        Assert.Equal([7u, 7u], scratch.Indices.ToArray());
    }

    // The control entry fills the view; one field makes it culled, whatever the mode.
    private static void AssertCulledWith(int offset, float value)
    {
        Sprite2D sprite = Entry(new Rect2D(-1f, -1f, 5f, 5f), new Matrix3x2(10f, 0f, 0f, 10f, 20f, 30f));
        Assert.True(Keeps(sprite, _view));

        MemoryMarshal.Write(MemoryMarshal.AsBytes(new Span<Sprite2D>(ref sprite))[offset..], value);

        Assert.False(Keeps(sprite, _view));
        Assert.False(Keeps(sprite, _view, VirtualPixelsPerUnit));
    }

    // A unit square beyond one side of the view, its near side at the given coordinate and in the view's middle otherwise.
    // Its near side is at the pivot, so the translation alone places it, and the coordinates here are exact.
    private static Sprite2D Beside(string side, float near) => side switch
    {
        "left" => Entry(new Rect2D(-1f, 0f, 1f, 1f), Matrix3x2.CreateTranslation(near, 40f)),
        "right" => Entry(new Rect2D(0f, 0f, 1f, 1f), Matrix3x2.CreateTranslation(near, 40f)),
        "top" => Entry(new Rect2D(0f, -1f, 1f, 1f), Matrix3x2.CreateTranslation(25f, near)),
        _ => Entry(new Rect2D(0f, 0f, 1f, 1f), Matrix3x2.CreateTranslation(25f, near)),
    };

    private static Sprite2D Entry(Rect2D quad, Matrix3x2 transform) => new() { Quad = quad, Transform = transform };

    // A view of one unit by one around a point.
    private static Rect2D Around(float x, float y) => new(x - 0.5f, y - 0.5f, 1f, 1f);

    private static bool Keeps(in Sprite2D sprite, in Rect2D view, double pixelsPerUnit = 0)
    {
        using SpritePlanScratch scratch = new(new PlanningAllocator(), 1);
        return SpritePlanner.Cull([sprite], view, pixelsPerUnit, scratch).Length == 1;
    }
}
