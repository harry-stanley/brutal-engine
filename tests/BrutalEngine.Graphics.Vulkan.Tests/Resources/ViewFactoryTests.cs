using BrutalEngine.Core;
using BrutalEngine.Graphics.Vulkan.Devices;
using BrutalEngine.Graphics.Vulkan.Memory;
using BrutalEngine.Graphics.Vulkan.Resources;
using BrutalEngine.Graphics.Vulkan.Tests.Devices;
using BrutalEngine.Graphics.Vulkan.Tests.Memory;
using Xunit;

namespace BrutalEngine.Graphics.Vulkan.Tests.Resources;

/// <summary>
/// The view factory on real devices, every suitable adapter of one shared validated instance
/// (<see cref="GpuResourceFixture"/>): each row compares the instance's validation counts before and after.
/// </summary>
public sealed class ViewFactoryTests(GpuResourceFixture fixture) : IClassFixture<GpuResourceFixture>
{
    // Of a 64x64 texture with 7 mips and 4 layers: the whole texture, one mip of one layer, a layer range of a mip
    // range, and an array of one (the last mip and layer).
    [Theory]
    [Trait("Category", "Gpu")]
    [InlineData(TextureViewDimension.Texture2DArray, 0, 7, 0, 4)]
    [InlineData(TextureViewDimension.Texture2D, 3, 1, 2, 1)]
    [InlineData(TextureViewDimension.Texture2DArray, 1, 2, 1, 2)]
    [InlineData(TextureViewDimension.Texture2DArray, 6, 1, 3, 1)]
    public void Create_Shapes_Succeed(TextureViewDimension dimension, int baseMip, int mips, int baseLayer, int layers)
    {
        TextureViewDescription view = new() { Texture = default, Dimension = dimension, BaseMipLevel = baseMip, MipLevelCount = mips, BaseArrayLayer = baseLayer, ArrayLayerCount = layers, DebugName = "shape" };
        TextureDescription texture = new() { Format = TextureFormat.Rgba8Unorm, Width = 64, Height = 64, MipLevels = 7, ArrayLayers = 4, Usage = TextureUsage.Sampled };
        (long errors, long warnings) = (fixture.Instance.ValidationErrors, fixture.Instance.ValidationWarnings);
        foreach (GpuResourceFixture.Gpu gpu in fixture.Gpus)
        {
            ViewFactory factory = new(gpu.Core, gpu.Gate);
            Assert.Equal(1, CreateAndDestroy(gpu, factory, texture, view));
            Assert.Equal(0, factory.Table.Count);
        }

        Assert.Equal((errors, warnings), (fixture.Instance.ValidationErrors, fixture.Instance.ValidationWarnings));
    }

    // Each depth format the adapter can make a depth target (every Vulkan device must for Depth16Unorm): its views pass validation,
    // which flags a colour aspect on a depth image, and record the depth aspect.
    [Fact]
    [Trait("Category", "Gpu")]
    public void Create_Depth_UsesDepthAspect()
    {
        (long errors, long warnings) = (fixture.Instance.ValidationErrors, fixture.Instance.ValidationWarnings);
        foreach (GpuResourceFixture.Gpu gpu in fixture.Gpus)
        {
            RecordingViews native = new() { Views = new ViewFactory.NativeViews(gpu.Core.Device) };
            ViewFactory factory = new(native, gpu.Core.Naming, gpu.Gate, new ObjectTable<ViewFactory.Entry>());
            int created = 0;
            foreach (TextureFormat format in new[] { TextureFormat.Depth16Unorm, TextureFormat.Depth32Float })
            {
                if ((gpu.Core.GetFormatSupport(format) & FormatSupport.DepthStencilTarget) != 0)
                {
                    TextureDescription texture = new() { Format = format, Width = 32, Height = 32, ArrayLayers = 2, Usage = TextureUsage.DepthStencilTarget };
                    created += CreateAndDestroy(gpu, factory, texture, new TextureViewDescription { Texture = default, Dimension = TextureViewDimension.Texture2DArray, ArrayLayerCount = 2 });

                    // Validation first, so a wrong aspect is shown failing it as well as the recorded value.
                    Assert.Equal((errors, warnings), (fixture.Instance.ValidationErrors, fixture.Instance.ValidationWarnings));
                    Assert.Equal(0x2u, (uint)native.LastView.SubresourceRange.AspectMask);
                }
            }

            Assert.True(created > 0, gpu.Name);
        }
    }

    // On its own device and allocator per adapter, so the layer's report of objects still alive at vkDestroyDevice
    // reaches the counts: a view created and destroyed through the real calls leaves nothing behind.
    [Fact]
    [Trait("Category", "Gpu")]
    public void Destroy_OwnDevice_LeavesNothingAtDeviceDestroy()
    {
        TextureDescription texture = new() { Format = TextureFormat.Rgba8Unorm, Width = 16, Height = 16, Usage = TextureUsage.Sampled };
        (long errors, long warnings) = (fixture.Instance.ValidationErrors, fixture.Instance.ValidationWarnings);
        foreach (GpuDevices.Adapter adapter in GpuDevices.Suitable(fixture.Instance))
        {
            VulkanDeviceCore core = GpuAllocators.CreateDevice(fixture.Instance, adapter, withoutBudget: false);
            VulkanCallGate gate = new();
            Result<VmaHandle> vma = VmaAllocatorFactory.Create(core, gate);
            try
            {
                Assert.True(vma.IsSuccess, $"{adapter.Candidate.Name}: {vma}");
                GpuResourceFixture.Gpu gpu = new(adapter.Candidate.Name, core, vma.Value, gate);
                Assert.Equal(1, CreateAndDestroy(gpu, new ViewFactory(core, gate), texture, ViewFactoryScriptedTests.View(TextureViewDimension.Texture2D, "own device")));
            }
            finally
            {
                if (vma.IsSuccess)
                {
                    vma.Value.Destroy();
                }

                core.Dispose();
            }
        }

        Assert.Equal((errors, warnings), (fixture.Instance.ValidationErrors, fixture.Instance.ValidationWarnings));
    }

    // Creates a texture and a view of it, checks the view is live and real, then destroys both.
    private static int CreateAndDestroy(GpuResourceFixture.Gpu gpu, ViewFactory factory, in TextureDescription texture, in TextureViewDescription view)
    {
        TextureFactory textures = new(gpu.Core, gpu.Vma, gpu.Gate, default);
        Result<ulong> image = textures.Create(texture);
        Assert.True(image.IsSuccess, $"{gpu.Name} {texture}: {image}");
        Assert.True(textures.Table.TryGet(image.Value, out TextureFactory.Entry entry));

        Result<ulong> result = factory.Create(view, entry);

        Assert.True(result.IsSuccess, $"{gpu.Name} {view}: {result}");
        Assert.True(factory.Table.TryGet(result.Value, out ViewFactory.Entry created));
        Assert.Equal(view, created.Description);
        Assert.False(created.View.IsNull());
        Assert.True(factory.Destroy(result.Value));
        Assert.True(textures.Destroy(image.Value));
        return 1;
    }
}
