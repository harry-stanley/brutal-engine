using System;
using System.Linq;
using Brutal.VulkanApi;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
using BrutalEngine.Core.Memory;
using BrutalEngine.Graphics.Vulkan.Devices;
using BrutalEngine.Graphics.Vulkan.Frames;
using BrutalEngine.Graphics.Vulkan.Instances;
using BrutalEngine.Graphics.Vulkan.Memory;
using BrutalEngine.Graphics.Vulkan.Recording;
using BrutalEngine.Graphics.Vulkan.Tests.Devices;
using BrutalEngine.Graphics.Vulkan.Tests.Memory;
using BrutalEngine.Graphics.Vulkan.Tests.Resources;
using BrutalEngine.Graphics.Vulkan.Validation;
using Xunit;
using Gpu = BrutalEngine.Graphics.Vulkan.Tests.Resources.GpuResourceFixture.Gpu;

namespace BrutalEngine.Graphics.Vulkan.Tests.Validation;

/// <summary>
/// The canary on real devices, through the frame recorder's real seam: frames with no swapchain image, recorded into a
/// frame slot's command buffer and submitted, where the layer reports the claimed old layout. Its own class and fixture,
/// because a deliberate error can hide later errors on the same queue and every report counts toward the layer's
/// duplicate-message limit on that instance (10 reports of one message; the instance code exposes no layer settings to
/// lift it). The fixture's instance gets at most 2 canary messages per adapter from this class, so its rows stay within
/// the limit in any order; the frame-count row uses an instance of its own per adapter.
/// </summary>
public sealed unsafe class ValidationCanaryTests(GpuResourceFixture fixture) : IClassFixture<GpuResourceFixture>
{
    /// <summary>The layer's default duplicate-message limit: it reports one message at most this many times per instance.</summary>
    private const int DuplicateLimit = 10;

    private const long WaitNanoseconds = 5_000_000_000;
    private static readonly nint _timeout = unchecked((nint)WaitNanoseconds);

    // AC1: a clean frame first (the canary records nothing without an injection), then one injection: exactly one error
    // on the fixture's instance, naming the claimed layout, no warning, and nothing on a second validated instance that
    // is alive the whole time.
    [Fact]
    [Trait("Category", "Gpu")]
    public void Inject_OneMessageOnOwnInstance()
    {
        ValidationLog otherSink = new();
        (Logger otherLogger, LogCategory otherCategory) = ValidationLog.Create(otherSink);
        using Logger otherLoggerScope = otherLogger;
        using VulkanInstance other = GpuDevices.CreateInstance(otherCategory, []);
        foreach (Gpu gpu in fixture.Gpus)
        {
            using Frames frames = new(gpu.Core, gpu.Vma, gpu.Gate);
            (long Errors, long Warnings) before = Counts(fixture.Instance);
            (long Errors, long Warnings) otherBefore = Counts(other);

            frames.Run();
            Assert.True(Counts(fixture.Instance) == before, $"{gpu.Name}: a frame with no injection reported {Describe(fixture.Instance, before, fixture.Sink)}");

            Assert.True(frames.Canary.Inject().IsSuccess, gpu.Name);
            frames.Run();

            Assert.True(Counts(fixture.Instance) == (before.Errors + 1, before.Warnings), $"{gpu.Name}: {Describe(fixture.Instance, before, fixture.Sink)}");
            Assert.Contains("VK_IMAGE_LAYOUT_SHADER_READ_ONLY_OPTIMAL", fixture.Sink.Entries[^1].Message, StringComparison.Ordinal);
            Assert.True(Counts(other) == otherBefore, $"{gpu.Name}: the second instance reported {Describe(other, otherBefore, otherSink)}");
        }
    }

    // AC2: two injections before one frame record one barrier, so the layer reports one message; the frame after them
    // records nothing, because the frame cleared the injection.
    [Fact]
    [Trait("Category", "Gpu")]
    public void TwoInjectionsOneFrame_Coalesce()
    {
        foreach (Gpu gpu in fixture.Gpus)
        {
            using Frames frames = new(gpu.Core, gpu.Vma, gpu.Gate);
            (long Errors, long Warnings) before = Counts(fixture.Instance);

            Assert.True(frames.Canary.Inject().IsSuccess && frames.Canary.Inject().IsSuccess, gpu.Name);
            frames.Run();
            frames.Run();

            Assert.True(Counts(fixture.Instance) == (before.Errors + 1, before.Warnings), $"{gpu.Name}: {Describe(fixture.Instance, before, fixture.Sink)}");
        }
    }

    // AC2: one injection per frame for as many frames as the layer's duplicate-message limit allows on a fresh instance
    // (the issue's 11 frames need the limit lifted, which the instance code has no setting for): every frame adds exactly
    // one error, so the image never ends up in the claimed layout and each injection is reported. One instance per
    // adapter, each disposed before the next, so each sees only its own device's messages.
    [Fact]
    [Trait("Category", "Gpu")]
    public void TenFrames_TenMessages()
    {
        int adapters = 0;
        foreach (string name in fixture.Gpus.Select(gpu => gpu.Name))
        {
            ValidationLog sink = new();
            (Logger logger, LogCategory category) = ValidationLog.Create(sink);
            using Logger loggerScope = logger;
            using VulkanInstance instance = GpuDevices.CreateInstance(category, []);
            GpuDevices.Adapter adapter = GpuDevices.Suitable(instance).Single(candidate => candidate.Candidate.Name == name);
            using VulkanDeviceCore core = GpuAllocators.CreateDevice(instance, adapter, withoutBudget: false);
            VulkanCallGate gate = new();
            Result<VmaHandle> vma = VmaAllocatorFactory.Create(core, gate);
            Assert.True(vma.IsSuccess, $"{name}: {vma}");
            try
            {
                using Frames frames = new(core, vma.Value, gate);
                for (int frame = 1; frame <= DuplicateLimit; frame++)
                {
                    (long Errors, long Warnings) before = Counts(instance);
                    Assert.True(frames.Canary.Inject().IsSuccess, name);
                    frames.Run();
                    Assert.True(Counts(instance) == (before.Errors + 1, before.Warnings), $"{name}, frame {frame}: {Describe(instance, before, sink)}");
                }
            }
            finally
            {
                vma.Value.Destroy();
            }

            adapters++;
        }

        Assert.True(adapters > 0);
    }

    // The prologue's cost: Record allocates no managed memory through the real seam, with an injection pending (the
    // barrier) and without one. The command buffer is never submitted, so the layer reports nothing. The first round is
    // a warm-up (the JIT).
    [Fact]
    [Trait("Category", "Gpu")]
    public void Record_DoesNotAllocate()
    {
        foreach (Gpu gpu in fixture.Gpus)
        {
            using Frames frames = new(gpu.Core, gpu.Vma, gpu.Gate);
            (long Errors, long Warnings) before = Counts(fixture.Instance);

            long allocated = frames.MeasureRecord(rounds: 100);

            Assert.True(allocated == 0, $"{gpu.Name}: 100 rounds allocated {allocated} bytes");
            Assert.True(Counts(fixture.Instance) == before, $"{gpu.Name}: {Describe(fixture.Instance, before, fixture.Sink)}");
        }
    }

    private static (long Errors, long Warnings) Counts(VulkanInstance instance) => (instance.ValidationErrors, instance.ValidationWarnings);

    private static string Describe(VulkanInstance instance, (long Errors, long Warnings) before, ValidationLog sink) =>
        $"{instance.ValidationErrors - before.Errors} errors, {instance.ValidationWarnings - before.Warnings} warnings: {string.Join(" | ", sink.Entries.TakeLast(3))}";

    /// <summary>A canary and one frame slot of a device; <see cref="Run"/> records a frame that holds only the canary's prologue.</summary>
    private sealed class Frames : IDisposable
    {
        private readonly FrameSlots _slots;
        private readonly FrameRecorder.NativeCommands _native;

        public Frames(VulkanDeviceCore core, VmaHandle vma, VulkanCallGate gate)
        {
            Result<FrameSlots> slots = FrameSlots.Create(core, 1, new HeapAllocator(), gate);
            Assert.True(slots.IsSuccess, slots.ToString());
            _slots = slots.Value;
            _native = new FrameRecorder.NativeCommands(core.Device);
            Canary = new ValidationCanary(core, vma, gate);
        }

        public ValidationCanary Canary { get; }

        /// <summary>Records the canary into slot 0's command buffer, submits it (where the layer reports), and waits.</summary>
        public void Run()
        {
            Assert.True(_slots.Wait(0, _timeout).IsSuccess && _slots.Begin(0).IsSuccess);
            Result<CommandBuffer> commands = _slots.BeginRecording(0);
            Assert.True(commands.IsSuccess, commands.ToString());
            Canary.Record(_native, commands.Value.Handle);
            Assert.True(_slots.Submit(0, [], []).IsSuccess);
            Assert.True(_slots.Wait(0, _timeout).IsSuccess);
        }

        /// <summary>
        /// Runs a warm-up round and then <paramref name="rounds"/> rounds of an injection, a pending
        /// <see cref="ValidationCanary.Record"/> and an idle one, each round into slot 0's command buffer freshly reset and
        /// never submitted (a second barrier in one command buffer would be reported at record time), and returns the
        /// bytes the measured records allocated.
        /// </summary>
        public long MeasureRecord(int rounds)
        {
            long allocated = 0;
            for (int i = 0; i <= rounds; i++)
            {
                Assert.True(_slots.Wait(0, _timeout).IsSuccess && _slots.Begin(0).IsSuccess);
                Result<CommandBuffer> commands = _slots.BeginRecording(0);
                Assert.True(commands.IsSuccess, commands.ToString());
                VkCommandBuffer handle = commands.Value.Handle;
                Assert.True(Canary.Inject().IsSuccess);
                long start = GC.GetAllocatedBytesForCurrentThread();
                Canary.Record(_native, handle);
                Canary.Record(_native, handle);
                allocated += i == 0 ? 0 : GC.GetAllocatedBytesForCurrentThread() - start;
            }

            return allocated;
        }

        public void Dispose()
        {
            Assert.True(_slots.WaitIdle(_timeout).IsSuccess);
            _slots.Dispose();
            Canary.Dispose();
        }
    }
}
