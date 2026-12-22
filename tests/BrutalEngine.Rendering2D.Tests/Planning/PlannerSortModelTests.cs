using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using BrutalEngine.Graphics;
using BrutalEngine.Rendering2D.Internal.Planning;
using CsCheck;
using Xunit;
using Xunit.Sdk;

namespace BrutalEngine.Rendering2D.Tests.Planning;

/// <summary>
/// <see cref="SpritePlanner.Sort"/> against a reference written from docs/design/rendering2d.md, section 3: a comparison
/// sort over the entries' own fields, which never builds a key. Each packet comes from its own PCG stream of one fixed
/// seed, so every run checks the same packets and a failure names its stream.
/// </summary>
public sealed class PlannerSortModelTests
{
    private const ulong Seed = 0x2D_5027_7AB1;
    private const uint Samples = 500;

    private static readonly int[] _layers = [0, 1, 31, 63];
    private static readonly short[] _orders = [short.MinValue, -1, 0, 1, short.MaxValue];

    private static readonly float[] _ys =
    [
        float.NegativeInfinity, float.MinValue, -1f, -float.Epsilon, -0f, 0f, float.Epsilon, 1f, float.MaxValue, float.PositiveInfinity,
    ];

    [Fact]
    public void Sort_MatchesReferenceModel()
    {
        // One scratch for every packet, so each also starts from the last one's memory; it grows from 1 entry.
        using SpritePlanScratch scratch = new(new PlanningAllocator(), 1);
        int ties = 0;
        int extremeOrders = 0;
        int negativeYs = 0;
        int zeroTies = 0;
        for (uint stream = 0; stream < Samples; stream++)
        {
            var packet = Packet.Random(new PCG(stream, Seed));
            uint[] expected = packet.ReferenceOrder();
            scratch.BeginFrame();

            uint[] actual = [.. SpritePlanner.Sort(packet.Sprites, packet.Visible, packet.Modes, scratch)];

            if (!expected.AsSpan().SequenceEqual(actual))
            {
                throw new XunitException(
                    $"PCG stream {stream} (seed 0x{Seed:X}): expected [{string.Join(", ", expected)}], got [{string.Join(", ", actual)}]");
            }

            // What this packet covers.
            Sprite2D[] drawn = [.. expected.Select(i => packet.Sprites[i])];
            (Sprite2D First, Sprite2D Second)[] tied = [.. drawn.Zip(drawn.Skip(1)).Where(pair => packet.CompareFields(pair.First, pair.Second) == 0)];
            ties += tied.Length > 0 ? 1 : 0;
            extremeOrders += drawn.Any(s => s.Order == short.MinValue) && drawn.Any(s => s.Order == short.MaxValue) ? 1 : 0;
            negativeYs += drawn.Any(s => packet.ModeOf(s) == LayerSortMode.YSort && s.Transform.M32 < 0f) ? 1 : 0;
            zeroTies += tied.Any(pair => packet.ModeOf(pair.First) == LayerSortMode.YSort
                && float.IsNegative(pair.First.Transform.M32) != float.IsNegative(pair.Second.Transform.M32)) ? 1 : 0;
        }

        // Reach, in packets of the 500 (all of which mix the three modes): equal keys, both extreme orders, a negative y
        // in a YSort layer, and -0.0 and +0.0 tied there.
        string reach = $"ties {ties}, extreme orders {extremeOrders}, negative y {negativeYs}, tied zeros {zeroTies}";
        TestContext.Current.TestOutputHelper?.WriteLine(reach);
        Assert.True(Math.Min(Math.Min(ties, extremeOrders), negativeYs) > Samples * 3 / 4 && zeroTies > Samples / 5, reach);
    }

    [Fact]
    public void Sort_EverySize_MatchesReferenceModel()
    {
        // Sizes on both sides of the 64 entries from which the radix passes run.
        using SpritePlanScratch scratch = new(new PlanningAllocator(), 1);
        for (int size = 1; size <= 200; size++)
        {
            var packet = Packet.Random(new PCG((uint)size, Seed), size);
            scratch.BeginFrame();

            uint[] actual = [.. SpritePlanner.Sort(packet.Sprites, packet.Visible, packet.Modes, scratch)];

            Assert.True(packet.ReferenceOrder().AsSpan().SequenceEqual(actual), $"{size} entries");
        }
    }

    [Fact]
    public void Sort_Deterministic()
    {
        using SpritePlanScratch used = new(new PlanningAllocator(), 1);
        for (uint stream = 0; stream < 20; stream++)
        {
            var packet = Packet.Random(new PCG(stream, Seed));
            using SpritePlanScratch fresh = new(new PlanningAllocator(), 300);
            uint[] first = [.. SpritePlanner.Sort(packet.Sprites, packet.Visible, packet.Modes, fresh)];

            // The same view again in the same frame, then in later frames of a scratch other packets have used.
            Assert.Equal(first, SpritePlanner.Sort(packet.Sprites, packet.Visible, packet.Modes, fresh).ToArray());
            for (int run = 0; run < 3; run++)
            {
                used.BeginFrame();
                Assert.Equal(first, SpritePlanner.Sort(packet.Sprites, packet.Visible, packet.Modes, used).ToArray());
            }
        }
    }

    [Fact]
    public void Sort_SecondView_KeepsTheFramesSlots()
    {
        // Entries 0 and 3 use texture 5, entries 1 and 2 texture 6. The first view sees 5 first, so 5 also draws before 6 in
        // the second view, which sees 6 first. In a new frame the second view alone gives 6 the first slot.
        var sprites = new Sprite2D[4];
        (sprites[0].Texture, sprites[1].Texture, sprites[2].Texture, sprites[3].Texture) = (Texture(5), Texture(6), Texture(6), Texture(5));
        var modes = new LayerSortMode[64];
        using SpritePlanScratch scratch = new(new PlanningAllocator(), 4);

        Assert.Equal([0u, 1u], SpritePlanner.Sort(sprites, [0, 1], modes, scratch).ToArray());
        Assert.Equal([3u, 2u], SpritePlanner.Sort(sprites, [2, 3], modes, scratch).ToArray());
        scratch.BeginFrame();
        Assert.Equal([2u, 3u], SpritePlanner.Sort(sprites, [2, 3], modes, scratch).ToArray());
    }

    [Fact]
    public void Sort_VisibleInTheScratchsIndices_Works()
    {
        var packet = Packet.Random(new PCG(1, Seed));
        using SpritePlanScratch scratch = new(new PlanningAllocator(), 300);
        packet.Visible.CopyTo(scratch.Indices);

        ReadOnlySpan<uint> actual = SpritePlanner.Sort(packet.Sprites, scratch.Indices[..packet.Visible.Length], packet.Modes, scratch);

        Assert.Equal(packet.ReferenceOrder(), actual.ToArray());
    }

    [Theory]
    [InlineData(63)]
    [InlineData(65)]
    public void Sort_WrongNumberOfModes_Throws(int count)
    {
        using SpritePlanScratch scratch = new(new PlanningAllocator(), 1);

        ArgumentException e = Assert.Throws<ArgumentException>(
            () => SpritePlanner.Sort(new Sprite2D[1], [0], new LayerSortMode[count], scratch).Length);

        Assert.Equal("layerModes", e.ParamName);
    }

    [Theory]
    [InlineData(1u)]
    [InlineData(uint.MaxValue)]
    public void Sort_IndexOutsideThePacket_Throws(uint index)
    {
        using SpritePlanScratch scratch = new(new PlanningAllocator(), 1);

        Assert.Throws<IndexOutOfRangeException>(
            () => SpritePlanner.Sort(new Sprite2D[1], [index], new LayerSortMode[64], scratch).Length);
    }

    private static TextureViewHandle Texture(ulong value) => Unsafe.BitCast<ulong, TextureViewHandle>(value);

    /// <summary>A packet, the entries a view keeps, the layers' modes, and the reference order.</summary>
    internal sealed record Packet(Sprite2D[] Sprites, uint[] Visible, LayerSortMode[] Modes)
    {
        // Up to 200 entries over 4 layers. Three quarters of the orders and y values come from the short lists above, so
        // keys tie often; 6 textures and 4 materials include the null and built-in ones. A quarter are culled. With a given
        // size there are that many entries, and none is culled.
        public static Packet Random(PCG pcg, int? size = null)
        {
            // The used layers take the modes in turn from a random start, so three modes are always in use; the others
            // are random, so reading another layer's mode shows.
            var modes = new LayerSortMode[64];
            for (int layer = 0; layer < modes.Length; layer++)
            {
                modes[layer] = (LayerSortMode)Next(pcg, 3);
            }

            int start = Next(pcg, 3);
            for (int i = 0; i < _layers.Length; i++)
            {
                modes[_layers[i]] = (LayerSortMode)((start + i) % 3);
            }

            var sprites = new Sprite2D[size ?? Next(pcg, 201)];
            for (int i = 0; i < sprites.Length; i++)
            {
                ref Sprite2D sprite = ref sprites[i];
                sprite.Layer = new RenderLayer(_layers[Next(pcg, _layers.Length)]);
                sprite.Order = Next(pcg, 4) == 0 ? (short)(Next(pcg, 65_536) - 32_768) : _orders[Next(pcg, _orders.Length)];
                sprite.Transform.M31 = Next(pcg, 100);
                sprite.Transform.M32 = Next(pcg, 4) == 0 ? Gen.Float[-1000f, 1000f].Generate(pcg, null, out _) : _ys[Next(pcg, _ys.Length)];
                sprite.Texture = Texture((ulong)Next(pcg, 6) * 0x1_0000_0001);
                ushort material = (ushort)Next(pcg, 4);
                sprite.Material = new MaterialHandle(material, material);
            }

            uint[] visible = [.. Enumerable.Range(0, sprites.Length).Where(_ => size is not null || Next(pcg, 4) != 0).Select(i => (uint)i)];

            // The fields no key may read, random so that reading one shows.
            foreach (ref Sprite2D sprite in sprites.AsSpan())
            {
                sprite.Flags = (SpriteFlags)Next(pcg, 4);
                sprite.Color = Gen.UInt.Generate(pcg, null, out _);
                sprite.Quad = RandomRect(pcg);
                sprite.Uv = RandomRect(pcg);
                sprite.MaterialData = Gen.UInt.Generate(pcg, null, out _);
                sprite.PickId = Gen.ULong.Generate(pcg, null, out _);
            }

            return new Packet(sprites, visible, modes);
        }

        public LayerSortMode ModeOf(in Sprite2D sprite) => Modes[sprite.Layer.Value];

        /// <summary>The visible entries by layer, then order, then the mode's third field, then packet index.</summary>
        public uint[] ReferenceOrder()
        {
            uint[] order = [.. Visible];
            Array.Sort(order, (a, b) =>
            {
                int fields = CompareFields(Sprites[a], Sprites[b]);
                return fields != 0 ? fields : a.CompareTo(b);
            });
            return order;
        }

        public int CompareFields(Sprite2D a, Sprite2D b)
        {
            if (a.Layer != b.Layer)
            {
                return a.Layer.Value < b.Layer.Value ? -1 : 1;
            }

            if (a.Order != b.Order)
            {
                return a.Order < b.Order ? -1 : 1;
            }

            // Submission has no third field.
            return ModeOf(a) switch
            {
                LayerSortMode.Batched when a.Material != b.Material => FirstSeen(s => s.Material == a.Material) < FirstSeen(s => s.Material == b.Material) ? -1 : 1,
                LayerSortMode.Batched when a.Texture != b.Texture => FirstSeen(s => s.Texture == a.Texture) < FirstSeen(s => s.Texture == b.Texture) ? -1 : 1,
                LayerSortMode.YSort when a.Transform.M32 < b.Transform.M32 => -1,
                LayerSortMode.YSort when a.Transform.M32 > b.Transform.M32 => 1,
                _ => 0,
            };
        }

        // Slots follow first use among the visible entries, of any layer and mode, so the first use's place orders them.
        private int FirstSeen(Predicate<Sprite2D> uses) => Array.FindIndex(Visible, i => uses(Sprites[i]));

        private static Rect2D RandomRect(PCG pcg) => new(Side(pcg), Side(pcg), Side(pcg), Side(pcg));

        private static float Side(PCG pcg) => Gen.Float[-100f, 100f].Generate(pcg, null, out _);

        private static int Next(PCG pcg, int count) => Gen.Int[0, count - 1].Generate(pcg, null, out _);
    }
}
