using System;
using Brutal.VulkanApi;
using BrutalEngine.Core;
using BrutalEngine.Graphics.Vulkan.Devices;
using BrutalEngine.Graphics.Vulkan.Resources;
using Xunit;

namespace BrutalEngine.Graphics.Vulkan.Tests.Resources;

/// <summary>
/// The view factory's own rules over a scripted native seam; <see cref="ViewSamplerScriptedTests"/> has the rules it
/// shares with the sampler factory and <see cref="ViewFactoryTests"/> the real-driver rows.
/// </summary>
public sealed unsafe class ViewFactoryScriptedTests
{
    internal static readonly TextureFactory.Entry Texture = new(
        new VkImage(0x77),
        default,
        new TextureDescription { Format = TextureFormat.Rgba8UnormSrgb, Width = 64, Height = 64, MipLevels = 7, ArrayLayers = 6, Usage = TextureUsage.Sampled });

    [Fact]
    public void Create_Description_FillsTheCreateInfo()
    {
        RecordingViews native = new();
        ViewFactory factory = Factory(native);
        TextureViewDescription description = View(TextureViewDimension.Texture2DArray) with { BaseMipLevel = 2, MipLevelCount = 3, BaseArrayLayer = 1, ArrayLayerCount = 4 };

        Result<ulong> result = factory.Create(description, Texture);

        // Literals from the Vulkan specification: IMAGE_VIEW_CREATE_INFO 15 (sType, the first field, internal in
        // BRUTAL), VIEW_TYPE_2D_ARRAY 5, R8G8B8A8_SRGB 43, SWIZZLE_IDENTITY 0, ASPECT_COLOR 0x1.
        VkImageViewCreateInfo info = native.LastView;
        Assert.Equal(15, *(int*)&info);
        Assert.True(info.Next == null);
        Assert.Equal((0u, 0x77, 5, 43), ((uint)info.Flags, info.Image.VkHandle, (int)info.ViewType, (int)info.Format));
        Assert.Equal((0, 0, 0, 0), ((int)info.Components.R, (int)info.Components.G, (int)info.Components.B, (int)info.Components.A));
        VkImageSubresourceRange range = info.SubresourceRange;
        Assert.Equal((0x1u, 2, 3, 1, 4), ((uint)range.AspectMask, range.BaseMipLevel, range.LevelCount, range.BaseArrayLayer, range.LayerCount));
        Assert.True(factory.Table.TryGet(result.Value, out ViewFactory.Entry entry));
        Assert.Equal(new ViewFactory.Entry(new VkImageView(native.LastCreated), description), entry);
    }

    // VIEW_TYPE_2D 1, VIEW_TYPE_2D_ARRAY 5.
    [Theory]
    [InlineData(TextureViewDimension.Texture2D, 1)]
    [InlineData(TextureViewDimension.Texture2DArray, 5)]
    public void Create_EveryDimension_MapsItsViewType(TextureViewDimension dimension, int expected)
    {
        RecordingViews native = new();

        Assert.True(Factory(native).Create(View(dimension), Texture).IsSuccess);

        Assert.Equal(expected, (int)native.LastView.ViewType);
    }

    // The texture's own format (FormatTable, whose literals FormatTableTests pins), and ASPECT_DEPTH 0x2 for the two
    // depth formats, ASPECT_COLOR 0x1 for the rest.
    [Theory]
    [MemberData(nameof(TextureFactoryScriptedTests.EveryFormat), MemberType = typeof(TextureFactoryScriptedTests))]
    public void Create_EveryFormat_UsesItAndItsAspect(TextureFormat format)
    {
        RecordingViews native = new();
        TextureFactory.Entry texture = Texture with { Description = Texture.Description with { Format = format } };

        Assert.True(Factory(native).Create(View(TextureViewDimension.Texture2D), texture).IsSuccess);

        uint aspect = format is TextureFormat.Depth16Unorm or TextureFormat.Depth32Float ? 0x2u : 0x1u;
        Assert.Equal((FormatTable.ToVk(format), aspect), (native.LastView.Format, (uint)native.LastView.SubresourceRange.AspectMask));
    }

    // Below the range, past the last member, and a texture whose format is Undefined.
    [Theory]
    [InlineData(-1, TextureFormat.Rgba8Unorm, "description.Dimension")]
    [InlineData(2, TextureFormat.Rgba8Unorm, "description.Dimension")]
    [InlineData(0, TextureFormat.Undefined, "format")]
    public void Create_Undefined_ThrowsBeforeAnyCall(int dimension, TextureFormat format, string parameter)
    {
        VulkanFaultInjector faults = new();
        faults.FailNth(VulkanCall.CreateImageView, 1, VkResult.ErrorOutOfHostMemory);
        RecordingViews native = new();
        ViewFactory factory = Factory(native, new VulkanCallGate { Faults = faults });
        TextureFactory.Entry texture = Texture with { Description = Texture.Description with { Format = format } };

        ArgumentOutOfRangeException error = Assert.Throws<ArgumentOutOfRangeException>(() => factory.Create(View((TextureViewDimension)dimension), texture));

        Assert.Equal(parameter, error.ParamName);
        Assert.Equal((0, 0), (native.CreateCalls, factory.Table.Count));

        // The check ran before the gate, so the fault is still pending for the next valid creation.
        Assert.Equal(ErrorKind.OutOfMemory, factory.Create(View(TextureViewDimension.Texture2D), Texture).Error.Kind);
    }

    [Fact]
    public void Constructor_NullArguments_Throw()
    {
        RecordingViews native = new();
        VulkanCallGate gate = new();
        DebugNames.Naming naming = new(true, gate, default);
        ObjectTable<ViewFactory.Entry> table = new();

        Assert.Throws<ArgumentNullException>("native", () => new ViewFactory(null!, naming, gate, table));
        Assert.Throws<ArgumentNullException>("naming", () => new ViewFactory(native, null!, gate, table));
        Assert.Throws<ArgumentNullException>("gate", () => new ViewFactory(native, naming, null!, table));
        Assert.Throws<ArgumentNullException>("table", () => new ViewFactory(native, naming, gate, null!));
        Assert.Throws<ArgumentNullException>("core", () => new ViewFactory(null!, gate));
    }

    internal static TextureViewDescription View(TextureViewDimension dimension, string? name = null) =>
        new() { Texture = default, Dimension = dimension, DebugName = name };

    internal static ViewFactory Factory(RecordingViews native, VulkanCallGate? gate = null)
    {
        gate ??= new VulkanCallGate();
        return new ViewFactory(native, new DebugNames.Naming(true, gate, default), gate, new ObjectTable<ViewFactory.Entry>());
    }
}
