using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using Brutal.VulkanApi;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
using BrutalEngine.Core.Memory;
using BrutalEngine.Graphics.Backend;
using BrutalEngine.Graphics.Vulkan.Instances;
using BrutalEngine.Graphics.Vulkan.Memory;
using BrutalEngine.Graphics.Vulkan.Resources;
using BrutalEngine.Graphics.Vulkan.Tests.EndToEnd;
using BrutalEngine.Graphics.Vulkan.Tests.Validation;
using BrutalEngine.Graphics.Vulkan.Validation;
using BrutalEngine.Platform;
using BrutalEngine.Platform.Sdl3;
using Xunit;

namespace BrutalEngine.Graphics.Vulkan.Tests.DeviceLoss;

/// <summary>
/// Recovery from a device loss on the real Vulkan backend (docs/design/graphics.md section 12, graphics-vulkan.md section
/// 12, "Teardown and recreation"): a loss forced at a fence wait, a submit, an acquire, a present or a resource creation,
/// through the front end's fault seam or through the backend's call gate (a <c>VK_ERROR_DEVICE_LOST</c> the backend
/// detects itself), then <see cref="GraphicsDevice.Recover"/>. Each row checks what only the Vulkan backend shows: the
/// old <see cref="VulkanDevice"/>, its device core and its instance are destroyed, its VMA allocations are all released,
/// without one backend leak line for the objects the recovery dropped, a new device and instance replace them, both
/// swapchains come back, the owners run in order, every old handle is stale, and the next frames render and stay
/// validation-clean.
/// </summary>
/// <remarks>
/// <para>
/// Each row starts an <c>SdlPlatform</c> with two windows, so it runs in the end-to-end collection, alone. The windows are
/// desktop windows where the machine has a desktop session (the RTX host's Wayland or X11 session, the Windows runner),
/// otherwise headless ones on SDL's <c>offscreen</c> driver (lavapipe on the Linux runner); the device takes the default
/// adapter for the first window, which is the RTX on the dev host and lavapipe with <c>VK_DRIVER_FILES</c> set to it.
/// </para>
/// <para>
/// The front end's seam and its validation canary are internal to Graphics, which grants internals to its own tests and
/// the conformance suite only: the seam's property and the device's backend field are reached with
/// <see cref="UnsafeAccessorAttribute"/>, and the seam's <c>InjectLoss</c>, whose operation parameter is an internal enum
/// (which an accessor can't name), by reflection. Both bind by name when first called, so a renamed member fails these
/// rows at run time, not the build: a renamed accessor target with a <see cref="MissingMemberException"/>, a renamed
/// seam operation with an <see cref="ArgumentException"/> from <see cref="Enum.Parse(Type, string)"/>, and an exception
/// thrown by <c>InjectLoss</c> itself arrives wrapped in a <see cref="TargetInvocationException"/>.
/// </para>
/// </remarks>
[Collection(EndToEndGroup.Name)]
[Trait("Category", "Gpu")]
public sealed class RecoveryTests(ITestOutputHelper output)
{
    private const int WarmFrames = 3;
    private const int FramesAfterRecovery = 120;
    private const int LossCode = (int)VkResult.ErrorDeviceLost;
    private const int TargetSize = 64;
    private const int BytesPerRow = TextureBufferCopy.RowPitchAlignment;
    private const string LeakPrefix = "Backend leak: ";

    // Exact in UNORM8: bytes 0, 51, 102, 255.
    private static readonly ColorValue _clear = new(0f, 0.2f, 0.4f, 1f);

    // Per point: the front end's seam operation, the backend's call, and the operation the DeviceLost event names.
    private static readonly Dictionary<Point, (string FrontEnd, VulkanCall Backend, string Operation)> _points = new()
    {
        [Point.FenceWait] = ("WaitForFrame", VulkanCall.WaitForFences, "BeginFrame"),
        [Point.Submit] = ("Execute", VulkanCall.QueueSubmit2, "SubmitFrame"),
        [Point.Acquire] = ("AcquireImage", VulkanCall.AcquireNextImage, "AcquireSwapchainImage"),
        [Point.Present] = ("Present", VulkanCall.QueuePresent, "SubmitFrame"),
        [Point.CreateBuffer] = ("CreateBuffer", VulkanCall.CreateBuffer, "CreateBuffer"),
    };

    private static readonly string[] _seams = ["FrontEnd", "Backend"];

    private enum Point
    {
        FenceWait,
        Submit,
        Acquire,
        Present,
        CreateBuffer,
    }

    public static TheoryData<string, string> Points => new(
        from point in Enum.GetNames<Point>()
        from seam in _seams
        select (point, seam));

    [Theory]
    [MemberData(nameof(Points))]
    public void ForcedLoss_Recover_Renders(string point, string seam)
    {
        using var rig = Rig.Open();
        GraphicsDevice device = rig.Device;
        output.WriteLine($"Adapter: {device.Adapter.Name}, SDL driver: {rig.Platform.VideoDriver}, loss at {point} through the {seam} seam");
        List<Call> journal = [];
        Owner<TriangleDraw> draw = new("draw", journal, d => new TriangleDraw(d, d.GetSwapchainInfo(rig.Swapchains[0]).Format));
        Owner<Offscreen> offscreen = new("offscreen", journal, d => new Offscreen(d));
        using GpuOwnerRegistration first = device.RegisterOwner(draw.Make(device));
        using GpuOwnerRegistration second = device.RegisterOwner(offscreen.Make(device));

        // Objects of the test's own, never destroyed: the recovery must leave each handle stale.
        BufferHandle buffer = Created(device.CreateBuffer(new BufferDescription { Size = 256, Usage = BufferUsage.Uniform, DebugName = "kept buffer" }));
        TextureHandle texture = Created(device.CreateTexture(new TextureDescription { Format = TextureFormat.Rgba8Unorm, Width = 8, Height = 8, Usage = TextureUsage.Sampled, DebugName = "kept texture" }));
        TextureViewHandle view = Created(device.CreateTextureView(new TextureViewDescription { Texture = texture, DebugName = "kept view" }));
        SamplerHandle sampler = Created(device.CreateSampler(new SamplerDescription { MinFilter = Filter.Linear, DebugName = "kept sampler" }));
        BindGroupLayoutHandle groupLayout = Created(device.CreateBindGroupLayout(new BindGroupLayoutDescription
        {
            Entries = new BindGroupLayoutEntry[] { new(0, ShaderStages.Vertex, BindingType.UniformBuffer), new(1, ShaderStages.Fragment, BindingType.Sampler) },
            DebugName = "kept group layout",
        }));
        BindGroupHandle group = Created(device.CreateBindGroup(new BindGroupDescription
        {
            Layout = groupLayout,
            Entries = new[] { BindGroupEntry.FromBuffer(0, new BufferBinding(buffer)), BindGroupEntry.FromSampler(1, sampler) },
            DebugName = "kept group",
        }));
        SwapchainImage[] images = Warm(rig, draw.Made);

        VulkanDevice old = LoseAt(rig, Enum.Parse<Point>(point), seam == "Backend", draw.Made);
        VulkanDevice now = Recover(rig, old);

        Assert.Equal(
            [new("offscreen", "lost", old, true, false), new("draw", "lost", old, true, false), new("draw", "recreated", now, false, false), new("offscreen", "recreated", now, false, false)],
            journal);
        AssertStale(() => device.Destroy(buffer));
        AssertStale(() => device.GetDefaultView(texture));
        AssertStale(() => device.Destroy(view));
        AssertStale(() => device.Destroy(sampler));
        AssertStale(() => device.Destroy(group));
        AssertStale(() => device.Destroy(groupLayout));
        Offscreen dropped = offscreen.Dropped!;
        AssertStale(() => device.GetDefaultView(dropped.Target));
        AssertStale(() => device.Destroy(dropped.Readback));
        foreach (SwapchainImage image in images)
        {
            AssertStale(() => device.GetDefaultView(image.Texture));
            AssertStale(() => device.Destroy(image.View));
        }

        int logged = rig.Log.Entries.Count;
        RenderAfterRecovery(rig, draw.Made!);
        AssertPixels(offscreen.Made!.Render(device));
        Assert.True(device.WaitIdle().IsSuccess);
        Assert.Same(now, rig.Backend);
        rig.AssertNoValidationMessages();
        draw.Made!.Dispose();
        offscreen.Made.Dispose();
        rig.Dispose();
        rig.AssertNothingLoggedSince(logged);
    }

    [Fact]
    public void Recover_OldDeviceFullyReleased()
    {
        using var rig = Rig.Open();
        GraphicsDevice device = rig.Device;
        output.WriteLine($"Adapter: {device.Adapter.Name}, SDL driver: {rig.Platform.VideoDriver}");
        List<Call> journal = [];
        Owner<TriangleDraw> draw = new("draw", journal, d => new TriangleDraw(d, d.GetSwapchainInfo(rig.Swapchains[0]).Format));
        using GpuOwnerRegistration registration = device.RegisterOwner(draw.Make(device));
        _ = Warm(rig, draw.Made);

        // What the front end drops at the loss without a backend call: a texture destroyed in the last submitted frame
        // (still queued for that frame), and a buffer with a write made after it (its staging block still pending).
        TextureHandle queued = Created(device.CreateTexture(new TextureDescription { Format = TextureFormat.Rgba8Unorm, Width = 16, Height = 16, Usage = TextureUsage.Sampled, DebugName = "queued texture" }));
        Assert.Equal(FrameStatus.Ready, device.BeginFrame(out CommandList commands));
        device.Destroy(queued);
        Assert.Equal(FrameStatus.Ready, device.SubmitFrame(commands));
        BufferHandle pending = Created(device.CreateBuffer(new BufferDescription { Size = 4096, Usage = BufferUsage.Vertex | BufferUsage.CopyDestination, DebugName = "pending buffer" }));
        Assert.True(device.WriteBuffer(pending, 0, new byte[4096]).IsSuccess);

        int logged = rig.Log.Entries.Count;
        VulkanDevice old = LoseAt(rig, Point.FenceWait, backendSeam: true, draw.Made);
        List<string> trace = [];
        old.DisposeTrace = trace;
        VulkanDevice now = Recover(rig, old);

        // The old device's disposal ran to its end, after its two swapchains and the windows' two surfaces, and destroyed
        // the queued texture and the pending buffer without reporting either (Recover checks that nothing was logged).
        string[] tail = old.Queries is null
            ? ["frame slots", "frame pools", "pipeline cache", "allocator", "device", "instance"]
            : ["frame slots", "query pools", "frame pools", "pipeline cache", "allocator", "device", "instance"];
        Assert.Equal(tail, trace.SkipWhile(step => step != "frame slots"));
        Assert.Equal((2, 2), (trace.Count(step => step == "swapchain"), trace.Count(step => step == "surface")));
        Assert.Contains("texture", trace);
        Assert.Contains("buffer", trace);
        Assert.DoesNotContain(rig.Log.Entries.Skip(logged), e => e.Message.StartsWith(LeakPrefix, StringComparison.Ordinal));
        Assert.NotSame(old, now);

        int after = rig.Log.Entries.Count;
        RenderAfterRecovery(rig, draw.Made!);
        Assert.True(device.WaitIdle().IsSuccess);
        rig.AssertNoValidationMessages();
        draw.Made!.Dispose();
        rig.Dispose();
        rig.AssertNothingLoggedSince(after);
    }

    [Fact]
    public void Recover_KeepsValidationCounts()
    {
        using var rig = Rig.Open();
        GraphicsDevice device = rig.Device;
        output.WriteLine($"Adapter: {device.Adapter.Name}, SDL driver: {rig.Platform.VideoDriver}");
        _ = Warm(rig, null);

        // On the old device: the layer's own error from the canary, then three warnings as the layer would send them (no
        // violation is known to give a warning on every driver), so errors and warnings differ.
        InjectValidationError(device);
        Assert.Equal(FrameStatus.Ready, Frame(rig, null).Submitted);
        Assert.True(device.WaitIdle().IsSuccess);
        VulkanDevice old = rig.Backend;
        Send(old, FakeMessage.Warning, 3);
        (long Errors, long Warnings) before = Counts(device);
        output.WriteLine($"Old device: {before}");
        Assert.True(before.Errors > 0 && before.Errors != before.Warnings, $"the canary gave {before}");

        VulkanDevice now = Recover(rig, LoseAt(rig, Point.Submit, backendSeam: false, null));

        Assert.Equal(before, Counts(device));
        Send(now, FakeMessage.Error, 2);
        Send(now, FakeMessage.Warning, 1);
        Assert.Equal((before.Errors + 2, before.Warnings + 1), Counts(device));
    }

    // Opens and submits frames until both swapchains present; returns the images of the last.
    private static SwapchainImage[] Warm(Rig rig, TriangleDraw? draw)
    {
        SwapchainImage[] images = [];
        for (int i = 0; i < WarmFrames; i++)
        {
            FrameResult frame = Frame(rig, draw);
            Assert.True(frame.Begun == FrameStatus.Ready && frame.Submitted == FrameStatus.Ready && frame.First is AcquireStatus.Acquired or AcquireStatus.Recreated && frame.Second is AcquireStatus.Acquired or AcquireStatus.Recreated, $"warm frame {i}: {frame}");
            images = frame.Images;
        }

        return images;
    }

    // Arms the loss at the point, through the backend's gate (a VK_ERROR_DEVICE_LOST the backend detects) or the front
    // end's seam, and runs the call that meets it: each answers with the loss, which marks the device lost and raises
    // DeviceLost once, naming the call. Returns the backend device the loss left behind.
    private static VulkanDevice LoseAt(Rig rig, Point point, bool backendSeam, TriangleDraw? draw)
    {
        GraphicsDevice device = rig.Device;
        VulkanDevice old = rig.Backend;
        (string frontEnd, VulkanCall call, string operation) = _points[point];
        VulkanFaultInjector faults = new();
        if (backendSeam)
        {
            faults.FailNth(call, 1, VkResult.ErrorDeviceLost);
            old.Gate.Faults = faults;
        }
        else
        {
            InjectLoss(device, frontEnd);
        }

        if (point == Point.CreateBuffer)
        {
            Result<BufferHandle> created = device.CreateBuffer(new BufferDescription { Size = 64, Usage = BufferUsage.Uniform, DebugName = "lost buffer" });
            Assert.Equal((ErrorKind.Unavailable, LossCode), (created.Error.Kind, created.Error.NativeCode));
        }
        else
        {
            FrameResult frame = Frame(rig, draw);
            (FrameStatus Begun, AcquireStatus First, AcquireStatus Second) expected = point switch
            {
                Point.FenceWait => (FrameStatus.DeviceLost, AcquireStatus.DeviceLost, AcquireStatus.DeviceLost),
                Point.Acquire => (FrameStatus.Ready, AcquireStatus.DeviceLost, AcquireStatus.DeviceLost),
                _ => (FrameStatus.Ready, AcquireStatus.Acquired, AcquireStatus.Acquired),
            };
            Assert.Equal(expected, (frame.Begun, Normal(frame.First), Normal(frame.Second)));
            Assert.Equal(FrameStatus.DeviceLost, frame.Submitted);
        }

        old.Gate.Faults = null;
        Assert.False(backendSeam && VulkanDeviceTests.StillArmed(faults, call), $"{call} wasn't reached");
        Assert.True(device.IsLost);
        DeviceLostEventArgs loss = Assert.Single(rig.Losses);
        Assert.Equal((operation, LossCode, false), (loss.Operation, loss.NativeCode, loss.TimedOut));
        Assert.Same(old, rig.Backend);
        return old;
    }

    // Runs Recover and checks what the backend shows of it: the device isn't lost, its backend device is a new one with an
    // instance of its own, and the old one is gone with its device core and instance, after its disposal released every
    // VMA allocation it held. Each allocation belongs to a buffer, a texture or the validation canary's image, which the
    // disposal destroys, so their count when the recovery starts must equal the buffers and textures its trace destroyed,
    // plus the canary's image when it has one. Nothing is logged at Warning or above meanwhile: the old device's disposal
    // reports none of the objects the recovery dropped as a backend leak, and the layer reports nothing at the old
    // device's or instance's destruction.
    private static VulkanDevice Recover(Rig rig, VulkanDevice old)
    {
        uint allocations = BackendLeakReport.VmaAllocationCount(Vma(old), default);
        int canary = Canary(old) is { } image && !image.Image.IsNull() ? 1 : 0;
        List<string> trace = old.DisposeTrace ??= [];
        int logged = rig.Log.Entries.Count;

        Result recovered = rig.Device.Recover();

        Assert.True(recovered.IsSuccess, recovered.ToString());
        VulkanDevice now = rig.Backend;
        Assert.False(rig.Device.IsLost);
        Assert.NotSame(old, now);
        Assert.NotSame(old.Instance, now.Instance);
        Assert.True(old.Core.IsDisposed && old.Instance.IsDisposed, "the old device core or instance is alive");
        Assert.False(now.Core.IsDisposed || now.Instance.IsDisposed);
        Assert.True(allocations > 0, "the old device held no VMA allocation");
        Assert.Equal(allocations, (uint)(trace.Count(step => step is "buffer" or "texture") + canary));
        Assert.DoesNotContain(rig.Log.Entries.Skip(logged), e => e.Message.StartsWith(LeakPrefix, StringComparison.Ordinal));
        string[] warnings = [.. rig.Log.Entries.Skip(logged).Where(e => e.Level >= LogLevel.Warning).Select(e => e.Message)];
        Assert.True(warnings.Length == 0, string.Join('\n', warnings));
        return now;
    }

    // The frames after a recovery: the first acquire of each swapchain recreates it in place, every frame then renders.
    private static void RenderAfterRecovery(Rig rig, TriangleDraw draw)
    {
        for (int i = 0; i < FramesAfterRecovery; i++)
        {
            FrameResult frame = Frame(rig, draw);
            AcquireStatus expected = i == 0 ? AcquireStatus.Recreated : AcquireStatus.Acquired;
            Assert.True(frame.Begun == FrameStatus.Ready && frame.Submitted == FrameStatus.Ready, $"frame {i} after the recovery: {frame}");
            Assert.True(i == 0 ? frame.First == expected && frame.Second == expected : Normal(frame.First) == expected && Normal(frame.Second) == expected, $"frame {i} after the recovery: {frame}");
        }
    }

    // One frame: acquires both swapchains, draws the triangles into the first, and lets the front end clear the second.
    private static FrameResult Frame(Rig rig, TriangleDraw? draw)
    {
        _ = rig.Platform.PumpEvents();
        FrameStatus begun = rig.Device.BeginFrame(out CommandList commands);
        AcquireStatus first = commands.AcquireSwapchainImage(rig.Swapchains[0], out SwapchainImage image0);
        AcquireStatus second = commands.AcquireSwapchainImage(rig.Swapchains[1], out SwapchainImage image1);
        if (draw is not null && first is AcquireStatus.Acquired or AcquireStatus.Recreated)
        {
            RenderPassEncoder pass = commands.BeginRenderPass(new RenderPassDescription { ColorAttachments = [new ColorAttachment(image0.View, LoadOp.Clear, StoreOp.Store, _clear)] });
            draw.Record(pass);
            pass.End();
        }

        return new FrameResult(begun, first, second, rig.Device.SubmitFrame(commands), [image0, image1]);
    }

    // A recreation for a suboptimal or out-of-date image a compositor asked for counts as an acquire.
    private static AcquireStatus Normal(AcquireStatus status) => status == AcquireStatus.Recreated ? AcquireStatus.Acquired : status;

    private static void AssertStale(Action use) => Assert.Throws<StaleHandleException>(use);

    // Inside the red triangle, inside the green one, and the clear color in a corner (EndToEndTests' triangles).
    private static void AssertPixels(byte[] pixels)
    {
        Assert.Equal((255, 0, 0, 255), Pixel(pixels, 16, 41));
        Assert.Equal((0, 255, 0, 255), Pixel(pixels, 48, 41));
        Assert.Equal((0, 51, 102, 255), Pixel(pixels, 0, 0));
    }

    private static (int R, int G, int B, int A) Pixel(byte[] pixels, int x, int y)
    {
        int offset = (y * BytesPerRow) + (x * 4);
        return (pixels[offset], pixels[offset + 1], pixels[offset + 2], pixels[offset + 3]);
    }

    private static (long Errors, long Warnings) Counts(GraphicsDevice device) => (device.Statistics.ValidationErrors, device.Statistics.ValidationWarnings);

    // Sends validation messages to a backend device's instance sink, as the layer's messenger would.
    private static void Send(VulkanDevice device, VkDebugUtilsMessageSeverityFlagsEXT severity, int count)
    {
        nint userData = Sink(device.Instance)!.UserData;
        for (int i = 0; i < count; i++)
        {
            Assert.True(!FakeMessage.Send(userData, severity, FakeMessage.Validation));
        }
    }

    // Arms the front end's seam: the next call of the operation reports a loss with VK_ERROR_DEVICE_LOST's code.
    private static void InjectLoss(GraphicsDevice device, string operation)
    {
        object seam = Faults(device);
        Type type = seam.GetType();
        object member = Enum.Parse(type.GetNestedType("Operation", BindingFlags.NonPublic) ?? throw new MissingMemberException(type.FullName, "Operation"), operation);
        MethodInfo inject = type.GetMethod("InjectLoss") ?? throw new MissingMethodException(type.FullName, "InjectLoss");
        _ = inject.Invoke(seam, [member, 1, new EngineError(ErrorKind.Unavailable, "injected loss", LossCode)]);
    }

    private static T Created<T>(Result<T> result)
    {
        Assert.True(result.IsSuccess, result.ToString());
        return result.Value;
    }

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "get_Faults")]
    [return: UnsafeAccessorType("BrutalEngine.Graphics.Internal.FaultSeam, BrutalEngine.Graphics")]
    private static extern object Faults(GraphicsDevice device);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "InjectValidationError")]
    private static extern void InjectValidationError(GraphicsDevice device);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_backend")]
    private static extern ref IBackendDevice BackendOf(GraphicsDevice device);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_vma")]
    private static extern ref VmaHandle Vma(VulkanDevice device);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_canary")]
    private static extern ref ValidationCanary? Canary(VulkanDevice device);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_sink")]
    private static extern ref ValidationSink? Sink(VulkanInstance instance);

    private readonly record struct FrameResult(FrameStatus Begun, AcquireStatus First, AcquireStatus Second, FrameStatus Submitted, SwapchainImage[] Images);

    // One owner callback: which owner, which call, the backend device at the time, whether the device was lost, and
    // whether that backend device was already disposed.
    private readonly record struct Call(string Owner, string Name, IBackendDevice Backend, bool Lost, bool BackendDisposed);

    // An owner that makes its resources with make, drops them unreleased at a loss and makes them again at the
    // recreation, journaling each call.
    private sealed class Owner<T>(string name, List<Call> journal, Func<GraphicsDevice, T> make) : IGpuResourceOwner
        where T : class
    {
        public T? Made { get; private set; }

        public T? Dropped { get; private set; }

        public Owner<T> Make(GraphicsDevice device)
        {
            Made = make(device);
            return this;
        }

        public void OnDeviceLost(GraphicsDevice device)
        {
            journal.Add(Journal("lost", device));
            (Dropped, Made) = (Made, null);
        }

        public Result OnDeviceRecreated(GraphicsDevice device)
        {
            journal.Add(Journal("recreated", device));
            Made = make(device);
            return Result.Success;
        }

        private Call Journal(string call, GraphicsDevice device)
        {
            var backend = (VulkanDevice)BackendOf(device);
            return new Call(name, call, backend, device.IsLost, backend.Core.IsDisposed);
        }
    }

    // The triangles drawn into an Rgba8Unorm target and copied into a readback buffer.
    private sealed class Offscreen(GraphicsDevice device) : IDisposable
    {
        private readonly TriangleDraw _draw = new(device, TextureFormat.Rgba8Unorm);

        public TextureHandle Target { get; } = Created(device.CreateTexture(new TextureDescription { Format = TextureFormat.Rgba8Unorm, Width = TargetSize, Height = TargetSize, Usage = TextureUsage.ColorTarget | TextureUsage.CopySource, DebugName = "recovery target" }));

        public BufferHandle Readback { get; } = Created(device.CreateBuffer(new BufferDescription { Size = BytesPerRow * TargetSize, Usage = BufferUsage.CopyDestination, Memory = MemoryIntent.Readback, DebugName = "recovery readback" }));

        public byte[] Render(GraphicsDevice on)
        {
            Assert.Equal(FrameStatus.Ready, on.BeginFrame(out CommandList commands));
            RenderPassEncoder pass = commands.BeginRenderPass(new RenderPassDescription { ColorAttachments = [new ColorAttachment(on.GetDefaultView(Target), LoadOp.Clear, StoreOp.Store, _clear)] });
            _draw.Record(pass);
            pass.End();
            commands.CopyTextureToBuffer(new TextureBufferCopy { Texture = new TextureLocation(Target), Region = new TextureRegion(0, 0, TargetSize, TargetSize), Buffer = Readback, BytesPerRow = BytesPerRow });
            Assert.Equal(FrameStatus.Ready, on.SubmitFrame(commands));
            Assert.True(on.WaitIdle().IsSuccess);
            byte[] pixels = new byte[BytesPerRow * TargetSize];
            Assert.True(on.TryReadBuffer(Readback, 0, pixels));
            return pixels;
        }

        public void Dispose()
        {
            _draw.Dispose();
            device.Destroy(Readback);
            device.Destroy(Target);
        }
    }

    // A validated device on the default adapter with two windows and a Mailbox swapchain on each (FIFO where Mailbox
    // isn't offered), so a covered window's compositor never holds a present back. Made, used and disposed on the test's
    // thread; Dispose takes it down in reverse and checks the allocator for leaks.
    private sealed class Rig : IDisposable
    {
        private const string Name = nameof(RecoveryTests);
        private readonly Logger _logger;
        private readonly List<IWindow> _windows = [];
        private bool _disposed;

        private Rig(ValidationLog log, Logger logger)
        {
            Log = log;
            _logger = logger;
        }

        public ValidationLog Log { get; }

        public TrackingAllocator Allocator { get; } = new(new HeapAllocator(), Name);

        public SdlPlatform Platform { get; private set; } = null!;

        public GraphicsDevice Device { get; private set; } = null!;

        public SwapchainHandle[] Swapchains { get; } = new SwapchainHandle[2];

        public List<DeviceLostEventArgs> Losses { get; } = [];

        public VulkanDevice Backend => (VulkanDevice)BackendOf(Device);

        /// <summary>
        /// Opens the rig on desktop windows when this machine has a desktop session, else on headless ones; skips the
        /// test when headless windows can't present here (no driver offers <c>VK_EXT_headless_surface</c>, or
        /// <c>SDL_VIDEO_DRIVER</c> forces another driver). Any other failure fails the test.
        /// </summary>
        public static Rig Open()
        {
            ValidationLog log = new();
            (Logger logger, _) = ValidationLog.Create(log);
            Rig rig = new(log, logger);
            try
            {
                rig.Start();
                return rig;
            }
            catch
            {
                rig.Dispose();
                throw;
            }
        }

        public void AssertNoValidationMessages()
        {
            GraphicsStatistics statistics = Device.Statistics;
            Assert.True(statistics.ValidationErrors == 0 && statistics.ValidationWarnings == 0, statistics.ToString());
        }

        /// <summary>Asserts nothing was logged at Warning or above from entry <paramref name="start"/> on.</summary>
        public void AssertNothingLoggedSince(int start)
        {
            string[] messages = [.. Log.Entries.Skip(start).Where(e => e.Level >= LogLevel.Warning).Select(e => e.Message)];
            Assert.True(messages.Length == 0, string.Join('\n', messages));
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            try
            {
                if (Device is not null)
                {
                    foreach (SwapchainHandle swapchain in Swapchains.Where(s => !s.IsNull))
                    {
                        Device.Destroy(swapchain);
                    }

                    Device.Dispose();
                }

                _windows.ForEach(w => w.Dispose());
                Platform?.Dispose();
                Allocator.ThrowIfLeaks();
            }
            finally
            {
                _logger.Dispose();
            }
        }

        // Linux has a desktop session when SDL_VIDEO_DRIVER is unset, empty, wayland or x11 and WAYLAND_DISPLAY or
        // DISPLAY is set (the CI runner has neither); every other OS has one.
        private static bool HasDesktop()
        {
            if (!OperatingSystem.IsLinux())
            {
                return true;
            }

            string driver = Environment.GetEnvironmentVariable("SDL_VIDEO_DRIVER") ?? string.Empty;
            bool desktopDriver = driver.Length == 0 || driver.Equals("wayland", StringComparison.OrdinalIgnoreCase) || driver.Equals("x11", StringComparison.OrdinalIgnoreCase);
            return desktopDriver && !(string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY")) && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY")));
        }

        private void Start()
        {
            Result<VulkanBackend> backend = VulkanBackend.Create(new VulkanBackendOptions { AppDirectory = AppContext.BaseDirectory, Logger = _logger });
            Assert.True(backend.IsSuccess, backend.ToString());
            HeadlessMode mode = HasDesktop() ? HeadlessMode.None : HeadlessMode.Offscreen;
            Result<SdlPlatform> platform = SdlPlatform.Create(
                new PlatformOptions { Organization = "BrutalEngine", Application = Name, Headless = mode, Logger = _logger },
                new SdlPlatformOptions { VulkanLibraryPath = backend.Value.LoaderPath });
            SkipUnlessCreated(platform, mode);
            Platform = platform.Value;
            for (int i = 0; i < 2; i++)
            {
                Result<IWindow> window = Platform.CreateWindow(new WindowOptions { Title = $"{Name} {i}", ContentSize = new WindowSize(160, 120) });
                SkipUnlessCreated(window, mode);
                _windows.Add(window.Value);
            }

            Device = Created(GraphicsDevice.Create(backend.Value, new GraphicsDeviceOptions { Logger = _logger, Allocator = Allocator, CompatibleWindow = _windows[0], Validation = true, ApplicationName = Name }));
            Device.DeviceLost += (_, e) => Losses.Add(e);
            for (int i = 0; i < 2; i++)
            {
                SwapchainOptions options = new() { PresentMode = PresentMode.Mailbox, DebugName = $"recovery {i}" };
                Swapchains[i] = Created(Device.CreateSwapchain(_windows[i], options));
                if (Device.GetSwapchainInfo(Swapchains[i]).PresentMode != PresentMode.Mailbox)
                {
                    // The surface doesn't offer Mailbox (lavapipe on Windows): the backend fell back to FIFO with a
                    // warning, which every recreation would log again, so ask for FIFO itself. Before the first frame
                    // the swapchain and its surface are destroyed at once.
                    Device.Destroy(Swapchains[i]);
                    Swapchains[i] = Created(Device.CreateSwapchain(_windows[i], options with { PresentMode = PresentMode.Fifo }));
                }
            }
        }

        // Only a headless start may fail, as Unsupported: that machine can't present without a desktop.
        private static void SkipUnlessCreated<T>(Result<T> result, HeadlessMode mode)
        {
            if (!result.IsSuccess)
            {
                Assert.True(mode == HeadlessMode.Offscreen && result.Error.Kind == ErrorKind.Unsupported, result.ToString());
                Assert.Skip("No window can present here: " + result.Error.Message);
            }
        }
    }
}
