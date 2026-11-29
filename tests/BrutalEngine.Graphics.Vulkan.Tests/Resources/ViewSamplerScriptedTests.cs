using System;
using System.Text;
using Brutal.VulkanApi;
using BrutalEngine.Core;
using BrutalEngine.Graphics.Vulkan.Devices;
using BrutalEngine.Graphics.Vulkan.Resources;
using Xunit;

namespace BrutalEngine.Graphics.Vulkan.Tests.Resources;

/// <summary>
/// The rules every factory of <see cref="Kinds"/> shares, each row run on each over a scripted native seam, so the
/// failure, cleanup and naming rows hold on every host: each factory carries its own copy of the code.
/// </summary>
public sealed class ViewSamplerScriptedTests
{
    /// <summary>The factories the rows run on, by the name the string <c>Of</c> takes.</summary>
    internal static readonly string[] Kinds = ["view", "sampler"];

    // A factory, a native result, the kind section 6 gives it, and whether the gate is marked lost.
    public static TheoryData<string, VkResult, ErrorKind, bool> Failures => Each<VkResult, ErrorKind, bool>(
        (VkResult.ErrorOutOfDeviceMemory, ErrorKind.OutOfMemory, false),
        (VkResult.ErrorOutOfHostMemory, ErrorKind.OutOfMemory, false),
        (VkResult.ErrorDeviceLost, ErrorKind.Unavailable, true),
        (VkResult.ErrorUnknown, ErrorKind.Native, false));

    // A name once; none for null or empty, or without naming; a long one cut before a 3-byte character straddling byte
    // 255 (254 bytes kept), or kept whole when the character ends at byte 254, exactly the limit (255 bytes).
    public static TheoryData<string, object?, bool, object?> Names => Each<object?, bool, object?>(
        ("name \u00E9", true, "name \u00E9"),
        (null, true, null),
        ("", true, null),
        ("unnamed", false, null),
        (254, true, 254),
        (252, true, 255));

    [Theory]
    [MemberData(nameof(Failures))]
    public void Create_NativeFailure_ReturnsTheGatesError(string which, VkResult code, ErrorKind kind, bool lost)
    {
        RecordingViews native = new() { CreateResult = code };
        VulkanCallGate gate = new();
        Kind factory = Of(which, native, gate);

        Result<ulong> result = factory.Create("failed");

        Assert.Equal(new EngineError(kind, factory.Failed, (int)code), result.Error);
        Assert.Equal((lost, 1, 0), (gate.IsLost, native.CreateCalls, factory.Count()));
        Assert.Empty(native.Destroyed);
        Assert.Empty(native.ObjectNames);
    }

    [Theory]
    [MemberData(nameof(EachKind))]
    public void Create_TableExhausted_DestroysTheNewObjectAndThrows(string kind)
    {
        RecordingViews native = new();
        Kind factory = Of(kind, native, maxSlots: 1);
        Assert.True(factory.Create(null).IsSuccess);

        Assert.Throws<InvalidOperationException>(() => factory.Create("second"));

        Assert.Equal((2, 1), (native.CreateCalls, factory.Count()));
        Assert.Equal([native.LastCreated], native.Destroyed);
        Assert.Empty(native.ObjectNames);
    }

    [Theory]
    [MemberData(nameof(Names))]
    public void Create_Name_AppliedOnce(string kind, object? name, bool naming, object? expected)
    {
        string? text = name is int prefix ? new string('a', prefix) + "\u20AC" + "zz" : (string?)name;
        string? kept = expected is int bytes ? Encoding.UTF8.GetString(Encoding.UTF8.GetBytes(text!), 0, bytes) : (string?)expected;
        RecordingViews native = new();
        Kind factory = Of(kind, native, naming: naming);

        Assert.True(factory.Destroy(factory.Create(text).Value));

        Assert.Equal(kept is null ? [] : [(factory.Type, (ulong)native.LastCreated, kept)], native.ObjectNames);
    }

    [Theory]
    [MemberData(nameof(EachKind))]
    public void Destroy_LiveId_DestroysOnce(string kind)
    {
        RecordingViews native = new();
        Kind factory = Of(kind, native);
        ulong first = factory.Create(null).Value;
        nint created = native.LastCreated;
        ulong second = factory.Create(null).Value;

        Assert.True(factory.Destroy(first));
        Assert.False(factory.Destroy(first));
        Assert.False(factory.Destroy(0));
        Assert.False(factory.Destroy((1UL << 32) | 9));

        Assert.Equal([created], native.Destroyed);
        Assert.Equal(1, factory.Count());
        Assert.True(factory.Destroy(second));
    }

    public static TheoryData<string> EachKind => [.. Kinds];

    /// <summary>
    /// A factory over the seam: <c>"view"</c>, of <see cref="ViewFactoryScriptedTests.Texture"/>, or <c>"sampler"</c>,
    /// on a device with anisotropy up to 16 and no portability subset.
    /// </summary>
    internal static Kind Of(string kind, RecordingViews native, VulkanCallGate? gate = null, int maxSlots = HandleAllocator.MaxSlotLimit, bool naming = true)
    {
        gate ??= new VulkanCallGate();
        DebugNames.Naming names = new(naming, gate, default);
        return kind switch
        {
            "view" => Of(new ViewFactory(native, names, gate, new ObjectTable<ViewFactory.Entry>(maxSlots)), ViewFactoryScriptedTests.Texture),
            "sampler" => Of(new SamplerFactory(native, names, gate, PortabilityRestrictions.None, SamplerMappingTests.Capabilities(true, 16), new ObjectTable<SamplerFactory.Entry>(maxSlots))),
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Not one of Kinds."),
        };
    }

    /// <summary>A view factory's rows, its views 2D views of <paramref name="texture"/>.</summary>
    internal static Kind Of(ViewFactory views, TextureFactory.Entry texture) =>
        new(name => views.Create(ViewFactoryScriptedTests.View(TextureViewDimension.Texture2D, name), texture), views.Destroy, () => views.Table.Count, VkObjectType.ImageView, VulkanCall.CreateImageView, "vkCreateImageView failed");

    /// <summary>A sampler factory's rows, its samplers default ones.</summary>
    internal static Kind Of(SamplerFactory samplers) =>
        new(name => samplers.Create(new SamplerDescription { DebugName = name }), samplers.Destroy, () => samplers.Table.Count, VkObjectType.Sampler, VulkanCall.CreateSampler, "vkCreateSampler failed");

    private static TheoryData<string, T1, T2, T3> Each<T1, T2, T3>(params (T1, T2, T3)[] rows)
    {
        TheoryData<string, T1, T2, T3> data = [];
        foreach (string kind in Kinds)
        {
            foreach ((T1 a, T2 b, T3 c) in rows)
            {
                data.Add(kind, a, b, c);
            }
        }

        return data;
    }

    /// <summary>One factory: its named creation, its destroy, its table's count, its object type, its native call and that call's failure message.</summary>
    internal sealed record Kind(Func<string?, Result<ulong>> Create, Func<ulong, bool> Destroy, Func<int> Count, VkObjectType Type, VulkanCall Call, string Failed);
}
