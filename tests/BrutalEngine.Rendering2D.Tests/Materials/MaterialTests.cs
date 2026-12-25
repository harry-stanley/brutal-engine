using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using BrutalEngine.Core;
using BrutalEngine.Graphics;
using BrutalEngine.Rendering2D.Materials;
using BrutalEngine.Rendering2D.Tests.Rendering;
using Xunit;

namespace BrutalEngine.Rendering2D.Tests.Materials;

/// <summary>Materials, their handles and their end (docs/design/rendering2d-materials.md, section 1).</summary>
public sealed class MaterialTests
{
    private static readonly string[] _stillAnswer = ["Handle", "Name", "IsDisposed", "Dispose"];

    // Every public member, by the name that a WrongThreadException gives.
    private static readonly string[] _members = [.. _stillAnswer, "Kind", "Blend", "Filter", "Shader", "EntryPoint"];

    [Fact]
    public void KeepsItsOptions()
    {
        using RendererRig rig = new();
        MaterialOptions2DTests.Row row = new(rig);
        MaterialParameter2D[] parameters = [Number("edge", 0.25f), Number("Edge", 0.5f)];
        MaterialTextureEntry[] textures = [row.White, new() { Name = "Noise" }];
        MaterialOptions2D options = row.Custom with
        {
            Blend = MaterialBlend.Additive,
            Filter = Filter.Nearest,
            Name = "Dissolve",
            EntryPoint = "dissolve",
            Parameters = parameters,
            Textures = textures,
        };

        Material material = row.Set.Add(options);
        Array.Clear(parameters);
        Array.Clear(textures);

        Assert.Equal((MaterialKind.Custom, MaterialBlend.Additive, Filter.Nearest), (material.Kind, material.Blend, material.Filter));
        Assert.Equal(("Dissolve", "dissolve", false), (material.Name, material.EntryPoint, material.IsDisposed));
        Assert.Same(options.Shader, material.Shader);
        Assert.Equal([Number("edge", 0.25f), Number("Edge", 0.5f)], material.Parameters.ToArray());
        Assert.Equal([row.White, new MaterialTextureEntry { Name = "Noise" }], material.Textures.ToArray());

        // The shader isn't the material's: it can go first.
        options.Shader!.Dispose();
        Assert.Same(options.Shader, material.Shader);
    }

    [Fact]
    public void Lists_AreReadOnce()
    {
        using RendererRig rig = new();
        MaterialOptions2DTests.Row row = new(rig);
        ReadOnceList<MaterialParameter2D> parameters = new([Number("edge", 0.25f)]);
        ReadOnceList<MaterialTextureEntry> textures = new([row.White]);

        Material material = row.Set.Add(row.Custom with { Parameters = parameters, Textures = textures });

        // A second reading would have given an entry without a name, which is a mistake.
        Assert.Equal([Number("edge", 0.25f)], material.Parameters.ToArray());
        Assert.Equal([row.White], material.Textures.ToArray());

        // Reading a list can dispose the set. Nothing is made then.
        parameters = new([Number("edge", 0.25f)], row.Set.Dispose);
        ObjectDisposedException e = Assert.Throws<ObjectDisposedException>(() => row.Set.Add(row.Custom with { Parameters = parameters }));
        Assert.Equal((typeof(MaterialSet2D).FullName, 0, null), (e.ObjectName, row.Set.Table.Count, row.Set.Newest));
    }

    [Theory]
    [InlineData(MaterialKind.BitmapText, "none")]
    [InlineData(MaterialKind.BitmapText, "some")]
    [InlineData(MaterialKind.BitmapText, "all")]
    [InlineData(MaterialKind.SdfText, "none")]
    [InlineData(MaterialKind.SdfText, "some")]
    [InlineData(MaterialKind.SdfText, "all")]
    public void TextKinds(MaterialKind kind, string given)
    {
        using RendererRig rig = new();
        MaterialOptions2DTests.Row row = new(rig);

        // The note's table, with 0 for every value.
        MaterialParameter2D[] expected = kind == MaterialKind.BitmapText
            ? [Declared("shadowOffset", MaterialParameterType.Float2, -64f, 64f), Declared("shadowColor", MaterialParameterType.Color, 0f, 1f)]
            :
            [
                Declared("softness", MaterialParameterType.Float, 0f, 0.25f),
                Declared("dilate", MaterialParameterType.Float, -0.1f, 0.1f),
                Declared("outlineWidth", MaterialParameterType.Float, 0f, 0.25f),
                Declared("outlineColor", MaterialParameterType.Color, 0f, 1f),
                Declared("shadowOffset", MaterialParameterType.Float2, -1f, 1f),
                Declared("shadowSoftness", MaterialParameterType.Float, 0f, 0.25f),
                Declared("shadowColor", MaterialParameterType.Color, 0f, 1f),
            ];
        List<MaterialParameter2D> parameters = [];
        for (int i = expected.Length - 1; i >= 0; i--)
        {
            // Given last first, but kept in the table's order.
            if (given == "all" || (given == "some" && i % 2 == 1))
            {
                (float min, float max) = (expected[i].Min, expected[i].Max);
                expected[i] = expected[i] with { Value = expected[i].Type == MaterialParameterType.Color ? new(0.1f, 0.2f, 0.3f, 0.4f) : expected[i].Type == MaterialParameterType.Float2 ? new(min, max, 0f, 0f) : new(max, 0f, 0f, 0f) };
                parameters.Add(expected[i]);
            }
        }

        Material material = row.Set.Add(new MaterialOptions2D { Kind = kind, Filter = Filter.Nearest, Blend = MaterialBlend.Opaque, Parameters = parameters });
        Material next = row.Set.Add(new MaterialOptions2D { Kind = kind });

        Assert.Equal(expected, material.Parameters.ToArray());
        Assert.Equal(expected.Select(each => each with { Value = default }), next.Parameters.ToArray());
        Assert.Equal((kind, MaterialBlend.Opaque, Filter.Nearest), (material.Kind, material.Blend, material.Filter));
        Assert.Equal((null, "", 0), (material.Shader, material.EntryPoint, material.Textures.Length));
        Assert.Throws<ArgumentException>(() => row.Set.Add(new MaterialOptions2D { Kind = kind, Shader = row.Custom.Shader }));
        Assert.Throws<ArgumentException>(() => row.Set.Add(new MaterialOptions2D { Kind = kind, EntryPoint = "main" }));
        Assert.Throws<ArgumentException>(() => row.Set.Add(new MaterialOptions2D { Kind = kind, Textures = [row.White] }));
    }

    [Theory]
    [InlineData("live", "itself")]
    [InlineData("the default", null)]
    [InlineData("never given out", null)]
    [InlineData("disposed", null)]
    [InlineData("place used again", null)]
    [InlineData("another set's, equal", "itself")]
    [InlineData("another set's, not here", null)]
    public void TryGet(string which, string? found)
    {
        using RendererRig rig = new();
        MaterialOptions2DTests.Row row = new(rig);
        MaterialSet2D other = row.Foreign.Set!;
        Material first = row.Set.Add(row.Text);
        Material material = row.Set.Add(row.Custom);
        Material[] others = [.. Enumerable.Range(0, 3).Select(_ => other.Add(row.Text))];
        MaterialHandle handle = which switch
        {
            "the default" => default,
            "never given out" => new MaterialHandle(3, 1),
            "another set's, equal" => others[1].Handle,
            "another set's, not here" => others[2].Handle,
            _ => material.Handle,
        };
        if (which is "disposed" or "place used again")
        {
            material.Dispose();
        }

        Material? next = which == "place used again" ? row.Set.Add(row.Text) : null;

        Assert.Equal(found is not null, row.Set.TryGet(handle, out Material? got));
        Assert.Same(found is null ? null : material, got);

        // The others are where they were, and a place used again has a handle of its own.
        Assert.True(row.Set.TryGet(first.Handle, out got));
        Assert.Same(first, got);
        if (next is not null)
        {
            Assert.Equal((new MaterialHandle(2, 1), new MaterialHandle(2, 2)), (handle, next.Handle));
            Assert.True(row.Set.TryGet(next.Handle, out got));
            Assert.Same(next, got);
        }
    }

    // 0 to 4 are the materials in the order they were made.
    [Theory]
    [InlineData("the material twice", new[] { 2, 2 }, new[] { 4, 3, 1, 0 })]
    [InlineData("the newest", new[] { 4 }, new[] { 3, 2, 1, 0 })]
    [InlineData("the oldest", new[] { 0 }, new[] { 4, 3, 2, 1 })]
    [InlineData("some", new[] { 1, 3, 4 }, new[] { 2, 0 })]
    [InlineData("all", new[] { 0, 4, 2, 1, 3 }, new int[0])]
    [InlineData("the set", new int[0], new[] { 4, 3, 2, 1, 0 })]
    [InlineData("the renderer", new int[0], new[] { 4, 3, 2, 1, 0 })]
    public void Dispose(string what, int[] disposed, int[] left)
    {
        using RendererRig rig = new();
        MaterialOptions2DTests.Row row = new(rig);
        Material[] materials = [.. Enumerable.Range(0, 5).Select(_ => row.Set.Add(row.Custom))];
        MaterialHandle[] handles = [.. materials.Select(material => material.Handle)];

        foreach (int i in disposed)
        {
            materials[i].Dispose();
            Assert.False(row.Set.TryGet(handles[i], out _));
            Assert.Null(materials[i].Older);
        }

        // The set still knows the others, newest first.
        List<Material> known = [];
        for (Material? material = row.Set.Newest; material is not null; material = material.Older)
        {
            known.Add(material);
        }

        Assert.Equal(left.Select(i => materials[i]), known);
        Assert.Equal(left.Length, row.Set.Table.Count);
        Assert.All(left, i => Assert.False(materials[i].IsDisposed));

        // And disposes them, in that order: a table gives out the place freed last first.
        MaterialSet2D set = row.Set;
        ((IDisposable)(what == "the renderer" ? rig.Renderer : set)).Dispose();
        Assert.Equal((0, null, null), (set.Table.Count, set.Newest, rig.Renderer.Materials));
        Assert.All(materials, material => Assert.True(material.IsDisposed));
        Assert.Equal(left.Reverse().Select(i => handles[i].Index), left.Select(_ => set.Table.Add(materials[0]).Index));

        // Then their own calls do nothing, and which members still answer doesn't depend on who disposed them.
        for (int i = 0; i < materials.Length; i++)
        {
            Material material = materials[i];
            material.Dispose();
            Assert.Equal((handles[i], "Material", true), (material.Handle, material.Name, material.IsDisposed));
            Assert.All(_members.Except(_stillAnswer), member => Assert.Equal(
                typeof(Material).FullName, Assert.Throws<ObjectDisposedException>(() => Call(material, member)).ObjectName));
        }

        Assert.Equal(typeof(MaterialSet2D).FullName, Assert.Throws<ObjectDisposedException>(() => set.TryGet(default, out _)).ObjectName);
        Assert.Equal(typeof(MaterialSet2D).FullName, Assert.Throws<ObjectDisposedException>(() => set.Add(null!)).ObjectName);
    }

    [Fact]
    public void Limit()
    {
        using RendererRig rig = new();
        using MaterialSet2D set = MaterialSet2D.Create(new MaterialSet2DOptions { Renderer = rig.Renderer, MaxMaterials = 2 }).Value;
        MaterialOptions2D options = new() { Kind = MaterialKind.BitmapText };
        Material first = set.Add(options);
        Material second = set.Add(options);

        // The options are checked before the limit.
        Assert.Throws<ArgumentException>(() => set.Add(options with { Name = "" }));
        InvalidOperationException e = Assert.Throws<InvalidOperationException>(() => set.Add(options));

        Assert.Contains("MaterialSet2DOptions.MaxMaterials allows 2 ", e.Message, StringComparison.Ordinal);
        Assert.Equal((2, second, first), (set.Table.Count, set.Newest, set.Newest!.Older));
        first.Dispose();
        Material third = set.Add(options);
        Assert.Equal((new MaterialHandle(1, 2), third, second), (third.Handle, set.Newest, third.Older));
        Assert.Throws<InvalidOperationException>(() => set.Add(options));
    }

    [Fact]
    public void ThreadAndAllocation()
    {
        using RendererRig rig = new();
        MaterialOptions2DTests.Row row = new(rig);
        Material material = row.Set.Add(row.Custom);
        Material other = row.Set.Add(row.Custom);
        Assert.Equal(_members.Order(), typeof(Material).GetMembers(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly)
            .Where(member => member is not MethodInfo { IsSpecialName: true }).Select(member => member.Name).Order());

        // The first call of each member is measured too.
        GC.Collect();
        long before = GC.GetAllocatedBytesForCurrentThread();
        int found = Read(row.Set, material);
        other.Dispose();
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal((0L, 1_000), (allocated, found));

        // Another thread changes nothing, and is refused before a disposal or an argument is looked at.
        AssertWrongThread();
        Assert.True(row.Set.TryGet(material.Handle, out _));
        row.Set.Dispose();
        AssertWrongThread();

        void AssertWrongThread()
        {
            Assert.All(_members, member => Assert.Equal($"Material.{member}", OnOtherThread(() => Call(material, member))));
            Assert.Equal("MaterialSet2D.TryGet", OnOtherThread(() => row.Set.TryGet(default, out _)));
            Assert.Equal("MaterialSet2D.Add", OnOtherThread(() => row.Set.Add(null!)));
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int Read(MaterialSet2D set, Material material)
    {
        int found = 0;
        for (int i = 0; i < 1_000; i++)
        {
            bool isRead = material.Kind == MaterialKind.Custom && material.Blend == MaterialBlend.PremultipliedAlpha && material.Filter == Filter.Linear
                && material.Shader is not null && material.EntryPoint.Length == 4 && material.Name.Length == 8 && !material.IsDisposed;
            found += isRead && set.TryGet(material.Handle, out Material? got) && got == material && !set.TryGet(default, out _) ? 1 : 0;
        }

        return found;
    }

    private static object? Call(Material material, string member)
    {
        switch (member)
        {
            case "Dispose":
                material.Dispose();
                return null;
            case "Handle":
                return material.Handle;
            case "Name":
                return material.Name;
            case "IsDisposed":
                return material.IsDisposed;
            case "Kind":
                return material.Kind;
            case "Blend":
                return material.Blend;
            case "Filter":
                return material.Filter;
            case "Shader":
                return material.Shader;
            case "EntryPoint":
                return material.EntryPoint;
            default:
                throw new ArgumentOutOfRangeException(nameof(member), member, "Not a Material member.");
        }
    }

    // The member that a WrongThreadException names, or null when nothing was thrown.
    private static string? OnOtherThread(Action action)
    {
        Exception? failure = null;
        Thread thread = new(() => failure = Record.Exception(action));
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(30)), "The other thread didn't finish.");
        return (failure as WrongThreadException)?.ApiName;
    }

    private static MaterialParameter2D Number(string name, float value) => new() { Name = name, Max = 1f, Value = new Vector4(value, 0f, 0f, 0f) };

    private static MaterialParameter2D Declared(string name, MaterialParameterType type, float min, float max) =>
        new() { Name = name, Type = type, Min = min, Max = max };

    // Gives its items to the first reader and default ones to every later one.
    internal sealed class ReadOnceList<T>(T[] items, Action? onRead = null) : IReadOnlyList<T>
        where T : struct
    {
        private bool _read;

        public int Count => items.Length;

        public T this[int index] => ((IEnumerable<T>)[.. this]).ElementAt(index);

        public IEnumerator<T> GetEnumerator()
        {
            T[] given = _read ? new T[items.Length] : items;
            _read = true;
            onRead?.Invoke();
            return ((IEnumerable<T>)given).GetEnumerator();
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
