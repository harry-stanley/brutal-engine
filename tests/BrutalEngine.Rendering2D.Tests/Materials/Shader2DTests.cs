using System;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using BrutalEngine.Core;
using BrutalEngine.Graphics;
using BrutalEngine.Rendering2D.Materials;
using Xunit;

namespace BrutalEngine.Rendering2D.Tests.Materials;

public sealed class Shader2DTests
{
    private const string Name = "shaders/dissolve.slang";

    // Every public member, by the name that a WrongThreadException gives. An index of -1 shows that the thread and the
    // disposal are checked before it.
    public static TheoryData<string> Members =>
    [
        "Name", "EntryPointCount", "GetEntryPoint", "GetEntryPoint(-1)", "BindingCount", "GetBinding", "GetBinding(-1)",
        "PushConstantSize", "PushConstantStages", "IsDisposed", "Dispose",
    ];

    [Fact]
    public void Tables_AreReturnedAndCopied()
    {
        ShaderEntryPoint2D[] entryPoints = EntryPoints();
        ShaderBinding2D[] bindings = Bindings();
        Shader2D shader = new(Name, entryPoints, bindings, 12, ShaderStages.Vertex);

        Array.Clear(entryPoints);
        Array.Clear(bindings);

        Assert.Equal((Name, 12, ShaderStages.Vertex, false), (shader.Name, shader.PushConstantSize, shader.PushConstantStages, shader.IsDisposed));
        Assert.Equal(EntryPoints(), Enumerable.Range(0, shader.EntryPointCount).Select(shader.GetEntryPoint));
        Assert.Equal(Bindings(), Enumerable.Range(0, shader.BindingCount).Select(shader.GetBinding));
    }

    [Fact]
    public void NullName_Throws() =>
        Assert.Throws<ArgumentNullException>("name", () => new Shader2D(null!, EntryPoints(), [], 0, ShaderStages.None));

    [Fact]
    public void NoBindings_AreEmpty()
    {
        Shader2D shader = new(Name, EntryPoints(), [], 0, ShaderStages.None);

        Assert.Equal((2, 0), (shader.EntryPointCount, shader.BindingCount));
        Assert.Equal((0, ShaderStages.None), (shader.PushConstantSize, shader.PushConstantStages));
    }

    [Theory]
    [InlineData("EntryPointCount", -1, 2)]
    [InlineData("EntryPointCount", 2, 2)]
    [InlineData("EntryPointCount", int.MinValue, 2)]
    [InlineData("BindingCount", -1, 3)]
    [InlineData("BindingCount", 3, 3)]
    [InlineData("BindingCount", int.MaxValue, 3)]
    [InlineData("BindingCount", 0, 0)]
    public void IndexOutOfRange_Throws(string table, int index, int count)
    {
        // 1,000 characters.
        string name = new string('a', 64) + new string('b', 936);
        Shader2D shader = new(name, EntryPoints(), Bindings().AsSpan(0, table == "BindingCount" ? count : 0), 0, ShaderStages.None);

        ArgumentOutOfRangeException thrown = Assert.Throws<ArgumentOutOfRangeException>(
            () => table == "BindingCount" ? (object)shader.GetBinding(index) : shader.GetEntryPoint(index));

        Assert.Equal(("index", index), (thrown.ParamName, thrown.ActualValue));
        Assert.StartsWith(
            $"The index must be at least 0 and below {table}, which is {count} for shader '{new string('a', 64)}...'. (Parameter 'index')",
            thrown.Message,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Message_KeepsTheNameOnOneLine()
    {
        Shader2D shader = new("a\r\nb\u2028c\u2029d\u202Ee\u0085", EntryPoints(), Bindings(), 0, ShaderStages.None);
        const string Expected = "for shader 'a\\u000D\\u000Ab\\u2028c\\u2029d\\u202Ee\\u0085'.";

        Assert.Contains(Expected, Assert.Throws<ArgumentOutOfRangeException>(() => shader.GetEntryPoint(-1)).Message, StringComparison.Ordinal);
        Assert.Contains(Expected, Assert.Throws<ArgumentOutOfRangeException>(() => shader.GetBinding(-1)).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Shown_EscapesTheseCharactersOnly()
    {
        for (int value = 0; value <= char.MaxValue; value++)
        {
            char c = (char)value;
            bool escaped = char.IsControl(c) || char.IsSurrogate(c) || c is (>= '\u2028' and <= '\u202E') or (>= '\u2066' and <= '\u2069');

            string shown = Shader2D.Shown($"a{c}b");

            Assert.Equal(escaped ? string.Create(CultureInfo.InvariantCulture, $"a\\u{value:X4}b") : $"a{c}b", shown);
        }
    }

    [Fact]
    public void Shown_CutsAt64Characters()
    {
        const string Pair = "\U0001F600"; // two characters
        string a62 = new('a', 62);

        Assert.Equal(string.Empty, Shader2D.Shown(string.Empty));
        Assert.Equal(a62 + "bc", Shader2D.Shown(a62 + "bc"));
        Assert.Equal(a62 + "bc...", Shader2D.Shown(a62 + "bcd"));

        // A pair that ends at the cut stays; one that the cut would split goes whole.
        Assert.Equal(a62 + Pair, Shader2D.Shown(a62 + Pair));
        Assert.Equal(a62 + Pair + "...", Shader2D.Shown(a62 + Pair + "b"));
        Assert.Equal(a62 + "b...", Shader2D.Shown(a62 + "b" + Pair));

        // The cut counts the name's characters, not those that are shown.
        Assert.Equal(string.Concat(Enumerable.Repeat("\\u000A", 64)) + "...", Shader2D.Shown(new string('\n', 1_000)));
    }

    // The set and the number of each binding.
    [Theory]
    [InlineData(new int[] { }, true)]
    [InlineData(new[] { 3, 5 }, true)]
    [InlineData(new[] { 0, 0, 0, 1, 1, 0 }, true)]
    [InlineData(new[] { 0, 9, 1, 2 }, true)]
    [InlineData(new[] { 0, 1, 0, 1 }, false)] // the same one twice
    [InlineData(new[] { 0, 1, 0, 0 }, false)]
    [InlineData(new[] { 1, 0, 0, 9 }, false)]
    [InlineData(new[] { 0, 0, 0, 2, 0, 1 }, false)]
    public void AreInOrder_BySetThenBinding(int[] pairs, bool expected)
    {
        ShaderBinding2D[] bindings = [.. pairs.Chunk(2).Select(pair => new ShaderBinding2D { Set = pair[0], Binding = pair[1] })];

        Assert.Equal(expected, Shader2D.AreInOrder(bindings));
    }

    [Theory]
    [MemberData(nameof(Members))]
    public void Disposed_Members(string member)
    {
        Shader2D shader = Shader();
        shader.Dispose();

        if (member is "Name" or "IsDisposed" or "Dispose")
        {
            Call(shader, member);
        }
        else
        {
            ObjectDisposedException thrown = Assert.Throws<ObjectDisposedException>(() => Call(shader, member));
            Assert.Equal(typeof(Shader2D).FullName, thrown.ObjectName);
        }

        Assert.Equal((Name, true), (shader.Name, shader.IsDisposed));
    }

    [Theory]
    [MemberData(nameof(Members))]
    public void WrongThread_Throws(string member)
    {
        Shader2D shader = Shader();

        AssertWrongThread();
        Assert.False(shader.IsDisposed);

        // The thread is checked before the disposal.
        shader.Dispose();
        AssertWrongThread();

        void AssertWrongThread()
        {
            WrongThreadException thrown = Assert.IsType<WrongThreadException>(RunOnOtherThread(() => Call(shader, member)));
            Assert.Equal("Shader2D." + member.Replace("(-1)", string.Empty, StringComparison.Ordinal), thrown.ApiName);
            Assert.Equal(Environment.CurrentManagedThreadId, thrown.ExpectedThreadId);
        }
    }

    [Fact]
    public void Members_AreEveryPublicMember()
    {
        string[] declared = [.. typeof(Shader2D)
            .GetMembers(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly)
            .Where(member => member is PropertyInfo or MethodInfo { IsSpecialName: false })
            .Select(member => member.Name)
            .Order(StringComparer.Ordinal)];

        Assert.Equal(declared, Members.Select(row => row.Data).Where(name => !name.EndsWith(')')).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Getters_DoNotAllocate()
    {
        Shader2D shader = Shader();
        object boxedEntryPoint = EntryPoints()[1];
        object boxedBinding = Bindings()[2];
        Shader2D warmUp = Shader();
        _ = Exercise(warmUp, boxedEntryPoint, boxedBinding, 3);
        warmUp.Dispose();
        GC.Collect();
        long before = GC.GetAllocatedBytesForCurrentThread();

        long checksum = Exercise(shader, boxedEntryPoint, boxedBinding, 1_000);
        shader.Dispose();

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0, allocated);
        Assert.NotEqual(0, checksum);
    }

    // Every getter of the shader, and every member of the two values except ToString.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static long Exercise(Shader2D shader, object boxedEntryPoint, object boxedBinding, int rounds)
    {
        long checksum = 0;
        for (int i = 0; i < rounds; i++)
        {
            checksum += shader.Name.Length + shader.PushConstantSize + (int)shader.PushConstantStages + (shader.IsDisposed ? 1 : 0);
            for (int j = 0; j < shader.EntryPointCount; j++)
            {
                ShaderEntryPoint2D entryPoint = shader.GetEntryPoint(j) with { Stage = ShaderStages.Fragment };
                (string name, ShaderStages stage) = entryPoint;
                checksum += entryPoint.Name.Length + (int)entryPoint.Stage + name.Length + (int)stage + (entryPoint.GetHashCode() & 0xFF);
                checksum += (entryPoint == new ShaderEntryPoint2D("b", stage) ? 1 : 0) + (entryPoint != default ? 1 : 0) + (entryPoint.Equals(boxedEntryPoint) ? 1 : 0);
            }

            for (int j = 0; j < shader.BindingCount; j++)
            {
                ShaderBinding2D binding = shader.GetBinding(j) with { Count = i };
                checksum += binding.Set + binding.Binding + (int)binding.Type + binding.Count + (int)binding.Visibility + binding.Name.Length;
                checksum += (binding.GetHashCode() & 0xFF) + (binding == default ? 1 : 0) + (binding != default ? 1 : 0) + (binding.Equals(boxedBinding) ? 1 : 0);
            }
        }

        return checksum;
    }

    private static object? Call(Shader2D shader, string member)
    {
        if (member == "Dispose")
        {
            shader.Dispose();
            return null;
        }

        return member switch
        {
            "Name" => shader.Name,
            "EntryPointCount" => shader.EntryPointCount,
            "GetEntryPoint" => shader.GetEntryPoint(0),
            "GetEntryPoint(-1)" => shader.GetEntryPoint(-1),
            "BindingCount" => shader.BindingCount,
            "GetBinding" => shader.GetBinding(0),
            "GetBinding(-1)" => shader.GetBinding(-1),
            "PushConstantSize" => shader.PushConstantSize,
            "PushConstantStages" => shader.PushConstantStages,
            "IsDisposed" => shader.IsDisposed,
            _ => throw new ArgumentOutOfRangeException(nameof(member), member, null),
        };
    }

    // Runs an action on a new thread and returns what it threw, or null.
    private static Exception? RunOnOtherThread(Action action)
    {
        Exception? failure = null;
        Thread thread = new(() => failure = Record.Exception(action));
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(30)));
        return failure;
    }

    private static Shader2D Shader() => new(Name, EntryPoints(), Bindings(), 12, ShaderStages.Vertex);

    private static ShaderEntryPoint2D[] EntryPoints() => [new("material_vertex", ShaderStages.Vertex), new("dissolve", ShaderStages.Fragment)];

    private static ShaderBinding2D[] Bindings() =>
    [
        new() { Set = 0, Binding = 1, Type = BindingType.Sampler, Count = 1, Visibility = ShaderStages.Fragment, Name = "sprites" },
        new() { Set = 1, Binding = 0, Type = BindingType.UniformBuffer, Count = 1, Visibility = ShaderStages.Vertex | ShaderStages.Fragment, Name = "parameters" },
        new() { Set = 1, Binding = 4, Type = BindingType.SampledTexture, Count = 2, Visibility = ShaderStages.Fragment, Name = "noise" },
    ];
}
