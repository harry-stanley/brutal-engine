using System;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using Xunit;

namespace BrutalEngine.Rendering2D.Tests;

public sealed class Camera2DTests
{
    [Fact]
    public void Fields_MatchTheNote()
    {
        // Written from docs/design/rendering2d.md section 2, in the note's order. Every instance field, public or not,
        // so a hidden field fails as well as a renamed, retyped or moved one. Field metadata tokens follow declaration
        // order.
        (string, Type)[] expected =
        [
            ("Position", typeof(Vector2)),
            ("Rotation", typeof(float)),
            ("Zoom", typeof(float)),
            ("Scaling", typeof(CameraScaling)),
            ("ReferenceSize", typeof(Vector2)),
            ("PixelsPerUnit", typeof(float)),
            ("Limits", typeof(Rect2D)),
            ("SubpixelSmoothing", typeof(bool)),
        ];
        FieldInfo[] fields = typeof(Camera2D).GetFields(
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        Array.Sort(fields, static (a, b) => a.MetadataToken.CompareTo(b.MetadataToken));

        var actual = new (string, Type)[fields.Length];
        for (int i = 0; i < fields.Length; i++)
        {
            actual[i] = (fields[i].Name, fields[i].FieldType);
        }

        Assert.Equal(expected, actual);
        Assert.All(fields, static field => Assert.True(field.IsPublic && !field.IsInitOnly, field.Name));
    }

    [Fact]
    public void IsUnmanaged()
    {
        Assert.True(typeof(Camera2D).IsValueType);
        Assert.False(RuntimeHelpers.IsReferenceOrContainsReferences<Camera2D>());
    }

    [Fact]
    public void Default_ScreenZoomOneRestZero()
    {
        Camera2D camera = Camera2D.Default;

        Assert.Equal(Vector2.Zero, camera.Position);
        Assert.Equal(0f, camera.Rotation);
        Assert.Equal(1f, camera.Zoom);
        Assert.Equal(CameraScaling.Screen, camera.Scaling);
        Assert.Equal(Vector2.Zero, camera.ReferenceSize);
        Assert.Equal(0f, camera.PixelsPerUnit);
        Assert.Equal(default, camera.Limits);
        Assert.True(camera.Limits.IsEmpty);
        Assert.False(camera.SubpixelSmoothing);
        Assert.Equal(camera, Camera2D.Default);
    }

    [Fact]
    public void Default_WritesToTheReadValue_DoNotChangeTheNextRead()
    {
        Camera2D camera = Camera2D.Default;
        camera.Zoom = 4f;
        camera.Position = new Vector2(3f, 5f);
        camera.Scaling = CameraScaling.PixelPerfect;

        Camera2D next = Camera2D.Default;

        Assert.Equal(1f, next.Zoom);
        Assert.Equal(Vector2.Zero, next.Position);
        Assert.Equal(CameraScaling.Screen, next.Scaling);
    }

    [Fact]
    public void Default_IsAGetOnlyPropertyWithNoStaticField()
    {
        // The static-state rule: Default is computed on every read, never kept in a static field.
        PropertyInfo? property = typeof(Camera2D).GetProperty(nameof(Camera2D.Default), BindingFlags.Static | BindingFlags.Public);

        Assert.NotNull(property);
        Assert.NotNull(property.GetMethod);
        Assert.Null(property.SetMethod);
        Assert.Empty(typeof(Camera2D).GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic));
    }

    [Fact]
    public void Default_ZeroValue_HasZeroZoom()
    {
        // The remarks' warning: default(Camera2D) isn't Default.
        Camera2D camera = default;

        Assert.Equal(0f, camera.Zoom);
        Assert.Equal(CameraScaling.Screen, camera.Scaling);
    }

    [Fact]
    public void Members_DoNotAllocate()
    {
        // Warm-up: every measured call once, so first-use runtime work stays outside the window.
        _ = Exercise(1);
        GC.Collect();
        long before = GC.GetAllocatedBytesForCurrentThread();

        float checksum = Exercise(1_000);

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0, allocated);
        Assert.NotEqual(0f, checksum);
    }

    // Reads Default and writes and reads every field, folding each into the checksum.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static float Exercise(int rounds)
    {
        float checksum = 0f;
        for (int i = 0; i < rounds; i++)
        {
            Camera2D camera = Camera2D.Default;
            camera.Position += new Vector2(i, 1f);
            camera.Rotation += 0.5f;
            camera.Zoom *= 2f;
            camera.Scaling = (CameraScaling)(i % 5);
            camera.ReferenceSize = new Vector2(320f, 180f);
            camera.PixelsPerUnit = 16f;
            camera.Limits = new Rect2D(0f, 0f, 100f, 50f);
            camera.SubpixelSmoothing = (i & 1) == 0;

            checksum += camera.Position.X + camera.Position.Y + camera.Rotation + camera.Zoom + (float)camera.Scaling;
            checksum += camera.ReferenceSize.X + camera.PixelsPerUnit + camera.Limits.Width;
            checksum += camera.SubpixelSmoothing ? 1f : 0f;
        }

        return checksum;
    }
}
