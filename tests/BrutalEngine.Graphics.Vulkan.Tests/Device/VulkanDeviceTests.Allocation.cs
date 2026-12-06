using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Brutal.VulkanApi;
using BrutalEngine.Core;
using BrutalEngine.Graphics.Backend;
using BrutalEngine.Graphics.Vulkan.Descriptors;
using BrutalEngine.Graphics.Vulkan.Devices;
using BrutalEngine.Graphics.Vulkan.Tests.Recording;
using Xunit;

namespace BrutalEngine.Graphics.Vulkan.Tests;

// The device's allocation promises (docs/design/graphics-vulkan.md section 17): the property getters, GetFormatSupport,
// SetDebugName and Destroy allocate no managed memory, nor does any frame member once the device is lost, after a reported
// or a timed-out loss. Each window runs after a warm-up of the same calls and must measure 0 bytes.
public sealed partial class VulkanDeviceTests
{
    private const int Rounds = 100;

    [Fact]
    public void Getters_DoNotAllocate()
    {
        OnEveryAdapter(d =>
        {
            long first = ReadGetters(d.Device);
            long sum = 0;

            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < Rounds; i++)
            {
                sum += ReadGetters(d.Device);
            }

            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.Equal(first * Rounds, sum);
            Assert.True(allocated == 0, $"{d.Name}: {allocated} bytes over {Rounds} rounds of the getters");
        });
    }

    [Fact]
    public void GetFormatSupport_EveryFormat_DoesNotAllocate()
    {
        OnEveryAdapter(d =>
        {
            TextureFormat[] formats = [.. Enum.GetValues<TextureFormat>().Where(f => f != TextureFormat.Undefined)];
            long first = ReadFormats(d.Device, formats);
            long sum = 0;

            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < Rounds; i++)
            {
                sum += ReadFormats(d.Device, formats);
            }

            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.Equal(first * Rounds, sum);
            Assert.True(allocated == 0, $"{d.Name}: {allocated} bytes over {Rounds} rounds of {formats.Length} formats");
        });
    }

    // One object of every kind, each named with a real name, an empty one (which removes the name) and one longer than the
    // name buffer (which is cut), on a device that can name objects.
    [Fact]
    public void SetDebugName_EveryKind_DoesNotAllocate()
    {
        OnEveryAdapter(d =>
        {
            Assert.True(d.Core.Naming.Enabled, $"{d.Name}: the device can't name objects");
            List<(BackendObjectKind Kind, ulong Id)> objects = CreateOneOfEach(d);
            byte[] longName = new byte[DebugNames.BufferSize + 16];
            longName.AsSpan().Fill((byte)'n');
            NameAll(d.Device, objects, longName);

            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 10; i++)
            {
                NameAll(d.Device, objects, longName);
            }

            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.True(allocated == 0, $"{d.Name}: {allocated} bytes naming {objects.Count} objects 30 times each");
            DestroyAll(d, objects);
        });
    }

    // One object of every kind, made before the window; a first set made and destroyed before it warms every kind's path.
    [Fact]
    public void Destroy_EveryKind_DoesNotAllocate()
    {
        OnEveryAdapter(d =>
        {
            DestroyAll(d, CreateOneOfEach(d));
            List<(BackendObjectKind Kind, ulong Id)> objects = CreateOneOfEach(d);

            long before = GC.GetAllocatedBytesForCurrentThread();
            DestroyAll(d, objects);
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

            Assert.True(allocated == 0, $"{d.Name}: {allocated} bytes destroying {objects.Count} objects");
            Assert.DoesNotContain(objects, o => d.Device.TryGetNative(o.Kind, o.Id, out _, out _));
        });
    }

    // After a reported loss every frame member returns the loss (the swapchain's DeviceLost for acquire and present)
    // without a driver call, and allocates nothing. A swapchain on the collection's surface, for acquire and present.
    [Fact]
    public void FrameMembers_AfterReportedLoss_DoNotAllocate()
    {
        OnEveryAdapter(d =>
        {
            ulong surface = d.Device.AdoptSurface(fixture.Raw.Surface, owned: false);
            ulong swapchain = d.Created(d.Device.CreateSwapchain(new BackendSwapchainRequest(surface, PixelSizeWindow.Source(), _mailbox, 0))).Id;
            d.Gate.MarkLost(timedOut: false);

            string? problem = LostFrameMembersAllocate(d, swapchain);

            d.Device.DestroySwapchain(swapchain);
            d.Device.DestroySurface(surface);
            Assert.True(problem is null, problem);
        });
    }

    // After a timed-out loss the same, and Destroy of every kind, which then only forgets the id, allocates nothing too
    // (one set of objects warms that path up, a second is measured). On the collection's instance and surface, unlike the
    // other timed-out rows: NVIDIA's Wayland driver crashes a later surface query in the process once a swapchain has
    // lived on another instance. So the row leaves that instance as clean as every other row does: it destroys the
    // forgotten objects' native handles itself (a handle the device had destroyed would be a validation error), then
    // turns the loss into a reported one, after which the device destroys everything else, its swapchain included.
    [Fact]
    public void FrameMembers_AfterTimeoutLoss_DoNotAllocate()
    {
        OnEveryAdapter(d =>
        {
            ulong surface = d.Device.AdoptSurface(fixture.Raw.Surface, owned: false);
            ulong swapchain = d.Created(d.Device.CreateSwapchain(new BackendSwapchainRequest(surface, PixelSizeWindow.Source(), _mailbox, 0))).Id;
            List<(BackendObjectKind Kind, ulong Id)> warmUp = CreateOneOfEach(d);
            List<(BackendObjectKind Kind, ulong Id)> objects = CreateOneOfEach(d);
            List<(VkObjectType Type, ulong Handle, VkDescriptorPool Pool)> natives = [.. warmUp.Concat(objects).Select(o => Native(d, o.Kind, o.Id))];
            d.Gate.MarkLost(timedOut: true);

            string? problem = LostFrameMembersAllocate(d, swapchain);
            DestroyAll(d, warmUp);
            long before = GC.GetAllocatedBytesForCurrentThread();
            DestroyAll(d, objects);
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

            string[] kept = [.. objects.Where(o => d.Device.TryGetNative(o.Kind, o.Id, out _, out _)).Select(o => o.Kind.ToString())];
            foreach ((VkObjectType type, ulong handle, VkDescriptorPool pool) in natives.OrderBy(n => Array.IndexOf(_releaseOrder, n.Type)))
            {
                ReleaseNative(d.Core.Device, type, handle, pool);
            }

            ReportedLoss(d.Gate) = false;
            d.Device.DestroySwapchain(swapchain);
            d.Device.DestroySurface(surface);
            Assert.True(problem is null, problem);
            Assert.True(allocated == 0, $"{d.Name}: {allocated} bytes forgetting {objects.Count} objects after a timed-out loss");
            Assert.True(kept.Length == 0, $"{d.Name}: not forgotten: {string.Join(", ", kept)}");
        });
    }

    // The gate's private timeout flag, reached with UnsafeAccessorAttribute so the timed-out row can turn its loss into a
    // reported one once measured. It binds by name when first called, so a renamed field fails that row with
    // MissingFieldException.
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_timedOut")]
    private static extern ref bool ReportedLoss(VulkanCallGate gate);

    // An object's native type and handle, and its descriptor pool for a bind group, read while it is live.
    private static (VkObjectType Type, ulong Handle, VkDescriptorPool Pool) Native(TestDevice d, BackendObjectKind kind, ulong id)
    {
        Assert.True(d.Device.TryGetNative(kind, id, out VkObjectType type, out ulong handle), $"{d.Name}: {kind}");
        VkDescriptorPool pool = kind == BackendObjectKind.BindGroup && d.Device.Context.BindGroups.TryGet(id, out PersistentPools.PooledSet set) ? set.Pool : default;
        return (type, handle, pool);
    }

    private static long ReadGetters(VulkanDevice device) =>
        (device.Adapter is null ? 0 : 1) + (device.Capabilities is null ? 0 : 2) + device.ValidationErrors + device.ValidationWarnings;

    private static long ReadFormats(VulkanDevice device, TextureFormat[] formats)
    {
        long sum = 0;
        foreach (TextureFormat format in formats)
        {
            sum += (long)device.GetFormatSupport(format);
        }

        return sum;
    }

    private static void NameAll(VulkanDevice device, List<(BackendObjectKind Kind, ulong Id)> objects, byte[] longName)
    {
        for (int i = 0; i < objects.Count; i++)
        {
            device.SetDebugName(objects[i].Kind, objects[i].Id, "named"u8);
            device.SetDebugName(objects[i].Kind, objects[i].Id, []);
            device.SetDebugName(objects[i].Kind, objects[i].Id, longName);
        }
    }

    // Every frame member on a lost device, once to warm up and to check each returns the loss, then over a window; a
    // description of what went wrong, or null.
    private static string? LostFrameMembersAllocate(TestDevice d, ulong swapchain)
    {
        EngineError lost = d.Gate.LostError;
        if (!CallFrameMembers(d.Device, swapchain, lost))
        {
            return $"{d.Name}: a frame member didn't return the loss";
        }

        bool ok = true;
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < Rounds; i++)
        {
            ok &= CallFrameMembers(d.Device, swapchain, lost);
        }

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        return !ok ? $"{d.Name}: a frame member didn't return the loss in the window"
            : allocated != 0 ? $"{d.Name}: {allocated} bytes over {Rounds} rounds of the frame members after a {(d.Gate.LostTimedOut ? "timed-out" : "reported")} loss"
            : null;
    }

    private static bool CallFrameMembers(VulkanDevice device, ulong swapchain, EngineError lost)
    {
        bool ok = device.WaitForFrame(0).Error == lost;
        ok &= device.IsFrameComplete(1).Error == lost;
        ok &= device.BeginFrame(0).Error == lost;
        ok &= device.Execute(GraphicsInternals.NewFramePlan(0, 0, [], [])).Error == lost;
        ok &= device.WaitIdle().Error == lost;
        ok &= device.AcquireImage(swapchain, 0).Status == SwapchainStatus.DeviceLost;
        ok &= device.Present(swapchain, 0).Status == SwapchainStatus.DeviceLost;
        return ok;
    }
}
