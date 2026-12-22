using System;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using BrutalEngine.Rendering2D.Internal.Planning;
using Xunit;

namespace BrutalEngine.Rendering2D.Tests.Planning;

public sealed class InstanceWriterTests
{
    private const int InstanceBytes = 48;
    private const byte Untouched = 0xEE;

    private static readonly Rect2D _everything = new(-1e9f, -1e9f, 2e9f, 2e9f);
    private static readonly LayerSortMode[] _modes = new LayerSortMode[RenderLayer.Count];

    [Fact]
    public void HandWorked_48Bytes()
    {
        // Section 4's table by hand. The quad runs from (-3, -5) to (5, 11) around the pivot. Q * F maps the unit square
        // onto it and mirrors both axes: x' = -(-3 + 8x) = 3 - 8x and y' = -(-5 + 16y) = 5 - 16y. The transform then gives
        //   row 0 = -8 * (2, 0.5) = (-16, -4)
        //   row 1 = -16 * (-1, 4) = (16, -64)
        //   row 2 = 3 * (2, 0.5) + 5 * (-1, 4) + (100, 50) = (101, 71.5)
        // The texture coordinates are (0.125, 0.25) and (0.125 + 0.5, 0.25 + 0.0625). No two of the twelve values are equal.
        Sprite2D sprite = new()
        {
            Transform = new Matrix3x2(2f, 0.5f, -1f, 4f, 100f, 50f),
            Quad = new Rect2D(-3f, -5f, 8f, 16f),
            Flags = SpriteFlags.FlipX | SpriteFlags.FlipY,
            Uv = new Rect2D(0.125f, 0.25f, 0.5f, 0.0625f),
            Color = 0x1122_3344,
            MaterialData = 0xA1B2_C3D4,
        };
        byte[] expected =
        [
            0x00, 0x00, 0x80, 0xC1, // offset 0, row 0 x: -16 is 0xC180_0000
            0x00, 0x00, 0x80, 0xC0, // 4, row 0 y: -4 is 0xC080_0000
            0x00, 0x00, 0x80, 0x41, // 8, row 1 x: 16 is 0x4180_0000
            0x00, 0x00, 0x80, 0xC2, // 12, row 1 y: -64 is 0xC280_0000
            0x00, 0x00, 0xCA, 0x42, // 16, row 2 x: 101 is 0x42CA_0000
            0x00, 0x00, 0x8F, 0x42, // 20, row 2 y: 71.5 is 0x428F_0000
            0x00, 0x00, 0x00, 0x3E, // 24, U0: 0.125 is 0x3E00_0000
            0x00, 0x00, 0x80, 0x3E, // 28, V0: 0.25 is 0x3E80_0000
            0x00, 0x00, 0x20, 0x3F, // 32, U1: 0.625 is 0x3F20_0000
            0x00, 0x00, 0xA0, 0x3E, // 36, V1: 0.3125 is 0x3EA0_0000
            0x44, 0x33, 0x22, 0x11, // 40, the colour 0xRRGGBBAA as A, B, G, R
            0xD4, 0xC3, 0xB2, 0xA1, // 44, the material's word
        ];

        // Written at an odd address, and one byte more on each side stays as it was.
        byte[] destination = [.. Enumerable.Repeat(Untouched, InstanceBytes + 2)];
        using SpritePlanScratch scratch = new(new PlanningAllocator(), 1);
        SpritePlanner.Plan([sprite], _everything, 0, _modes, scratch).WriteInstances(destination.AsSpan(1));

        Assert.Equal([Untouched, .. expected, Untouched], destination);
    }

    [Theory]
    // The 4 by 5 quad starts at (2, 3) from its pivot, and the transform turns by 90 degrees clockwise, (x, y) to (-y, x),
    // scales by 2 and moves by (10, 20). By hand: rows 0 and 1 are 4 * (0, 2) and 5 * (-2, 0), negated by their flip, and
    // row 2 is the corner (2, 3), (-2, 3) or (2, -3) transformed.
    [InlineData(SpriteFlags.None, 8f, -10f, 4f, 24f)]
    [InlineData(SpriteFlags.FlipX, -8f, -10f, 4f, 16f)]
    [InlineData(SpriteFlags.FlipY, 8f, 10f, 16f, 24f)]
    public void Flips_NegateTheirRowAndMoveTheCorner(SpriteFlags flags, float row0Y, float row1X, float row2X, float row2Y)
    {
        Sprite2D sprite = new()
        {
            Transform = new Matrix3x2(0f, 2f, -2f, 0f, 10f, 20f),
            Quad = new Rect2D(2f, 3f, 4f, 5f),
            Uv = new Rect2D(0.25f, 0.5f, 0.125f, 0.375f),
            Flags = flags,
        };

        // The texture coordinates are the same for every flip.
        Assert.Equal([0f, row0Y, row1X, 0f, row2X, row2Y, 0.25f, 0.5f, 0.375f, 0.875f], Write(sprite, 0));
    }

    [Theory]
    // The quad's corner in world units and where it snaps to at 4 virtual pixels per unit.
    [InlineData(0.125f, 0.25f)] // 0.5 pixels: a half goes away from zero
    [InlineData(-0.125f, -0.25f)]
    [InlineData(0.625f, 0.75f)] // 2.5 pixels: rounding halves to even would give 2
    [InlineData(-0.625f, -0.75f)]
    [InlineData(0.1875f, 0.25f)] // 0.75 pixels: not towards zero
    [InlineData(-0.0625f, 0f)] // -0.25 pixels: not always outwards
    [InlineData(1.5f, 1.5f)] // on the grid already
    public void PixelPerfect_SnapsTranslation(float corner, float snapped)
    {
        // y runs the other way. The pivot isn't on the grid when the corner is, and the size isn't a whole number of pixels.
        float[] instance = Write(CornerAt(corner, -corner), 4);

        Assert.Equal([3.3f, 0f, 0f, 4.7f, snapped, -snapped], instance[..6]);
    }

    [Theory]
    [InlineData(0.125f)]
    [InlineData(-0.625f)]
    [InlineData(1.5f)]
    public void OtherModes_NoSnap(float corner)
    {
        float[] instance = Write(CornerAt(corner, -corner), 0);

        Assert.Equal([3.3f, 0f, 0f, 4.7f, corner, -corner], instance[..6]);
    }

    [Fact]
    public void Translation_RoundedToFloatOnce()
    {
        // 4,097 * 4,097 + 1 is 16,785,410, a float; the product alone isn't one and would round to 16,785,408.
        Sprite2D sprite = new()
        {
            Transform = new Matrix3x2(4097f, 0f, 0f, 4097f, 1f, 1f),
            Quad = new Rect2D(4097f, 4097f, 1f, 1f),
        };
        Assert.Equal([16_785_410f, 16_785_410f], Write(sprite, 0)[4..6]);

        // At half a pixel per unit, 16,777,217 is pixel 8,388,608.5 and snaps to 16,777,218. Rounded to float before the
        // snapping it would be 16,777,216.
        sprite.Transform = Matrix3x2.CreateTranslation(16_777_216f, 16_777_216f);
        sprite.Quad = new Rect2D(1f, 1f, 1f, 1f);
        Assert.Equal([16_777_218f, 16_777_218f], Write(sprite, 0.5)[4..6]);
    }

    [Fact]
    public void WriteInstances_InDrawOrder_OnlyTheInstances()
    {
        // Entry 1 is culled, and the orders put the other three in the order 3, 0, 2.
        var sprites = new Sprite2D[4];
        for (int i = 0; i < sprites.Length; i++)
        {
            sprites[i] = CornerAt(i, i);
            sprites[i].MaterialData = (uint)i;
        }

        (sprites[0].Order, sprites[2].Order, sprites[3].Order) = (1, 2, -5);
        sprites[1].Transform.M31 = float.NaN;
        using SpritePlanScratch scratch = new(new PlanningAllocator(), 1);
        SpritePlan plan = SpritePlanner.Plan(sprites, _everything, 0, _modes, scratch);
        uint[] destination = [.. Enumerable.Repeat(7u, (4 * InstanceBytes / sizeof(uint)) + 1)];

        plan.WriteInstances(MemoryMarshal.AsBytes(destination.AsSpan()));

        // Word 11 of an instance is the material's; words 4 and 5 are row 2. Past the third instance nothing changed.
        Assert.Equal([3u, 0u, 2u], new[] { destination[11], destination[23], destination[35] });
        Assert.Equal([3f, 0f, 2f], new[] { destination[4], destination[16], destination[28] }.Select(BitConverter.UInt32BitsToSingle));
        Assert.All(destination[36..], word => Assert.Equal(7u, word));

        // The scratch's next plan, of one entry, writes one instance.
        SpritePlanner.Plan(sprites.AsSpan(2, 1), _everything, 0, _modes, scratch).WriteInstances(MemoryMarshal.AsBytes(destination.AsSpan()));
        Assert.Equal([2u, 0u, 2u], new[] { destination[11], destination[23], destination[35] });
    }

    [Fact]
    public void WriteInstances_DestinationTooShort_ThrowsAndWritesNothing()
    {
        Sprite2D[] sprites = [CornerAt(1f, 1f), CornerAt(2f, 2f)];
        byte[] destination = [.. Enumerable.Repeat(Untouched, 2 * InstanceBytes)];
        using SpritePlanScratch scratch = new(new PlanningAllocator(), 1);

        ArgumentException e = Assert.Throws<ArgumentException>(
            () => SpritePlanner.Plan(sprites, _everything, 0, _modes, scratch).WriteInstances(destination.AsSpan(1)));

        Assert.Equal("destination", e.ParamName);
        Assert.Contains("needs 96 bytes, not 95", e.Message, StringComparison.Ordinal);
        Assert.All(destination, b => Assert.Equal(Untouched, b));

        // Exactly enough is enough, and nothing to write needs no room.
        SpritePlanner.Plan(sprites, _everything, 0, _modes, scratch).WriteInstances(destination);
        Assert.DoesNotContain(destination, b => b == Untouched);
        SpritePlanner.Plan([], _everything, 0, _modes, scratch).WriteInstances([]);
        SpritePlanner.Plan(sprites, default, 0, _modes, scratch).WriteInstances([]);
    }

    // A 3.3 by 4.7 quad whose left top corner is at the given point: 4.25 virtual pixels of a quarter from the pivot.
    private static Sprite2D CornerAt(float x, float y) => new()
    {
        Transform = Matrix3x2.CreateTranslation(x + 1.0625f, y + 1.0625f),
        Quad = new Rect2D(-1.0625f, -1.0625f, 3.3f, 4.7f),
    };

    // Plans one entry, writes it and returns the instance's ten floats.
    private static float[] Write(Sprite2D sprite, double pixelsPerUnit)
    {
        byte[] destination = new byte[InstanceBytes];
        using SpritePlanScratch scratch = new(new PlanningAllocator(), 1);
        SpritePlanner.Plan([sprite], _everything, pixelsPerUnit, _modes, scratch).WriteInstances(destination);
        return MemoryMarshal.Cast<byte, float>(destination.AsSpan(0, 40)).ToArray();
    }
}
