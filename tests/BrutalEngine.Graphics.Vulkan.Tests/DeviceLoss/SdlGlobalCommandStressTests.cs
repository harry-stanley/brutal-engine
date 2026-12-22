using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Threading;
using Brutal.SdlApi;
using Brutal.VulkanApi;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
using BrutalEngine.Core.Memory;
using BrutalEngine.Graphics.Backend;
using BrutalEngine.Graphics.Vulkan.Instances;
using BrutalEngine.Graphics.Vulkan.Tests.Adapters;
using BrutalEngine.Graphics.Vulkan.Tests.DeviceCreation;
using BrutalEngine.Graphics.Vulkan.Tests.Devices;
using BrutalEngine.Graphics.Vulkan.Tests.Validation;
using Xunit;

namespace BrutalEngine.Graphics.Vulkan.Tests.DeviceLoss;

/// <summary>
/// docs/design/graphics-vulkan.md section 1, "Global commands are serialized": the backend's gate covers only its own
/// global commands, while SDL makes its own when it loads the Vulkan library for a Vulkan window (its driver's instance
/// extension list) and creates a surface. This class makes those SDL calls on one thread, outside the gate, while other
/// threads create and dispose devices through the public backend, to show whether the two race.
/// </summary>
[Trait("Category", "Gpu")]
[Collection(SdlStressGroup.Name)]
public sealed class SdlGlobalCommandStressTests
{
    private const int Iterations = 50;
    private const int DeviceThreads = 3;

    // A bound on the windows, far above what the devices take, so a stuck worker fails the test instead of hanging it.
    private const int MaxWindows = 5_000;
    private const string VideoDriverHint = "SDL_VIDEO_DRIVER";

    // The workers create and dispose 50 devices between them (the iterations), one worker at a time and round robin over
    // the adapters the backend accepts, while this thread keeps making windows until they are done, and at least 50: each
    // window starts SDL's video, creates a hidden Vulkan window (SDL loads the Vulkan library and reads its driver's
    // instance extensions) and a surface on it, then destroys both and quits video, so the library is loaded again for
    // the next. Every window, surface and device must succeed, nothing may be logged at Warning or above, and every
    // allocator must be empty. A crash ends the test host, which is the result this test exists to show.
    [Fact]
    public void SurfacesWhileCreatingDevices()
    {
        using BackendRig rig = new();
        int[] suitable = rig.Suitable(rig.Request());
        Assert.NotEmpty(suitable);
        string[] extensions;
        using (SdlTestWindow probe = new())
        {
            extensions = probe.ExtensionNames;
        }

        ValidationLog sink = new();
        (Logger logger, LogCategory category) = ValidationLog.Create(sink);
        VulkanInstance instance = GpuDevices.CreateInstance(category, extensions);
        TrackingAllocator[] allocators = [.. Enumerable.Range(0, DeviceThreads).Select(t => new TrackingAllocator(new HeapAllocator(), $"worker {t}"))];
        ConcurrentQueue<Exception> failures = new();
        int devices = 0;
        int claimed = 0;

        // Creating a device creates an instance and then a VMA allocator, and disposing it frees both: two workers doing
        // that at once could crash inside lavapipe (DeviceLifetimeSchemeTests). SDL creates no instance, so the windows'
        // thread takes no lock and still runs beside every creation and disposal.
        Lock lifetimes = new();
        using Barrier start = new(DeviceThreads + 1);
        var workers = new Thread[DeviceThreads];
        for (int t = 0; t < DeviceThreads; t++)
        {
            BackendDeviceRequest request = rig.Request() with { Allocator = allocators[t] };
            int first = t;
            workers[t] = new Thread(() =>
            {
                try
                {
                    Assert.True(start.SignalAndWait(TimeSpan.FromSeconds(30)), "the windows' thread never started");
                    for (int i = first; Interlocked.Increment(ref claimed) <= Iterations && failures.IsEmpty; i++)
                    {
                        Result<VulkanDevice> created;
                        lock (lifetimes)
                        {
                            created = rig.Backend.CreateDevice(request, suitable[i % suitable.Length], new BackendObjectTable(), new VulkanBackend.DeviceProbes(new VulkanCallGate()));
                        }

                        Assert.True(created.IsSuccess, created.ToString());
                        lock (lifetimes)
                        {
                            created.Value.Dispose();
                        }

                        _ = Interlocked.Increment(ref devices);
                    }
                }
                catch (Exception e)
                {
                    failures.Enqueue(e);
                }
            });
            workers[t].Start();
        }

        int surfaces = 0;
        int[] stuck;
        try
        {
            Assert.True(start.SignalAndWait(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken), "a worker never started");
            for (int i = 0; i < MaxWindows && failures.IsEmpty && (surfaces < Iterations || workers.Any(w => w.IsAlive)); i++)
            {
                surfaces += WindowAndSurface(instance) ? 1 : 0;
            }
        }
        finally
        {
            // Nothing in here throws: every worker is joined and the instance disposed even when one times out, and an
            // exception from the windows' loop above isn't replaced. The timed-out workers are asserted after the block.
            stuck = [.. Enumerable.Range(0, DeviceThreads).Where(t => !workers[t].Join(TimeSpan.FromMinutes(2)))];
            instance.Dispose();
            GC.KeepAlive(logger);
        }

        Assert.True(stuck.Length == 0, $"a worker didn't finish its devices: worker {string.Join(", ", stuck)}");
        TestContext.Current.TestOutputHelper?.WriteLine($"{surfaces} windows and surfaces; {devices} devices on {DeviceThreads} threads over adapters {string.Join(", ", suitable)}");
        Assert.Empty(failures);
        Assert.Equal(Iterations, devices);
        Assert.True(surfaces >= Iterations, $"only {surfaces} windows were made beside the devices");
        Assert.DoesNotContain(sink.Entries, e => e.Level >= LogLevel.Warning);
        rig.AssertNoWarnings();
        Assert.All(allocators, a => Assert.Equal(0, a.LiveAllocationCount));
    }

    // One window and surface, deliberately outside GlobalCommands.Gate: SDL's own Vulkan calls, as a host's window makes
    // them. On SDL's offscreen driver off Windows, as the test windows run (SDL_VIDEO_DRIVER in the environment wins).
    private static unsafe bool WindowAndSurface(VulkanInstance instance)
    {
        if (!OperatingSystem.IsWindows())
        {
            _ = Sdl.PInvoke.SetHint(VideoDriverHint, "offscreen");
        }

        Assert.True(Sdl.PInvoke.InitSubSystem(SdlInitFlags.Video) != 0, Sdl.PInvoke.GetError());
        SdlWindow window = default;
        try
        {
            window = Sdl.PInvoke.CreateWindow(nameof(SdlGlobalCommandStressTests), 64, 64, SdlWindowFlags.Vulkan | SdlWindowFlags.Hidden);
            Assert.False(window.IsNull(), Sdl.PInvoke.GetError());
            nint surface = 0;

            // Sound: the window and the instance are alive, and surface is a local SDL writes before returning.
            bool made = Sdl.PInvoke.Vulkan_CreateSurface(window, instance.Handle.VkHandle, 0, &surface) != 0;
            Assert.True(made, Sdl.PInvoke.GetError());

            // Sound: the surface was made from this live instance, whose table has VK_KHR_surface, and nothing uses it.
            instance.Brutal.PInvoke.vkDestroySurfaceKHR.Invoke(instance.Handle, new VkSurfaceKHR(surface), null);
            return made;
        }
        finally
        {
            if (!window.IsNull())
            {
                Sdl.PInvoke.DestroyWindow(window);
            }

            Sdl.PInvoke.QuitSubSystem(SdlInitFlags.Video);
            _ = Sdl.PInvoke.ResetHint(VideoDriverHint);
        }
    }
}
