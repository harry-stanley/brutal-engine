using System;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using BrutalEngine.Rendering2D.Internal.Planning;
using CsCheck;
using Xunit;
using Xunit.Sdk;

namespace BrutalEngine.Rendering2D.Tests.Planning;

/// <summary>
/// <see cref="SpritePlanner.Plan"/> against the reference order of <see cref="PlannerSortModelTests"/>, with the culling
/// written another way: by the four corners in <see cref="double"/>, without bounds. Each packet comes from its own PCG
/// stream of one fixed seed, so every run checks the same packets and a failure names its stream.
/// </summary>
public sealed class PlannerPropertyTests
{
    private const ulong Seed = 0x2D_BA7C_4E50;
    private const uint Samples = 500;

    private static readonly float[] _scales = [-2f, -1f, -0.5f, 0f, 0.5f, 1f, 2f];
    private static readonly float[] _notFinite = [float.NaN, float.PositiveInfinity, float.NegativeInfinity];
    private static readonly double[] _pixelsPerUnit = [0, 0, 1, 2, 4, 16];

    [Fact]
    public void Plan_MatchesModel_BatchesConsistent()
    {
        // One scratch for every packet, so each also starts from the last one's memory; it grows from 1 entry.
        using SpritePlanScratch scratch = new(new PlanningAllocator(), 1);
        int mixed = 0;
        int margins = 0;
        int severalBatches = 0;
        for (uint stream = 0; stream < Samples; stream++)
        {
            PCG pcg = new(stream, Seed);
            var packet = PlannerSortModelTests.Packet.Random(pcg);
            Place(packet.Sprites, pcg);

            // One view in ten is empty.
            Rect2D view = new(Next(pcg, 80) * -0.25f, Next(pcg, 80) * -0.25f, Next(pcg, 10) == 0 ? 0f : 4f + Next(pcg, 16), 4f + Next(pcg, 16));
            double pixelsPerUnit = _pixelsPerUnit[Next(pcg, _pixelsPerUnit.Length)];
            uint[] visible = Visible(packet.Sprites, view, pixelsPerUnit);
            uint[] expected = (packet with { Visible = visible }).ReferenceOrder();
            scratch.BeginFrame();

            SpritePlan plan = SpritePlanner.Plan(packet.Sprites, view, pixelsPerUnit, packet.Modes, scratch);

            if (!plan.Order.SequenceEqual(expected))
            {
                throw new XunitException(
                    $"PCG stream {stream} (seed 0x{Seed:X}): expected [{string.Join(", ", expected)}], got [{string.Join(", ", plan.Order.ToArray())}]");
            }

            AssertConsistent(packet.Sprites, plan);
            mixed += visible.Length > 0 && visible.Length < packet.Sprites.Length ? 1 : 0;
            margins += visible.Length > Visible(packet.Sprites, view, 0).Length ? 1 : 0;
            severalBatches += plan.Batches.Length > 1 && plan.Batches.Length < plan.Order.Length ? 1 : 0;
        }

        // Reach, in packets of the 500: some entries kept and some culled, an entry kept for the virtual pixel around the
        // view only, and several batches with one of more than one instance.
        string reach = $"mixed {mixed}, margins {margins}, several batches {severalBatches}";
        TestContext.Current.TestOutputHelper?.WriteLine(reach);
        Assert.True(Math.Min(mixed, severalBatches) > Samples / 2 && margins > Samples / 5, reach);
    }

    // The batches cover the order without gaps, each with its entries' texture and material, and neighbours differ in one:
    // only one list of batches does all of that.
    private static void AssertConsistent(Sprite2D[] sprites, in SpritePlan plan)
    {
        int next = 0;
        SpriteBatch? before = null;
        foreach (SpriteBatch batch in plan.Batches)
        {
            Assert.Equal((next, BatchKind.Sprites), (batch.FirstInstance, batch.Kind));
            Assert.True(batch.Count > 0);
            foreach (uint index in plan.Order.Slice(batch.FirstInstance, batch.Count))
            {
                Assert.Equal((batch.Texture, batch.Material), (sprites[index].Texture, sprites[index].Material));
            }

            Assert.False(before is { } last && last.Texture == batch.Texture && last.Material == batch.Material);
            before = batch;
            next += batch.Count;
        }

        Assert.Equal(plan.Order.Length, next);
    }

    // Gives the entries transforms and quads. Every value is a small multiple of 1/16, so the planner's floats are exact and
    // entries often just touch the view. One entry in 16 has a NaN or an infinity in one of these ten fields. Three in four
    // take the first entry's texture and material, so that batches hold several instances.
    internal static void Place(Sprite2D[] sprites, PCG pcg)
    {
        foreach (ref Sprite2D sprite in sprites.AsSpan())
        {
            if (Next(pcg, 4) != 0)
            {
                (sprite.Texture, sprite.Material) = (sprites[0].Texture, sprites[0].Material);
            }

            sprite.Transform = new Matrix3x2(Scale(pcg), Scale(pcg), Scale(pcg), Scale(pcg), Quarter(pcg), Quarter(pcg));
            sprite.Quad = new Rect2D(Quarter(pcg) / 4f, Quarter(pcg) / 4f, Next(pcg, 5), Next(pcg, 5));
            if (Next(pcg, 16) == 0)
            {
                int field = Next(pcg, 10);
                int offset = 4 * (field < 6 ? field : field + 6);
                MemoryMarshal.Write(MemoryMarshal.AsBytes(new Span<Sprite2D>(ref sprite))[offset..], _notFinite[Next(pcg, 3)]);
            }
        }
    }

    internal static uint[] Visible(Sprite2D[] sprites, Rect2D view, double pixelsPerUnit) =>
        [.. Enumerable.Range(0, sprites.Length).Where(i => Shows(sprites[i], view, pixelsPerUnit)).Select(i => (uint)i)];

    // An entry shows unless it has no extent on an axis, or all four corners lie on or beyond the same edge of the view.
    private static bool Shows(Sprite2D sprite, Rect2D view, double pixelsPerUnit)
    {
        if (view.Width == 0f)
        {
            return false;
        }

        double margin = pixelsPerUnit == 0 ? 0 : 1 / pixelsPerUnit;
        double[] xs = new double[4];
        double[] ys = new double[4];
        for (int corner = 0; corner < 4; corner++)
        {
            double x = sprite.Quad.X + ((corner & 1) * (double)sprite.Quad.Width);
            double y = sprite.Quad.Y + ((corner >> 1) * (double)sprite.Quad.Height);
            x = sprite.Flags.HasFlag(SpriteFlags.FlipX) ? -x : x;
            y = sprite.Flags.HasFlag(SpriteFlags.FlipY) ? -y : y;
            xs[corner] = (x * sprite.Transform.M11) + (y * sprite.Transform.M21) + sprite.Transform.M31;
            ys[corner] = (x * sprite.Transform.M12) + (y * sprite.Transform.M22) + sprite.Transform.M32;
        }

        return xs.Concat(ys).All(double.IsFinite)
            && xs.Any(x => x != xs[0]) && ys.Any(y => y != ys[0])
            && xs.Any(x => x > view.X - margin) && xs.Any(x => x < view.X + (double)view.Width + margin)
            && ys.Any(y => y > view.Y - margin) && ys.Any(y => y < view.Y + (double)view.Height + margin);
    }

    private static float Scale(PCG pcg) => _scales[Next(pcg, _scales.Length)];

    // From -20 to 20 in quarters.
    private static float Quarter(PCG pcg) => (Next(pcg, 161) - 80) / 4f;

    private static int Next(PCG pcg, int count) => Gen.Int[0, count - 1].Generate(pcg, null, out _);
}
