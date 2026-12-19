using System;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using BrutalEngine.Graphics;
using Xunit;

namespace BrutalEngine.Rendering2D.Tests;

public sealed class Sprite2DTests
{
    [Fact]
    public void Layout_88BytesFieldOffsets()
    {
        // Written by hand from docs/design/rendering2d.md section 3, in the note's order. Every instance field, public
        // or not, so a hidden field fails as well as a renamed, retyped or moved one; metadata tokens follow
        // declaration order. The offsets: Matrix3x2 is six floats (24 bytes); TextureViewHandle one ulong (8, at 24,
        // already 8-aligned); Rect2D four floats (16 each, at 32 and 48); uint 4 at 64; SpriteFlags and RenderLayer one
        // byte each at 68 and 69; short 2 at 70; MaterialHandle one uint at 72; uint 4 at 76; ulong 8 at 80,
        // 8-aligned. 88 bytes, no padding.
        (string Name, Type Type, int Offset)[] expected =
        [
            ("Transform", typeof(Matrix3x2), 0),
            ("Texture", typeof(TextureViewHandle), 24),
            ("Uv", typeof(Rect2D), 32),
            ("Quad", typeof(Rect2D), 48),
            ("Color", typeof(uint), 64),
            ("Flags", typeof(SpriteFlags), 68),
            ("Layer", typeof(RenderLayer), 69),
            ("Order", typeof(short), 70),
            ("Material", typeof(MaterialHandle), 72),
            ("MaterialData", typeof(uint), 76),
            ("PickId", typeof(ulong), 80),
        ];
        FieldInfo[] fields = typeof(Sprite2D).GetFields(
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        Array.Sort(fields, static (a, b) => a.MetadataToken.CompareTo(b.MetadataToken));

        Sprite2D sprite = default;
        ref byte start = ref Unsafe.As<Sprite2D, byte>(ref sprite);
        int[] offsets =
        [
            OffsetOf(ref start, ref sprite.Transform),
            OffsetOf(ref start, ref sprite.Texture),
            OffsetOf(ref start, ref sprite.Uv),
            OffsetOf(ref start, ref sprite.Quad),
            OffsetOf(ref start, ref sprite.Color),
            OffsetOf(ref start, ref sprite.Flags),
            OffsetOf(ref start, ref sprite.Layer),
            OffsetOf(ref start, ref sprite.Order),
            OffsetOf(ref start, ref sprite.Material),
            OffsetOf(ref start, ref sprite.MaterialData),
            OffsetOf(ref start, ref sprite.PickId),
        ];
        var actual = new (string Name, Type Type, int Offset)[fields.Length];
        for (int i = 0; i < fields.Length; i++)
        {
            // The offset of the field declared i-th, looked up by its name in the order the note lists them.
            int noteIndex = Array.FindIndex(expected, e => e.Name == fields[i].Name);
            actual[i] = (fields[i].Name, fields[i].FieldType, noteIndex < 0 ? -1 : offsets[noteIndex]);
        }

        Assert.Equal(expected, actual);
        Assert.All(fields, static field => Assert.True(field.IsPublic && !field.IsInitOnly, field.Name));
        Assert.Equal(88, Unsafe.SizeOf<Sprite2D>());
    }

    [Fact]
    public void IsUnmanaged()
    {
        Assert.True(typeof(Sprite2D).IsValueType);
        Assert.False(RuntimeHelpers.IsReferenceOrContainsReferences<Sprite2D>());
    }

    [Fact]
    public void Default_BuiltInMaterialLayerZero()
    {
        Sprite2D sprite = default;

        Assert.True(sprite.Material.IsDefault);
        Assert.Equal(default, sprite.Material);
        Assert.Equal(0, sprite.Layer.Value);
        Assert.Equal(0, sprite.Order);
        Assert.Equal(0u, sprite.Color);
        Assert.Equal(SpriteFlags.None, sprite.Flags);
        Assert.True(sprite.Texture.IsNull);
        Assert.Equal(0u, sprite.MaterialData);
        Assert.Equal(0ul, sprite.PickId);

        // The remarks' warning: the default transform is the zero matrix, not the identity.
        Assert.Equal(default, sprite.Transform);
        Assert.NotEqual(Matrix3x2.Identity, sprite.Transform);
        Assert.Equal(default, sprite.Uv);
        Assert.Equal(default, sprite.Quad);
    }

    [Fact]
    public void Fields_HoldWhatIsWritten()
    {
        // Distinct non-zero values per field, every bit of the small fields set somewhere, so overlapping or
        // truncated storage shows.
        Sprite2D sprite = default;
        sprite.Transform = new Matrix3x2(1f, 2f, 3f, 4f, 5f, 6f);
        sprite.Texture = Unsafe.BitCast<ulong, TextureViewHandle>(0x0000_0007_0000_0009ul);
        sprite.Uv = new Rect2D(0.125f, 0.25f, 0.5f, 0.75f);
        sprite.Quad = new Rect2D(-6f, -15f, 12f, 14f);
        sprite.Color = 0x8040_20FFu;
        sprite.Flags = SpriteFlags.FlipX | SpriteFlags.FlipY;
        sprite.Layer = new RenderLayer(63);
        sprite.Order = short.MinValue;
        sprite.Material = new MaterialHandle(0xFFFF, 0x8000);
        sprite.MaterialData = 0xDEAD_BEEFu;
        sprite.PickId = ulong.MaxValue - 1;

        Assert.Equal(new Matrix3x2(1f, 2f, 3f, 4f, 5f, 6f), sprite.Transform);
        Assert.Equal(0x0000_0007_0000_0009ul, Unsafe.BitCast<TextureViewHandle, ulong>(sprite.Texture));
        Assert.Equal(new Rect2D(0.125f, 0.25f, 0.5f, 0.75f), sprite.Uv);
        Assert.Equal(new Rect2D(-6f, -15f, 12f, 14f), sprite.Quad);
        Assert.Equal(0x8040_20FFu, sprite.Color);
        Assert.Equal(SpriteFlags.FlipX | SpriteFlags.FlipY, sprite.Flags);
        Assert.Equal(63, sprite.Layer.Value);
        Assert.Equal(short.MinValue, sprite.Order);
        Assert.Equal(new MaterialHandle(0xFFFF, 0x8000), sprite.Material);
        Assert.Equal(0xDEAD_BEEFu, sprite.MaterialData);
        Assert.Equal(ulong.MaxValue - 1, sprite.PickId);
    }

    [Fact]
    public void Access_DoesNotAllocate()
    {
        // Warm-up: every measured access once, so first-use runtime work stays outside the window. A collection
        // between warm-up and the window rebuilds any cache that only a weak handle keeps.
        _ = Exercise(1);
        GC.Collect();
        long before = GC.GetAllocatedBytesForCurrentThread();

        long checksum = Exercise(1_000);

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0, allocated);
        Assert.NotEqual(0, checksum);
    }

    private static int OffsetOf<T>(ref byte start, ref T field)
        => (int)Unsafe.ByteOffset(ref start, ref Unsafe.As<T, byte>(ref field));

    // Makes a sprite, writes every field, copies it through a span the way a packet holds entries, and reads every
    // field back, folding each into the checksum.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static long Exercise(int rounds)
    {
        Span<Sprite2D> entries = stackalloc Sprite2D[2];
        long checksum = 0;
        for (int i = 0; i < rounds; i++)
        {
            Sprite2D sprite = default;
            sprite.Transform = Matrix3x2.CreateTranslation(i, 1f);
            sprite.Texture = Unsafe.BitCast<ulong, TextureViewHandle>((ulong)i << 32);
            sprite.Uv = new Rect2D(0f, 0f, 1f, i);
            sprite.Quad = new Rect2D(-1f, -1f, 2f, i);
            sprite.Color = 0xFFFF_FFFFu - (uint)i;
            sprite.Flags = (SpriteFlags)(i & 3);
            sprite.Layer = new RenderLayer(i & 63);
            sprite.Order = (short)i;
            sprite.Material = new MaterialHandle((ushort)i, 1);
            sprite.MaterialData = (uint)i;
            sprite.PickId = (ulong)i + 1;
            entries[i & 1] = sprite;

            ref Sprite2D read = ref entries[i & 1];
            checksum += (long)(read.Transform.M31 + read.Uv.Height + read.Quad.Height);
            checksum += read.Texture.GetHashCode() + read.Color + (byte)read.Flags + read.Layer.Value + read.Order;
            checksum += read.Material.GetHashCode() + read.MaterialData + (long)read.PickId;
        }

        return checksum;
    }
}
