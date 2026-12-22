using System;
using System.Collections.Generic;
using System.Linq;
using Brutal.VulkanApi;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
using BrutalEngine.Graphics.Backend;
using BrutalEngine.Graphics.Vulkan.Descriptors;
using BrutalEngine.Graphics.Vulkan.Instances;
using BrutalEngine.Graphics.Vulkan.Resources;
using BrutalEngine.Graphics.Vulkan.Tests.Devices;
using BrutalEngine.Graphics.Vulkan.Tests.Shaders;
using BrutalEngine.Graphics.Vulkan.Tests.Validation;
using Xunit;

namespace BrutalEngine.Graphics.Vulkan.Tests;

// docs/design/graphics-vulkan.md section 12: after a loss every creation returns the loss without calling the driver,
// while destruction still works. The counting seam: every VulkanCall is armed in the fault injector before the member
// runs, and each must still be armed afterwards (FailNth refuses to arm a call whose fault hasn't fired), so any call
// through the gate shows.
public sealed partial class VulkanDeviceTests
{
    public static TheoryData<string> LostMembers => new(
        nameof(VulkanDevice.CreateBuffer),
        nameof(VulkanDevice.CreateTexture),
        nameof(VulkanDevice.CreateTextureView),
        nameof(VulkanDevice.CreateSampler),
        nameof(VulkanDevice.CreateShaderModule),
        nameof(VulkanDevice.CreateBindGroupLayout),
        nameof(VulkanDevice.CreatePipelineLayout),
        nameof(VulkanDevice.CreateGraphicsPipeline),
        nameof(VulkanDevice.CreateComputePipeline),
        nameof(VulkanDevice.SetDebugName),
        nameof(VulkanDevice.CreateBindGroup),
        nameof(VulkanDevice.WaitForFrame),
        nameof(VulkanDevice.IsFrameComplete),
        nameof(VulkanDevice.BeginFrame),
        nameof(VulkanDevice.Execute),
        nameof(VulkanDevice.WaitIdle),
        nameof(VulkanDevice.CreateSwapchain),
        nameof(VulkanDevice.InjectValidationError),
        nameof(VulkanDevice.AcquireImage),
        nameof(VulkanDevice.Present),
        nameof(VulkanDevice.DestroySwapchain),
        nameof(VulkanDevice.DestroySurface));

    [Theory]
    [MemberData(nameof(LostMembers))]
    public void AfterLoss_NoDriverCalls(string member)
    {
        OnEveryAdapter(d =>
        {
            Prepared prepared = Prepare(d, fixture.Raw.Surface);
            LoseDevice(d);
            VulkanFaultInjector faults = ArmEveryCall(d);

            EngineError? error = CallLost(member, d, prepared);

            VulkanCall[] made = [.. Enum.GetValues<VulkanCall>().Where(call => !StillArmed(faults, call))];
            d.Gate.Faults = null;
            Assert.True(made.Length == 0, $"{d.Name}: {member} on a lost device called {string.Join(", ", made)}");
            if (error is { } lost)
            {
                Assert.Equal(d.Gate.LostError, lost);
            }

            // Destruction still works after a reported loss: the layer reports anything left at the device's disposal.
            Release(d, prepared);
        });
    }

    // A timeout loss: creations report Timeout, Destroy forgets the id but keeps the native object (naming it stays
    // valid), and Dispose abandons everything with one Error line, as it would a hung GPU's, on an instance of this
    // row's own. Once that is checked the row releases the abandoned device and the instance itself (see below).
    [Fact]
    public unsafe void AfterTimeoutLoss_CreationsReportTimeoutAndDestroyForgets()
    {
        ValidationLog sink = new();
        (Logger logger, LogCategory category) = ValidationLog.Create(sink);
        using VulkanInstance instance = GpuDevices.CreateInstance(category, []);
        byte* name = stackalloc byte[] { (byte)'k', (byte)'e', (byte)'p', (byte)'t', 0 };
        foreach (GpuDevices.Adapter adapter in GpuDevices.Suitable(instance))
        {
            using TestDevice d = new(instance, adapter);
            ulong id = d.Created(d.Device.CreateBuffer(new BufferDescription { Size = 64, Usage = BufferUsage.Vertex }, BackendMemory.DeviceLocal)).Id;
            Assert.True(d.Device.Context.Buffers.TryGet(id, out BufferFactory.Entry buffer));
            d.Gate.MarkLost(timedOut: true);

            Result<BackendBuffer> created = d.Device.CreateBuffer(new BufferDescription { Size = 64, Usage = BufferUsage.Vertex }, BackendMemory.DeviceLocal);
            d.Device.Destroy(BackendObjectKind.Buffer, id);

            Assert.Equal((ErrorKind.Timeout, (int)VkResult.Timeout), (created.Error.Kind, created.Error.NativeCode));
            Assert.False(d.Device.Context.Buffers.TryGet(id, out _));
            long errors = instance.ValidationErrors;
            Device device = d.Core.Device;
            VkDebugUtilsObjectNameInfoEXT info = new() { ObjectType = VkObjectType.Buffer, ObjectHandle = buffer.Buffer.VkHandle, ObjectName = name };

            // Sound: the device is alive (abandoned, never destroyed) and the description and name are stack locals.
            Assert.Equal(VkResult.Success, device.PInvoke.vkSetDebugUtilsObjectNameEXT.Invoke(device.Handle, &info));
            Assert.True(instance.ValidationErrors == errors, $"{d.Name}: the forgotten buffer was destroyed: {string.Join('\n', sink.Entries.Select(e => e.Message))}");
            d.Device.Dispose();
            Assert.Contains(d.Log.Entries, e => e.Level == LogLevel.Error && e.Message == "device abandoned after a GPU timeout: native objects leaked");
            Assert.False(d.Core.IsDisposed);

            // A device left alive would outlive its driver's library, which the run's last instance destroy unloads, and
            // NVIDIA's Linux driver crashes that unload while one of its devices lives. So the row destroys the abandoned
            // device, its children with it, which the layer reports on this row's own instance only.
            d.Core.Dispose();
        }

        instance.Dispose();
        GC.KeepAlive(logger);
    }

    // Every kind's Destroy after a timed-out loss forgets the id and keeps the native object. The row then destroys each
    // recorded handle itself: the layer checks a destroy's handle before the driver sees it, so an object the device had
    // already destroyed (or a set it had freed) is a validation error, never a driver call on a dangling handle. Every
    // check runs before anything can throw, so the abandoned device is always released (a device left alive crashes
    // the driver's unload at the end of the run). On an instance of this row's own.
    [Fact]
    public void AfterTimeoutLoss_DestroyKeepsEveryKindsNativeObject()
    {
        ValidationLog sink = new();
        (Logger logger, LogCategory category) = ValidationLog.Create(sink);
        using VulkanInstance instance = GpuDevices.CreateInstance(category, []);
        List<string> destroyed = [];
        foreach (GpuDevices.Adapter adapter in GpuDevices.Suitable(instance))
        {
            using TestDevice d = new(instance, adapter);
            List<(BackendObjectKind Kind, ulong Id)> objects = CreateOneOfEach(d);
            List<(BackendObjectKind Kind, VkObjectType Type, ulong Handle)> natives = [];
            VkDescriptorPool pool = default;
            foreach ((BackendObjectKind kind, ulong id) in objects)
            {
                Assert.True(d.Device.TryGetNative(kind, id, out VkObjectType type, out ulong handle), $"{d.Name}: {kind}");
                natives.Add((kind, type, handle));
                pool = kind == BackendObjectKind.BindGroup && d.Device.Context.BindGroups.TryGet(id, out PersistentPools.PooledSet set) ? set.Pool : pool;
            }

            d.Gate.MarkLost(timedOut: true);
            foreach ((BackendObjectKind kind, ulong id) in objects)
            {
                d.Device.Destroy(kind, id);
                if (d.Device.TryGetNative(kind, id, out _, out _))
                {
                    destroyed.Add($"{d.Name}: {kind} not forgotten");
                }
            }

            d.Device.Dispose();
            foreach ((BackendObjectKind kind, VkObjectType type, ulong handle) in natives.OrderBy(n => Array.IndexOf(_releaseOrder, n.Type)))
            {
                long errors = instance.ValidationErrors;
                ReleaseNative(d.Core.Device, type, handle, pool);
                if (instance.ValidationErrors != errors)
                {
                    destroyed.Add($"{d.Name}: {kind}");
                }
            }

            d.Core.Dispose();
        }

        instance.Dispose();
        GC.KeepAlive(logger);
        Assert.True(destroyed.Count == 0, "destroyed after a timed-out loss: " + string.Join("; ", destroyed));
    }

    // Dispose waits for the device first: a submitted frame whose fence wait meets a timeout makes it abandon everything
    // (one Error line) instead of destroying, so the row's own destroy of the buffer is valid. The wait that succeeds is
    // every other row's Dispose.
    [Fact]
    public unsafe void Dispose_WaitMeetsTimeout_AbandonsWithoutDestroying()
    {
        ValidationLog sink = new();
        (Logger logger, LogCategory category) = ValidationLog.Create(sink);
        using VulkanInstance instance = GpuDevices.CreateInstance(category, []);
        List<string> problems = [];
        foreach (GpuDevices.Adapter adapter in GpuDevices.Suitable(instance))
        {
            using TestDevice d = new(instance, adapter);
            ulong buffer = d.Created(d.Device.CreateBuffer(new BufferDescription { Size = 64, Usage = BufferUsage.Vertex }, BackendMemory.DeviceLocal)).Id;
            Assert.True(d.Device.TryGetNative(BackendObjectKind.Buffer, buffer, out _, out ulong handle));
            Assert.True(d.Device.BeginFrame(0).IsSuccess && d.Device.Execute(Empty(0)).IsSuccess, d.Name);
            VulkanFaultInjector faults = new();
            faults.FailNth(VulkanCall.WaitForFences, 1, VkResult.Timeout);
            d.Gate.Faults = faults;

            d.Device.Dispose();

            d.Gate.Faults = null;
            problems.AddRange(StillArmed(faults, VulkanCall.WaitForFences) ? [$"{d.Name}: Dispose didn't wait for the frame"] : []);
            problems.AddRange(d.Gate.LostTimedOut ? [] : [$"{d.Name}: no timeout loss"]);
            problems.AddRange(d.Log.Entries.Any(e => e.Level == LogLevel.Error && e.Message == "device abandoned after a GPU timeout: native objects leaked") ? [] : [$"{d.Name}: no abandon line"]);
            long errors = instance.ValidationErrors;
            Device device = d.Core.Device;

            // Sound: the device is alive (abandoned); the real frame is waited for before anything is released.
            _ = device.PInvoke.vkDeviceWaitIdle.Invoke(device.Handle);
            ReleaseNative(device, VkObjectType.Buffer, handle, default);
            problems.AddRange(instance.ValidationErrors == errors ? [] : [$"{d.Name}: the buffer was destroyed"]);
            d.Core.Dispose();
        }

        instance.Dispose();
        GC.KeepAlive(logger);
        Assert.True(problems.Count == 0, string.Join("; ", problems));
    }

    // Children before what they were made from: sets, pipelines, layouts, modules, samplers, views, images, buffers.
    private static readonly VkObjectType[] _releaseOrder =
    [
        VkObjectType.DescriptorSet, VkObjectType.Pipeline, VkObjectType.PipelineLayout, VkObjectType.DescriptorSetLayout,
        VkObjectType.ShaderModule, VkObjectType.Sampler, VkObjectType.ImageView, VkObjectType.Image, VkObjectType.Buffer,
    ];

    // Destroys one native object a timed-out device left behind (its memory goes with the abandoned allocator).
    private static unsafe void ReleaseNative(Device device, VkObjectType type, ulong handle, VkDescriptorPool pool)
    {
        nint h = unchecked((nint)handle);
        VkDevice dev = device.Handle;
        ref VkDevice.FunctionTable api = ref device.PInvoke;

        // Sound: the device is alive and every handle was made on it; the layer refuses a handle it no longer tracks
        // before the driver sees it, and the set is a local.
        switch (type)
        {
            case VkObjectType.DescriptorSet:
                VkDescriptorSet set = new(h);
                _ = api.vkFreeDescriptorSets.Invoke(dev, pool, 1, &set);
                break;
            case VkObjectType.Pipeline:
                api.vkDestroyPipeline.Invoke(dev, new VkPipeline(h), null);
                break;
            case VkObjectType.PipelineLayout:
                api.vkDestroyPipelineLayout.Invoke(dev, new VkPipelineLayout(h), null);
                break;
            case VkObjectType.DescriptorSetLayout:
                api.vkDestroyDescriptorSetLayout.Invoke(dev, new VkDescriptorSetLayout(h), null);
                break;
            case VkObjectType.ShaderModule:
                api.vkDestroyShaderModule.Invoke(dev, new VkShaderModule(h), null);
                break;
            case VkObjectType.Sampler:
                api.vkDestroySampler.Invoke(dev, new VkSampler(h), null);
                break;
            case VkObjectType.ImageView:
                api.vkDestroyImageView.Invoke(dev, new VkImageView(h), null);
                break;
            case VkObjectType.Image:
                api.vkDestroyImage.Invoke(dev, new VkImage(h), null);
                break;
            case VkObjectType.Buffer:
                api.vkDestroyBuffer.Invoke(dev, new VkBuffer(h), null);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(type), type, "Not a type the device creates.");
        }
    }

    // The objects every member's call needs, made before the loss and destroyed after it.
    private static Prepared Prepare(TestDevice d, VkSurfaceKHR rawSurface)
    {
        ulong texture = d.Created(d.Device.CreateTexture(Target));
        Layouts layouts = CreateBindingsLayout(d);
        Triangle triangle = CreateTriangle(d);
        ulong buffer = d.Created(d.Device.CreateBuffer(new BufferDescription { Size = 64, Usage = BufferUsage.Uniform }, BackendMemory.HostUpload)).Id;

        // A completed frame in slot 0, so its fence has had a submit: a wait or poll there would reach the driver.
        Assert.True(d.Device.BeginFrame(0).IsSuccess && d.Device.Execute(Empty(0)).IsSuccess && d.Device.WaitForFrame(0).IsSuccess, d.Name);

        // A swapchain on the collection's surface (not owned), for the presentation members.
        ulong surface = d.Device.AdoptSurface(rawSurface, owned: false);
        ulong swapchain = d.Created(d.Device.CreateSwapchain(new BackendSwapchainRequest(surface, PixelSizeWindow.Source(), new SwapchainOptions(), 0))).Id;
        return new Prepared(texture, d.Handles.Texture(texture), layouts, triangle, buffer, surface, swapchain);
    }

    private static void Release(TestDevice d, in Prepared prepared)
    {
        d.Device.DestroySwapchain(prepared.Swapchain);
        d.Device.DestroySurface(prepared.Surface);
        d.Device.Destroy(BackendObjectKind.Buffer, prepared.Buffer);
        Destroy(d, prepared.Triangle);
        Destroy(d, prepared.Layouts);
        d.Device.Destroy(BackendObjectKind.Texture, prepared.TextureId);
    }

    // A reported loss, injected at a buffer creation: the gate marks the device lost.
    private static void LoseDevice(TestDevice d)
    {
        VulkanFaultInjector faults = new();
        faults.FailNth(VulkanCall.CreateBuffer, 1, VkResult.ErrorDeviceLost);
        d.Gate.Faults = faults;
        Result<BackendBuffer> lost = d.Device.CreateBuffer(new BufferDescription { Size = 16, Usage = BufferUsage.Vertex }, BackendMemory.DeviceLocal);
        Assert.True(lost.IsFailure && d.Gate.IsLost && !d.Gate.LostTimedOut, $"{d.Name}: {lost}");
    }

    private static VulkanFaultInjector ArmEveryCall(TestDevice d)
    {
        VulkanFaultInjector faults = new();
        foreach (VulkanCall call in Enum.GetValues<VulkanCall>())
        {
            faults.FailNth(call, 1, VkResult.ErrorUnknown);
        }

        d.Gate.Faults = faults;
        return faults;
    }

    // Calls one member with valid arguments on the lost device; its error, or null for a member that returns none.
    private static EngineError? CallLost(string member, TestDevice d, in Prepared p)
    {
        GraphicsPipelineDescription graphics = TriangleDescription(p.Triangle);
        ComputePipelineDescription compute = new() { Layout = p.Layouts.Handle, Compute = new ShaderStage(p.Layouts.Module, "main") };
        Result<ulong> result;
        switch (member)
        {
            case nameof(VulkanDevice.CreateBuffer):
                return d.Device.CreateBuffer(new BufferDescription { Size = 16, Usage = BufferUsage.Vertex }, BackendMemory.HostUpload).Error;
            case nameof(VulkanDevice.CreateTexture):
                result = d.Device.CreateTexture(Target);
                break;
            case nameof(VulkanDevice.CreateTextureView):
                result = d.Device.CreateTextureView(new TextureViewDescription { Texture = p.Texture });
                break;
            case nameof(VulkanDevice.CreateSampler):
                result = d.Device.CreateSampler(new SamplerDescription());
                break;
            case nameof(VulkanDevice.CreateShaderModule):
                result = d.Device.CreateShaderModule(TestShaders.Module(TestShaders.Vertex));
                break;
            case nameof(VulkanDevice.CreateBindGroupLayout):
                result = d.Device.CreateBindGroupLayout(new BindGroupLayoutDescription { Entries = _bindingsSet1 });
                break;
            case nameof(VulkanDevice.CreatePipelineLayout):
                result = d.Device.CreatePipelineLayout(new PipelineLayoutDescription { BindGroupLayouts = ReadOnlyMemory<BindGroupLayoutHandle>.Empty });
                break;
            case nameof(VulkanDevice.CreateGraphicsPipeline):
                result = d.Device.CreateGraphicsPipeline(graphics);
                break;
            case nameof(VulkanDevice.CreateComputePipeline):
                result = d.Device.CreateComputePipeline(compute);
                break;
            case nameof(VulkanDevice.SetDebugName):
                d.Device.SetDebugName(BackendObjectKind.Buffer, p.Buffer, "lost"u8);
                return null;
            case nameof(VulkanDevice.CreateBindGroup):
                BindGroupEntry[] entries = [BindGroupEntry.FromBuffer(0, new BufferBinding(d.Handles.Buffer(p.Buffer)))];
                result = d.Device.CreateBindGroup(new BindGroupDescription { Layout = d.Handles.GroupLayout(p.Layouts.Set1), Entries = entries });
                break;
            case nameof(VulkanDevice.WaitForFrame):
                return d.Device.WaitForFrame(0).Error;
            case nameof(VulkanDevice.IsFrameComplete):
                return d.Device.IsFrameComplete(0).Error;
            case nameof(VulkanDevice.BeginFrame):
                return d.Device.BeginFrame(0).Error;
            case nameof(VulkanDevice.Execute):
                return d.Device.Execute(Empty(0)).Error;
            case nameof(VulkanDevice.WaitIdle):
                return d.Device.WaitIdle().Error;
            case nameof(VulkanDevice.CreateSwapchain):
                return d.Device.CreateSwapchain(new BackendSwapchainRequest(0, PixelSizeWindow.Source(), new SwapchainOptions(), 0)).Error;
            case nameof(VulkanDevice.InjectValidationError):
                d.Device.InjectValidationError();
                return null;
            case nameof(VulkanDevice.AcquireImage):
                Assert.Equal(SwapchainStatus.DeviceLost, d.Device.AcquireImage(p.Swapchain, 0).Status);
                return null;
            case nameof(VulkanDevice.Present):
                Assert.Equal(SwapchainStatus.DeviceLost, d.Device.Present(p.Swapchain, 0).Status);
                return null;
            case nameof(VulkanDevice.DestroySwapchain):
                d.Device.DestroySwapchain(p.Swapchain);
                return null;
            case nameof(VulkanDevice.DestroySurface):
                d.Device.DestroySurface(p.Surface);
                return null;
            default:
                throw new ArgumentOutOfRangeException(nameof(member), member, "No call for this member.");
        }

        return result.Error;
    }

    private readonly record struct Prepared(ulong TextureId, TextureHandle Texture, Layouts Layouts, Triangle Triangle, ulong Buffer, ulong Surface, ulong Swapchain);
}
