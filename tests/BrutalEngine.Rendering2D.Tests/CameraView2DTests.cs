using System;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using BrutalEngine.Graphics;
using Xunit;

namespace BrutalEngine.Rendering2D.Tests;

public sealed class CameraView2DTests
{
    // Written from docs/design/rendering2d.md section 2, in the note's order.
    private static readonly (string Name, Type Type)[] _expectedProperties =
    [
        ("WorldToClip", typeof(Matrix3x2)),
        ("WorldToPixels", typeof(Matrix3x2)),
        ("PixelsToWorld", typeof(Matrix3x2)),
        ("VisibleBounds", typeof(Rect2D)),
        ("Viewport", typeof(ScissorRect)),
        ("Area", typeof(ScissorRect)),
        ("VirtualWidth", typeof(int)),
        ("VirtualHeight", typeof(int)),
        ("UpscaleFactor", typeof(float)),
        ("SubpixelOffset", typeof(Vector2)),
    ];

    [Fact]
    public void Properties_MatchTheNote()
    {
        // Every instance property, public or not, in declaration order (metadata tokens follow it).
        PropertyInfo[] properties = typeof(CameraView2D).GetProperties(
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        Array.Sort(properties, static (a, b) => a.MetadataToken.CompareTo(b.MetadataToken));
        var actual = new (string, Type)[properties.Length];
        for (int i = 0; i < properties.Length; i++)
        {
            actual[i] = (properties[i].Name, properties[i].PropertyType);
        }

        Assert.Equal(_expectedProperties, actual);
        foreach (PropertyInfo property in properties)
        {
            Assert.True(property.GetMethod is { IsPublic: true }, property.Name);
            Assert.True(property.SetMethod is { IsPublic: true }, property.Name);
            Assert.Contains(typeof(IsExternalInit), property.SetMethod!.ReturnParameter.GetRequiredCustomModifiers());
        }
    }

    [Fact]
    public void Fields_OneBackingFieldPerProperty()
    {
        // The state is exactly the ten properties: a hidden field would change equality and the size.
        FieldInfo[] fields = typeof(CameraView2D).GetFields(
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        Array.Sort(fields, static (a, b) => a.MetadataToken.CompareTo(b.MetadataToken));
        var actual = new Type[fields.Length];
        for (int i = 0; i < fields.Length; i++)
        {
            actual[i] = fields[i].FieldType;
        }

        Type[] expected = Array.ConvertAll(_expectedProperties, static p => p.Type);
        Assert.Equal(expected, actual);
        Assert.True(typeof(CameraView2D).IsDefined(typeof(IsReadOnlyAttribute), inherit: false));
        Assert.False(RuntimeHelpers.IsReferenceOrContainsReferences<CameraView2D>());
    }

    [Fact]
    public void Default_ZeroMatricesAndRectangles()
    {
        CameraView2D view = default;

        Assert.Equal(default, view.WorldToClip);
        Assert.Equal(default, view.WorldToPixels);
        Assert.Equal(default, view.PixelsToWorld);
        Assert.NotEqual(Matrix3x2.Identity, view.WorldToClip);
        Assert.Equal(default, view.VisibleBounds);
        Assert.Equal(default, view.Viewport);
        Assert.Equal(default, view.Area);
        Assert.Equal(0, view.VirtualWidth);
        Assert.Equal(0, view.VirtualHeight);
        Assert.Equal(0f, view.UpscaleFactor);
        Assert.Equal(Vector2.Zero, view.SubpixelOffset);
    }

    [Fact]
    public void Init_EachProperty_ReadsBackItsOwnValue()
    {
        CameraView2D view = Sample();

        Assert.Equal(new Matrix3x2(1f, 2f, 3f, 4f, 5f, 6f), view.WorldToClip);
        Assert.Equal(new Matrix3x2(7f, 8f, 9f, 10f, 11f, 12f), view.WorldToPixels);
        Assert.Equal(new Matrix3x2(13f, 14f, 15f, 16f, 17f, 18f), view.PixelsToWorld);
        Assert.Equal(new Rect2D(-1f, -2f, 3f, 4f), view.VisibleBounds);
        Assert.Equal(new ScissorRect(1, 2, 3, 4), view.Viewport);
        Assert.Equal(new ScissorRect(5, 6, 7, 8), view.Area);
        Assert.Equal(320, view.VirtualWidth);
        Assert.Equal(180, view.VirtualHeight);
        Assert.Equal(3f, view.UpscaleFactor);
        Assert.Equal(new Vector2(0.25f, -0.5f), view.SubpixelOffset);
    }

    [Fact]
    public void Equality_SameValues_EqualWithSameHashCode()
    {
        CameraView2D view = Sample();
        CameraView2D same = Sample();

        Assert.True(view.Equals(same));
        Assert.True(view.Equals((object)same));
        Assert.True(view == same);
        Assert.False(view != same);
        Assert.Equal(view.GetHashCode(), same.GetHashCode());
    }

    [Theory]
    [InlineData("WorldToClip")]
    [InlineData("WorldToPixels")]
    [InlineData("PixelsToWorld")]
    [InlineData("VisibleBounds")]
    [InlineData("Viewport")]
    [InlineData("Area")]
    [InlineData("VirtualWidth")]
    [InlineData("VirtualHeight")]
    [InlineData("UpscaleFactor")]
    [InlineData("SubpixelOffset")]
    public void Equality_DiffersOnEachField(string property)
    {
        CameraView2D view = Sample();
        CameraView2D changed = ChangeOne(view, property);

        Assert.False(view.Equals(changed));
        Assert.False(changed.Equals(view));
        Assert.False(view.Equals((object)changed));
        Assert.False(view == changed);
        Assert.True(view != changed);
    }

    [Fact]
    public void Members_DoNotAllocate()
    {
        object boxed = Sample();

        // Warm-up: every measured call once, so first-use runtime work (the equality comparers) stays outside the
        // window. A collection between warm-up and the window rebuilds any cache that only a weak handle keeps.
        _ = Exercise(boxed, 1);
        GC.Collect();
        long before = GC.GetAllocatedBytesForCurrentThread();

        float checksum = Exercise(boxed, 1_000);

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0, allocated);
        Assert.NotEqual(0f, checksum);
    }

    // Distinct non-zero values per property, so a swapped or dropped field shows.
    private static CameraView2D Sample() => new()
    {
        WorldToClip = new Matrix3x2(1f, 2f, 3f, 4f, 5f, 6f),
        WorldToPixels = new Matrix3x2(7f, 8f, 9f, 10f, 11f, 12f),
        PixelsToWorld = new Matrix3x2(13f, 14f, 15f, 16f, 17f, 18f),
        VisibleBounds = new Rect2D(-1f, -2f, 3f, 4f),
        Viewport = new ScissorRect(1, 2, 3, 4),
        Area = new ScissorRect(5, 6, 7, 8),
        VirtualWidth = 320,
        VirtualHeight = 180,
        UpscaleFactor = 3f,
        SubpixelOffset = new Vector2(0.25f, -0.5f),
    };

    private static Matrix3x2 Nudge(Matrix3x2 matrix)
    {
        matrix.M32 += 1f;
        return matrix;
    }

    private static CameraView2D ChangeOne(CameraView2D view, string property) => property switch
    {
        "WorldToClip" => view with { WorldToClip = Nudge(view.WorldToClip) },
        "WorldToPixels" => view with { WorldToPixels = Nudge(view.WorldToPixels) },
        "PixelsToWorld" => view with { PixelsToWorld = Nudge(view.PixelsToWorld) },
        "VisibleBounds" => view with { VisibleBounds = view.VisibleBounds with { Height = 5f } },
        "Viewport" => view with { Viewport = view.Viewport with { Height = 5 } },
        "Area" => view with { Area = view.Area with { Height = 9 } },
        "VirtualWidth" => view with { VirtualWidth = 321 },
        "VirtualHeight" => view with { VirtualHeight = 181 },
        "UpscaleFactor" => view with { UpscaleFactor = 2f },
        "SubpixelOffset" => view with { SubpixelOffset = new Vector2(0.25f, 0.25f) },
        _ => throw new ArgumentOutOfRangeException(nameof(property), property, "Not a CameraView2D property."),
    };

    // Builds a view, then calls every getter, init accessor, equality member and GetHashCode, folding each result
    // into the checksum. ToString is the one member documented as allocating.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static float Exercise(object boxed, int rounds)
    {
        float checksum = 0f;
        for (int i = 0; i < rounds; i++)
        {
            CameraView2D view = Sample() with { VirtualWidth = i, UpscaleFactor = i * 0.5f };
            CameraView2D other = Sample();
            checksum += view.WorldToClip.M11 + view.WorldToPixels.M22 + view.PixelsToWorld.M31;
            checksum += view.VisibleBounds.Width + view.Viewport.Width + view.Area.Height;
            checksum += view.VirtualWidth + view.VirtualHeight + view.UpscaleFactor + view.SubpixelOffset.X;
            checksum += (view.Equals(other) ? 1f : 0f) + (view == other ? 1f : 0f) + (view != other ? 1f : 0f);
            checksum += (view.Equals(boxed) ? 1f : 0f) + (view.GetHashCode() & 0xFF);
        }

        return checksum;
    }
}
