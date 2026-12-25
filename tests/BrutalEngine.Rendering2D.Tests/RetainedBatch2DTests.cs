using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using BrutalEngine.Core;
using BrutalEngine.Core.Memory;
using BrutalEngine.Graphics;
using BrutalEngine.Rendering2D.Internal.Planning;
using BrutalEngine.Rendering2D.Tests.Planning;
using CsCheck;
using Xunit;

namespace BrutalEngine.Rendering2D.Tests;

public sealed class RetainedBatch2DTests
{
    private const ulong Seed = 0x2D_BA7C_0975;

    // The floats of a Sprite2D by their place in it: the transform's 6, Uv's 4 and Quad's 4.
    private static readonly int[] _floats = [0, 1, 2, 3, 4, 5, 8, 9, 10, 11, 12, 13, 14, 15];

    private static readonly float[] _scales = [-2f, -1f, -0.5f, 0f, 0.5f, 1f, 2f];

    // Every public member, by the name the thread and disposal rows call it with. "(refused)" passes arguments the member
    // rejects, so those rows show that the thread and disposal checks come first.
    public static TheoryData<string> Members =>
    [
        "Capacity", "Count", "LocalBounds", "IsDirty", "SetInstances", "SetInstances(refused)", "SetInstance", "SetInstance(refused)", "Dispose",
    ];

    [Theory]
    [InlineData(1)]
    [InlineData(65_536)]
    public void Constructor_AllocatesOnceAndStartsEmpty(int capacity)
    {
        PlanningAllocator allocator = new();
        using (RetainedBatch2D batch = new(new RetainedBatch2DOptions { Capacity = capacity }, allocator))
        {
            Assert.Equal((capacity, 0, false, default(Rect2D)), (batch.Capacity, batch.Count, batch.IsDirty, batch.LocalBounds));
            Assert.True(batch.LocalBounds.IsEmpty);
            Assert.Equal((1, (ulong)capacity * 48), (allocator.TotalAllocations, allocator.LastByteCount));
        }

        allocator.ThrowIfLeaks();
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(65_537)]
    public void Constructor_RefusedArguments_TakeNoMemory(int capacity)
    {
        PlanningAllocator allocator = new();
        RetainedBatch2DOptions options = new() { Capacity = capacity, DebugName = "Chunk" };

        ArgumentOutOfRangeException e = Assert.Throws<ArgumentOutOfRangeException>(() => new RetainedBatch2D(options, allocator));

        Assert.Equal(("options", (object)capacity), (e.ParamName, e.ActualValue));
        Assert.Contains("RetainedBatch2DOptions.Capacity must be from 1 to 65,536.", e.Message, StringComparison.Ordinal);
        Assert.Equal("options", Assert.Throws<ArgumentNullException>(() => new RetainedBatch2D(null!, allocator)).ParamName);
        Assert.Equal("allocator", Assert.Throws<ArgumentNullException>(() => new RetainedBatch2D(options, null!)).ParamName);
        Assert.Equal(0, allocator.TotalAllocations);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(5)]
    public void SetInstances_CountsAndDirty(int count)
    {
        using RetainedBatch2D batch = NewBatch(5);
        Sprite2D[] sprites = [.. Enumerable.Range(1, count).Select(Sprite)];

        batch.SetInstances(sprites);

        AssertState(batch, sprites, (0, count));
        Assert.Equal((5, count > 0), (batch.Capacity, batch.IsDirty));
        batch.MarkUploaded();
        AssertState(batch, sprites, (0, 0));
        Assert.False(batch.IsDirty);

        // One too many is refused before any of them is looked at, and changes nothing.
        Sprite2D[] tooMany = [.. Enumerable.Range(10, 6).Select(Sprite)];
        tooMany[0].Transform.M11 = float.NaN;
        ArgumentException e = Assert.Throws<ArgumentException>(() => batch.SetInstances(tooMany));
        Assert.Equal("instances", e.ParamName);
        Assert.Contains("6 instances", e.Message, StringComparison.Ordinal);
        Assert.Contains("Capacity is 5", e.Message, StringComparison.Ordinal);
        AssertState(batch, sprites, (0, 0));

        // The same instances again count as changed; none leaves nothing to upload.
        batch.SetInstances(sprites);
        AssertState(batch, sprites, (0, count));
        batch.SetInstances([]);
        AssertState(batch, [], (0, 0));
        Assert.False(batch.IsDirty);
    }

    [Fact]
    public void SetInstances_Fewer_LeaveNothingPastTheCount()
    {
        using RetainedBatch2D batch = NewBatch(8);
        Sprite2D[] sprites = [.. Enumerable.Range(1, 8).Select(Sprite)];
        batch.SetInstances(sprites);

        batch.SetInstances(sprites.AsSpan(5, 3));

        // The five that are gone aren't uploaded, though they never were.
        AssertState(batch, sprites[5..], (0, 3));
        Assert.Throws<ArgumentOutOfRangeException>("index", () => batch.SetInstance(3, Sprite(1)));

        // Nor does the range start where the last change did.
        batch.MarkUploaded();
        batch.SetInstance(2, sprites[7]);
        batch.SetInstances(sprites.AsSpan(0, 4));
        AssertState(batch, sprites[..4], (0, 4));
    }

    [Fact]
    public void SetInstance_WidensTheRange()
    {
        using RetainedBatch2D batch = NewBatch(8);
        Sprite2D[] sprites = [.. Enumerable.Range(1, 6).Select(Sprite)];
        batch.SetInstances(sprites);
        Set(2, (0, 6));
        batch.MarkUploaded();

        // Up, down, inside, and after an upload from nothing again, at both ends too.
        Set(3, (3, 1));
        Set(4, (3, 2));
        Set(1, (1, 4));
        Set(2, (1, 4));
        Assert.True(batch.IsDirty);
        batch.MarkUploaded();
        Assert.False(batch.IsDirty);
        Set(5, (5, 1));
        Set(0, (0, 6));
        batch.MarkUploaded();
        Set(0, (0, 1));
        batch.MarkUploaded();

        foreach (int index in (int[])[-1, 6, 8, int.MinValue])
        {
            Assert.Throws<ArgumentOutOfRangeException>("index", () => batch.SetInstance(index, Sprite(1)));
            AssertState(batch, sprites, (0, 0));
        }

        void Set(int index, (int First, int Count) dirty)
        {
            sprites[index] = Sprite(100 + index + batch.Dirty.Count);
            batch.SetInstance(index, sprites[index]);
            AssertState(batch, sprites, dirty);
        }
    }

    [Fact]
    public void Instances_IgnoreWhatBelongsToTheDraw()
    {
        using RetainedBatch2D batch = NewBatch(2);
        Sprite2D plain = Sprite(3);
        Sprite2D other = plain;
        (other.Texture, other.Layer, other.Order) = (Unsafe.BitCast<ulong, TextureViewHandle>(77), new RenderLayer(63), -5);
        (other.Material, other.PickId) = (new MaterialHandle(9, 9), ulong.MaxValue);

        batch.SetInstances([plain, other]);

        // The instance as section 4's table has it: flipped in x, 4 wide, at (3, 30).
        SpriteInstance expected = new(new(-4f, 0f), new(0f, 2f), new(2f, 29f), new(0.25f, 0.5f, 0.75f, 0.75f), 0x01020303, 3);
        Assert.Equal([expected, expected], batch.Instances.ToArray());
    }

    [Fact]
    public void LocalBounds_IsTheUnion()
    {
        int empty = 0;
        int smaller = 0;
        for (uint stream = 0; stream < 300; stream++)
        {
            PCG pcg = new(stream, Seed);
            using RetainedBatch2D batch = NewBatch(12);
            Sprite2D[] sprites = [.. Enumerable.Range(0, 1 + Next(pcg, 12)).Select(_ => Placed(pcg))];
            batch.SetInstances(sprites);
            Rect2D before = batch.LocalBounds;
            Assert.Equal(Union(sprites), before);

            // Edits one by one, read after each of them or after several.
            for (int edit = 0; edit < 6; edit++)
            {
                int index = Next(pcg, sprites.Length);
                sprites[index] = Placed(pcg);
                batch.SetInstance(index, sprites[index]);
                if (Next(pcg, 2) == 0)
                {
                    Rect2D after = batch.LocalBounds;
                    Assert.Equal(Union(sprites), after);
                    smaller += after.Width < before.Width || after.Height < before.Height ? 1 : 0;
                    before = after;
                }
            }

            empty += sprites.Any(s => s.Quad.IsEmpty) ? 1 : 0;
            batch.SetInstances(sprites.AsSpan(0, 1));
            Assert.Equal(Union(sprites[..1]), batch.LocalBounds);
            batch.SetInstances([]);
            Assert.Equal(default, batch.LocalBounds);
        }

        // Reach: batches with a quad without an area, and edits that made the bounds smaller.
        Assert.True(empty > 50 && smaller > 100, $"empty {empty}, smaller {smaller}");
    }

    [Fact]
    public void LocalBounds_FollowsEveryChange()
    {
        using RetainedBatch2D batch = NewBatch(3);
        batch.SetInstances([At(0f, 0f), At(10f, 20f), At(-5f, 3f)]);

        // Many edits, one pass: the bounds are worked out at the read and kept until the next change.
        Assert.True(batch.AreBoundsStale);
        Assert.Equal(new Rect2D(-5f, 0f, 17f, 22f), batch.LocalBounds);
        Assert.False(batch.AreBoundsStale);
        Assert.Equal(new Rect2D(-5f, 0f, 17f, 22f), batch.LocalBounds);
        batch.MarkUploaded();
        Assert.False(batch.AreBoundsStale);

        // The outermost instance moves inwards.
        batch.SetInstance(1, At(1f, 1f));
        Assert.True(batch.AreBoundsStale);
        Assert.Equal(new Rect2D(-5f, 0f, 8f, 5f), batch.LocalBounds);

        // One without an area counts by its place, and a turned one by its corners.
        batch.SetInstance(1, new Sprite2D { Transform = Matrix3x2.CreateTranslation(-4f, 7f) });
        batch.SetInstance(2, default);
        Assert.Equal(new Rect2D(-4f, 0f, 6f, 7f), batch.LocalBounds);
        Sprite2D turned = At(0f, 0f);
        turned.Transform = new Matrix3x2(0f, 1f, -3f, 0f, 1f, 0f);
        batch.SetInstances([turned]);
        Assert.Equal(new Rect2D(-5f, 0f, 6f, 2f), batch.LocalBounds);

        // Finite corners too far apart for a float.
        batch.SetInstances([At(-3e38f, 0f), At(3e38f, 0f)]);
        Assert.Equal(float.PositiveInfinity, batch.LocalBounds.Width);
    }

    [Theory]
    [InlineData(float.NaN)]
    [InlineData(float.PositiveInfinity)]
    [InlineData(float.NegativeInfinity)]
    public void NonFinite_ChangesNothing(float value)
    {
        foreach (int place in _floats)
        {
            Sprite2D bad = Sprite(1);
            MemoryMarshal.Cast<Sprite2D, float>(new Span<Sprite2D>(ref bad))[place] = value;
            AssertRefused(bad);
        }
    }

    [Theory]
    [InlineData("corner")]
    [InlineData("width")]
    [InlineData("height")]
    [InlineData("bounds")]
    [InlineData("u")]
    [InlineData("v")]
    public void TooLarge_ChangesNothing(string what)
    {
        // Every field is finite, but not what the instance is drawn with.
        const float Huge = 3e38f;
        Sprite2D bad = Sprite(1);
        bad.Flags = SpriteFlags.None;
        switch (what)
        {
            case "corner":
                bad.Quad = new Rect2D(Huge, 0f, 1f, 1f);
                bad.Transform.M31 = Huge;
                break;
            case "width":
                bad.Quad = new Rect2D(0f, 0f, Huge, 1f);
                bad.Transform.M11 = 2f;
                break;
            case "height":
                bad.Quad = new Rect2D(0f, 0f, 1f, Huge);
                bad.Transform.M22 = -2f;
                break;
            case "bounds":
                // Every corner is finite: the last lies further from the first than a float can say.
                bad.Quad = new Rect2D(0f, 0f, 1f, 1f);
                bad.Transform = new Matrix3x2(Huge, 0f, Huge, 1f, -Huge, 0f);
                break;
            case "u":
                bad.Uv = new Rect2D(Huge, 0f, Huge, 1f);
                break;
            default:
                bad.Uv = new Rect2D(0f, -Huge, 1f, -Huge);
                break;
        }

        AssertRefused(bad);
    }

    [Theory]
    [MemberData(nameof(Members))]
    public void Disposed_AndWrongThread(string member)
    {
        PlanningAllocator allocator = new();
        RetainedBatch2D batch = new(new RetainedBatch2DOptions { Capacity = 2 }, allocator);
        batch.SetInstances([Sprite(1), Sprite(2)]);

        AssertWrongThread();
        AssertState(batch, [Sprite(1), Sprite(2)], (0, 2));
        Assert.Equal(1, allocator.LiveAllocations);

        batch.Dispose();

        AssertWrongThread();
        allocator.ThrowIfLeaks();
        if (member == "Dispose")
        {
            batch.Dispose();
        }
        else
        {
            ObjectDisposedException e = Assert.Throws<ObjectDisposedException>(() => Call(batch, member));
            Assert.Equal(typeof(RetainedBatch2D).FullName, e.ObjectName);
        }

        void AssertWrongThread()
        {
            Exception? failure = null;
            Thread thread = new(() => failure = Record.Exception(() => Call(batch, member)));
            thread.Start();
            Assert.True(thread.Join(TimeSpan.FromSeconds(30)));
            WrongThreadException e = Assert.IsType<WrongThreadException>(failure);
            Assert.Equal($"RetainedBatch2D.{member.Replace("(refused)", string.Empty, StringComparison.Ordinal)}", e.ApiName);
        }
    }

    [Fact]
    public void Edits_DoNotAllocate()
    {
        Sprite2D[] sprites = [.. Enumerable.Range(1, 1_000).Select(Sprite)];
        using RetainedBatch2D batch = new(new RetainedBatch2DOptions { Capacity = 1_000 }, new HeapAllocator());
        float warm = Edit(batch, sprites, 2);
        long before = GC.GetAllocatedBytesForCurrentThread();

        float sum = Edit(batch, sprites, 1_000);

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0, allocated);
        Assert.True(sum > warm);

        [MethodImpl(MethodImplOptions.NoInlining)]
        static float Edit(RetainedBatch2D batch, Sprite2D[] sprites, int frames)
        {
            float sum = 0;
            for (int frame = 0; frame < frames; frame++)
            {
                batch.SetInstances(sprites.AsSpan(frame % 100));
                batch.SetInstance(frame % 100, sprites[0]);
                sum += batch.LocalBounds.Width + batch.Count + batch.Capacity + (batch.IsDirty ? 1 : 0);
                batch.MarkUploaded();
            }

            return sum;
        }
    }

    // In both setters: a batch of four, uploaded but for its last instance.
    private static void AssertRefused(Sprite2D bad)
    {
        using RetainedBatch2D batch = NewBatch(4);
        Sprite2D[] sprites = [Sprite(1), Sprite(2), Sprite(3), Sprite(4)];
        batch.SetInstances(sprites);
        batch.MarkUploaded();
        batch.SetInstance(3, sprites[3]);
        Rect2D bounds = batch.LocalBounds;

        ArgumentException all = Assert.Throws<ArgumentException>(() => batch.SetInstances([Sprite(5), Sprite(6), bad, bad]));
        ArgumentException one = Assert.Throws<ArgumentException>(() => batch.SetInstance(1, bad));
        ArgumentException first = Assert.Throws<ArgumentException>(() => batch.SetInstances([bad, Sprite(5), Sprite(6)]));
        ArgumentException last = Assert.Throws<ArgumentException>(() => batch.SetInstances([Sprite(5), Sprite(6), Sprite(7), bad]));

        Assert.Equal(("instances", "instance"), (all.ParamName, one.ParamName));
        Assert.Contains("Instance 2 ", all.Message, StringComparison.Ordinal);
        Assert.Contains("Instance 1 ", one.Message, StringComparison.Ordinal);
        Assert.Contains("Instance 0 ", first.Message, StringComparison.Ordinal);
        Assert.Contains("Instance 3 ", last.Message, StringComparison.Ordinal);
        Assert.False(batch.AreBoundsStale);
        Assert.Equal(bounds, batch.LocalBounds);
        AssertState(batch, sprites, (3, 1));
    }

    private static void AssertState(RetainedBatch2D batch, Sprite2D[] sprites, (int First, int Count) dirty)
    {
        Assert.Equal(sprites.Length, batch.Count);
        Assert.Equal(sprites.Select(s => SpriteInstance.Create(s, 0)), batch.Instances.ToArray());
        Assert.Equal(dirty.Count, batch.Dirty.Count);
        if (dirty.Count > 0)
        {
            Assert.Equal(dirty.First, batch.Dirty.First);
        }
    }

    // The bounds of the instances' corners, worked out in double from their quads.
    private static Rect2D Union(IEnumerable<Sprite2D> sprites)
    {
        List<(double X, double Y)> corners = [];
        foreach (Sprite2D sprite in sprites)
        {
            for (int corner = 0; corner < 4; corner++)
            {
                double x = sprite.Quad.X + ((corner & 1) * (double)sprite.Quad.Width);
                double y = sprite.Quad.Y + ((corner >> 1) * (double)sprite.Quad.Height);
                x = sprite.Flags.HasFlag(SpriteFlags.FlipX) ? -x : x;
                y = sprite.Flags.HasFlag(SpriteFlags.FlipY) ? -y : y;
                corners.Add((
                    (x * sprite.Transform.M11) + (y * sprite.Transform.M21) + sprite.Transform.M31,
                    (x * sprite.Transform.M12) + (y * sprite.Transform.M22) + sprite.Transform.M32));
            }
        }

        (double left, double top) = (corners.Min(c => c.X), corners.Min(c => c.Y));
        return new Rect2D((float)left, (float)top, (float)(corners.Max(c => c.X) - left), (float)(corners.Max(c => c.Y) - top));
    }

    // Flipped, scaled, sheared and turned; every value is a small multiple of 1/16, so floats hold the results exactly.
    private static Sprite2D Placed(PCG pcg) => new()
    {
        Transform = new Matrix3x2(Scale(pcg), Scale(pcg), Scale(pcg), Scale(pcg), Quarter(pcg), Quarter(pcg)),
        Quad = new Rect2D(Quarter(pcg), Quarter(pcg), Next(pcg, 5), Next(pcg, 5)),
        Flags = (SpriteFlags)Next(pcg, 4),
        Uv = new Rect2D(0f, 0f, 1f, 1f),
    };

    private static float Scale(PCG pcg) => _scales[Next(pcg, _scales.Length)];

    // From -20 to 20 in quarters.
    private static float Quarter(PCG pcg) => (Next(pcg, 161) - 80) / 4f;

    private static int Next(PCG pcg, int count) => Gen.Int[0, count - 1].Generate(pcg, null, out _);

    // A 2 x 2 square with its top-left corner at a point.
    private static Sprite2D At(float x, float y) =>
        new() { Transform = Matrix3x2.CreateTranslation(x, y), Quad = new Rect2D(0f, 0f, 2f, 2f) };

    // A sprite that differs from the others in every field an instance keeps.
    private static Sprite2D Sprite(int number) => new()
    {
        Transform = Matrix3x2.CreateTranslation(number, 10f * number),
        Quad = new Rect2D(1f, -1f, number + 1f, 2f),
        Uv = new Rect2D(0.25f, 0.5f, 0.5f, 0.25f),
        Flags = SpriteFlags.FlipX,
        Color = 0x01020300u + (uint)number,
        MaterialData = (uint)number,
    };

    private static RetainedBatch2D NewBatch(int capacity) => new(new RetainedBatch2DOptions { Capacity = capacity }, new PlanningAllocator());

    private static void Call(RetainedBatch2D batch, string member)
    {
        switch (member)
        {
            case "Capacity":
                _ = batch.Capacity;
                break;
            case "Count":
                _ = batch.Count;
                break;
            case "LocalBounds":
                _ = batch.LocalBounds;
                break;
            case "IsDirty":
                _ = batch.IsDirty;
                break;
            case "SetInstances":
                batch.SetInstances([Sprite(7)]);
                break;
            case "SetInstances(refused)":
                batch.SetInstances(new Sprite2D[3]);
                break;
            case "SetInstance":
                batch.SetInstance(0, Sprite(7));
                break;
            case "SetInstance(refused)":
                batch.SetInstance(-1, Sprite(7));
                break;
            case "Dispose":
                batch.Dispose();
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(member), member, "Not a member.");
        }
    }
}
