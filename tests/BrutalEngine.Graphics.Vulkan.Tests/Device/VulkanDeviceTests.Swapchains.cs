using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using Brutal.VulkanApi;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
using BrutalEngine.Graphics.Backend;
using BrutalEngine.Graphics.Vulkan.Instances;
using BrutalEngine.Graphics.Vulkan.Resources;
using BrutalEngine.Graphics.Vulkan.Tests.Adapters;
using BrutalEngine.Graphics.Vulkan.Tests.Devices;
using BrutalEngine.Graphics.Vulkan.Tests.Recording;
using Xunit;

namespace BrutalEngine.Graphics.Vulkan.Tests;

// docs/design/graphics-vulkan.md section 4: swapchains on the collection's raw surface, which each device adopts without
// owning it (the window surface CreateSurface makes arrives with the backend's public device creation).
public sealed partial class VulkanDeviceTests
{
    // Mailbox where offered, so a hidden window's compositor never holds the frame loop back; FIFO otherwise.
    private static readonly SwapchainOptions _mailbox = new() { PresentMode = PresentMode.Mailbox };

    [Fact]
    public void Swapchains_RealDevice_RegisterImagesAndRecreate()
    {
        OnEveryAdapter(d =>
        {
            ulong surface = d.Device.AdoptSurface(fixture.Raw.Surface, owned: false);
            BackendSwapchain first = d.Created(d.Device.CreateSwapchain(new BackendSwapchainRequest(surface, PixelSizeWindow.Source(), _mailbox, 0)));
            (ulong[] textures, ulong[] views) = Images(d, first);

            Assert.Equal((64, 64), (first.Info.Width, first.Info.Height));
            Assert.True(first.Info.ImageCount >= 2, $"{d.Name}: {first.Info}");
            Assert.Equal(first.Info.ImageCount, textures.Distinct().Count());
            TextureDescription expected = new()
            {
                Format = first.Info.Format,
                Width = 64,
                Height = 64,
                Usage = TextureUsage.ColorTarget | (first.Info.SupportsCopyDestination ? TextureUsage.CopyDestination : TextureUsage.None),
            };
            for (int i = 0; i < textures.Length; i++)
            {
                Assert.True(d.Device.Context.Textures.TryGet(textures[i], out TextureFactory.Entry texture) && !texture.Image.IsNull(), d.Name);
                Assert.Equal(expected, texture.Description);
                Assert.True(d.Device.Context.Views.TryGet(views[i], out ViewFactory.Entry view) && !view.View.IsNull(), d.Name);
            }

            BackendSwapchain second = d.Created(d.Device.CreateSwapchain(new BackendSwapchainRequest(surface, PixelSizeWindow.Source(), _mailbox, first.Id)));
            Assert.True(d.Device.WaitIdle().IsSuccess, d.Name);
            d.Device.DestroySwapchain(first.Id);

            Assert.NotEqual(first.Id, second.Id);
            Assert.DoesNotContain(textures, id => d.Device.Context.Textures.TryGet(id, out _));
            Assert.DoesNotContain(views, id => d.Device.Context.Views.TryGet(id, out _));
            Assert.Equal((second.Info.ImageCount, second.Info.ImageCount), (d.Device.Context.Textures.Count, d.Device.Context.Views.Count));
            d.Device.DestroySwapchain(second.Id);
            d.Device.DestroySurface(surface);
            Assert.Equal((0, 0), (d.Device.Context.Textures.Count, d.Device.Context.Views.Count));
        });
    }

    // Immediate where the surface offers it; otherwise the swapchain falls back to FIFO and says so once.
    [Fact]
    public void Swapchains_PresentModeNotOffered_FallsBackAndWarns()
    {
        OnEveryAdapter(d =>
        {
            ulong surface = d.Device.AdoptSurface(fixture.Raw.Surface, owned: false);

            BackendSwapchain swapchain = d.Created(d.Device.CreateSwapchain(new BackendSwapchainRequest(surface, PixelSizeWindow.Source(), new SwapchainOptions { PresentMode = PresentMode.Immediate }, 0)));

            int warnings = d.Log.Entries.Count(e => e.Level == LogLevel.Warning && e.Message.Contains("Immediate", StringComparison.Ordinal));
            Assert.Equal(swapchain.Info.PresentMode == PresentMode.Immediate ? 0 : 1, warnings);
            TestContext.Current.TestOutputHelper?.WriteLine($"{d.Name}: {swapchain.Info.PresentMode}");
            d.Device.DestroySwapchain(swapchain.Id);
            d.Device.DestroySurface(surface);
        });
    }

    // A surface the device owns is destroyed by DestroySurface: destroying the same handle again is then an error the
    // layer reports. A second window's surface, so the collection's stays alive.
    [Fact]
    public unsafe void Swapchains_DestroySurface_DestroysOwnedSurface()
    {
        foreach (GpuDevices.Adapter adapter in fixture.Raw.Presenting())
        {
            using TestDevice d = new(fixture.Raw.Instance, adapter);
            using SdlTestWindow window = new();
            VulkanInstance instance = fixture.Raw.Instance;
            Result<nint> made;
            using (Lock.Scope scope = GlobalCommands.Gate.EnterScope())
            {
                made = window.CreateVulkanSurface(instance.Handle.VkHandle);
            }

            VkSurfaceKHR handle = new(d.Created(made));
            ulong surface = d.Device.AdoptSurface(handle, owned: true);
            long errors = instance.ValidationErrors;

            d.Device.DestroySurface(surface);
            d.Device.DestroySurface(surface);

            Assert.Equal(errors, instance.ValidationErrors);
            int start = fixture.Sink.Entries.Count;

            // Sound: the instance is alive; destroying the destroyed surface again is the deliberate error.
            instance.Brutal.PInvoke.vkDestroySurfaceKHR.Invoke(instance.Handle, handle, null);
            Assert.True(instance.ValidationErrors > errors, $"{d.Name}: destroying the surface again went unreported");
            Assert.Contains(fixture.Sink.Entries.Skip(start), e => e.Message.Contains("VkSurfaceKHR", StringComparison.Ordinal));
        }
    }

    // WaitIdle waits for the swapchains' present fences, where the device has swapchain maintenance1: an injected loss at
    // that wait comes back, after one wait that made everything idle. Without present fences there is no such wait.
    [Fact]
    public void Swapchains_WaitIdle_WaitsPresentFences()
    {
        OnEveryAdapter(d =>
        {
            using SwapchainScene scene = new(d, fixture.Raw.Surface);
            scene.Run(0, 1);
            Assert.True(d.Device.WaitIdle().IsSuccess, d.Name);
            VulkanFaultInjector faults = new();
            faults.FailNth(VulkanCall.WaitForPresentFence, 1, VkResult.ErrorDeviceLost);
            d.Gate.Faults = faults;

            Result idle = d.Device.WaitIdle();

            d.Gate.Faults = null;
            bool fenced = d.Core.Extensions.SwapchainMaintenance1 is not null;
            TestContext.Current.TestOutputHelper?.WriteLine($"{d.Name}: present fences {fenced}");
            Assert.Equal(fenced, idle.IsFailure);
            Assert.Equal(!fenced, StillArmed(faults, VulkanCall.WaitForPresentFence));
        });
    }

    // AC4: after a warm-up, 1,000 frames of wait, open, acquire, a triangle into a target, the swapchain image cleared,
    // execute and present allocate no managed memory. The plans are built once, one per image.
    [Fact]
    public void SteadyFrames_DoNotAllocate()
    {
        OnEveryAdapter(d =>
        {
            const int Frames = 1000;
            using SwapchainScene scene = new(d, fixture.Raw.Surface);
            scene.Run(0, 30);

            long before = GC.GetAllocatedBytesForCurrentThread();
            int failed = scene.Run(30, Frames);
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

            Assert.True(failed < 0, $"{d.Name}: frame {failed} didn't succeed");
            Assert.True(allocated == 0, $"{d.Name}: {allocated} bytes over {Frames} frames");
        });
    }

    private static (ulong[] Textures, ulong[] Views) Images(TestDevice d, in BackendSwapchain swapchain)
    {
        ulong[] textures = new ulong[swapchain.Info.ImageCount];
        ulong[] views = new ulong[swapchain.Info.ImageCount];
        for (int i = 0; i < textures.Length; i++)
        {
            d.Device.GetSwapchainImage(swapchain.Id, i, out textures[i], out views[i]);
        }

        return (textures, views);
    }

    // A swapchain on the collection's surface, and a triangle drawn into a 64x64 target each frame while the acquired
    // image is cleared and moved to Present; one frame first moves the target to ColorTarget.
    private sealed class SwapchainScene : IDisposable
    {
        private static readonly float[] _vertices = [-0.9f, -0.9f, 1, 0, 0, 1, 0.9f, -0.9f, 1, 0, 0, 1, 0, 0.9f, 1, 0, 0, 1];

        private readonly TestDevice _d;
        private readonly ulong _surface;
        private readonly Triangle _triangle;
        private readonly ulong _target;
        private readonly ulong _view;
        private readonly ulong _pipeline;
        private readonly ulong _vertexBuffer;
        private readonly List<PlanBuilder> _plans = [];
        private readonly SwapchainImageUse[][] _acquired;

        public unsafe SwapchainScene(TestDevice d, VkSurfaceKHR surface)
        {
            _d = d;
            _surface = d.Device.AdoptSurface(surface, owned: false);
            Swapchain = d.Created(d.Device.CreateSwapchain(new BackendSwapchainRequest(_surface, PixelSizeWindow.Source(), _mailbox, 0)));
            _triangle = CreateTriangle(d);
            _pipeline = d.Created(d.Device.CreateGraphicsPipeline(TriangleDescription(_triangle)));
            _target = d.Created(d.Device.CreateTexture(Target));
            _view = d.Created(d.Device.CreateTextureView(new TextureViewDescription { Texture = d.Handles.Texture(_target) }));
            BackendBuffer vertices = d.Created(d.Device.CreateBuffer(new BufferDescription { Size = _vertices.Length * 4, Usage = BufferUsage.Vertex }, BackendMemory.HostUpload));

            // Sound: a live HostUpload buffer of exactly the vertices' size, mapped until it is destroyed.
            MemoryMarshal.AsBytes(_vertices.AsSpan()).CopyTo(new Span<byte>((void*)vertices.MappedPointer, _vertices.Length * 4));
            _vertexBuffer = vertices.Id;
            ResourceTransition initial = new() { Resource = _target, IsTexture = true, Before = ResourceState.Undefined, After = ResourceState.ColorTarget, MipLevelCount = 1, ArrayLayerCount = 1 };
            using (PlanBuilder first = new())
            {
                first.Add(CommandKind.Barrier, new BarrierCommand { Count = 1 }, (ReadOnlySpan<ResourceTransition>)[initial]);
                Assert.True(d.Device.BeginFrame(0).IsSuccess && d.Device.Execute(GraphicsInternals.NewFramePlan(0, 0, first.Commands, [])).IsSuccess, d.Name);
                Assert.True(d.Device.WaitForFrame(0).IsSuccess, d.Name);
            }

            (ulong[] textures, _) = Images(d, Swapchain);
            _acquired = new SwapchainImageUse[textures.Length][];
            for (int i = 0; i < textures.Length; i++)
            {
                _acquired[i] = [new SwapchainImageUse(Swapchain.Id, i)];
                _plans.Add(Plan(textures[i]));
            }
        }

        public BackendSwapchain Swapchain { get; }

        // Runs frames from a number on; the first frame that didn't succeed, or -1. Allocates nothing.
        public int Run(int first, int count)
        {
            VulkanDevice device = _d.Device;
            for (int frame = first; frame < first + count; frame++)
            {
                int slot = frame % TestDevice.FramesInFlight;
                bool ok = device.WaitForFrame(slot).IsSuccess;
                ok &= device.BeginFrame(slot).IsSuccess;
                BackendAcquire acquired = device.AcquireImage(Swapchain.Id, slot);
                ok &= acquired.Status is SwapchainStatus.Success or SwapchainStatus.Suboptimal;
                if (!ok)
                {
                    return frame;
                }

                int image = acquired.ImageIndex;
                ok &= device.Execute(GraphicsInternals.NewFramePlan(slot, frame, _plans[image].Commands, _acquired[image])).IsSuccess;
                ok &= device.Present(Swapchain.Id, image).Status is SwapchainStatus.Success or SwapchainStatus.Suboptimal;
                if (!ok)
                {
                    return frame;
                }
            }

            return -1;
        }

        public void Dispose()
        {
            // A row that lost the device on purpose still destroys everything; the loss is its WaitIdle's answer.
            Assert.True(_d.Gate.IsLost || _d.Device.WaitIdle().IsSuccess, _d.Name);
            _d.Device.DestroySwapchain(Swapchain.Id);
            _d.Device.DestroySurface(_surface);
            _d.Device.Destroy(BackendObjectKind.GraphicsPipeline, _pipeline);
            Destroy(_d, _triangle);
            _d.Device.Destroy(BackendObjectKind.TextureView, _view);
            _d.Device.Destroy(BackendObjectKind.Texture, _target);
            _d.Device.Destroy(BackendObjectKind.Buffer, _vertexBuffer);
            foreach (PlanBuilder plan in _plans)
            {
                plan.Dispose();
            }
        }

        private PlanBuilder Plan(ulong image)
        {
            // The target stays a color target from frame to frame: each frame's draw waits for the previous frame's.
            ResourceTransition target = new() { Resource = _target, IsTexture = true, Before = ResourceState.ColorTarget, After = ResourceState.ColorTarget, MipLevelCount = 1, ArrayLayerCount = 1 };
            ResourceTransition toClear = new() { Resource = image, IsTexture = true, Before = ResourceState.Undefined, After = ResourceState.ColorTarget, MipLevelCount = 1, ArrayLayerCount = 1 };
            ResourceTransition toPresent = toClear with { Before = ResourceState.ColorTarget, After = ResourceState.Present };
            PlanBuilder plan = new();
            plan.Add(CommandKind.Barrier, new BarrierCommand { Count = 2 }, (ReadOnlySpan<ResourceTransition>)[target, toClear])
                .BeginPass([new AttachmentCommand { View = _view, Load = LoadOp.Clear, Store = StoreOp.Store }])
                .Add(CommandKind.SetPipeline, new SetPipelineCommand { Pipeline = _pipeline })
                .Add(CommandKind.SetVertexBuffer, new SetVertexBufferCommand { Slot = 0, Buffer = _vertexBuffer })
                .Add(CommandKind.Draw, new DrawCommand { Arguments = new DrawArguments(3) })
                .EndPass()
                .Add(CommandKind.ClearSwapchainImage, new ClearSwapchainImageCommand { AcquiredIndex = 0 })
                .Add(CommandKind.Barrier, new BarrierCommand { Count = 1 }, (ReadOnlySpan<ResourceTransition>)[toPresent]);
            return plan;
        }
    }
}
