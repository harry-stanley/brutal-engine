using System;
using System.Linq;
using Brutal.VulkanApi;
using BrutalEngine.Core;
using BrutalEngine.Graphics.Backend;
using BrutalEngine.Graphics.Vulkan.Recording;
using BrutalEngine.Graphics.Vulkan.Tests.Resources;
using Xunit;
using Gpu = BrutalEngine.Graphics.Vulkan.Tests.Resources.GpuResourceFixture.Gpu;

namespace BrutalEngine.Graphics.Vulkan.Tests.Recording;

/// <summary>
/// The frame recorder's loop (docs/design/graphics-vulkan.md section 10, "Render passes", and section 13, rule 3): kinds
/// it doesn't record stop it with the internal error and nothing after them, a malformed stream throws, and neither
/// successes nor failures allocate; and on every suitable real adapter of one shared validated instance passes that clear
/// the target and draw the triangle (with raw commands inside them), validation-clean and read back.
/// </summary>
public sealed unsafe class FrameRecorderTests(GpuResourceFixture fixture) : IClassFixture<GpuResourceFixture>
{
    private static readonly VkCommandBuffer _commands = new(0x7200);

    /// <summary>Every kind but the ones this recorder records.</summary>
    public static TheoryData<CommandKind> UnhandledKinds => new(Enum.GetValues<CommandKind>().Except([CommandKind.BeginRenderPass, CommandKind.EndRenderPass]));

    // AC5: inside an open pass, an unhandled record stops the recording with the internal error; the pass's begin was
    // recorded, and neither that record nor the end after it was.
    [Theory]
    [MemberData(nameof(UnhandledKinds))]
    public void UnhandledKind_Fails(CommandKind kind)
    {
        FakeObjects objects = new();
        using PlanBuilder plan = new();
        plan.BeginPass([PassRecorderTests.Color(objects.AddView(8, 8).Id)]).AddDefault(kind).EndPass();
        RecordingCommands native = new();

        Result result = new FrameRecorder(native).Record(_commands, plan.Plan, objects.Context);

        Assert.Equal((ErrorKind.Native, FrameRecorder.UnhandledKind), (result.Error.Kind, result.Error.Message));
        Assert.Equal([typeof(RecordingCommands.Begin), typeof(RecordingCommands.Viewport), typeof(RecordingCommands.Scissor)], native.Calls.Select(c => c.GetType()));
    }

    // A truncated record is the reader's InvalidOperationException, after the records before it were recorded.
    [Fact]
    public void Record_MalformedStream_ThrowsAfterEarlierRecords()
    {
        FakeObjects objects = new();
        using PlanBuilder plan = new();
        plan.BeginPass([PassRecorderTests.Color(objects.AddView(8, 8).Id)]).EndPass();
        byte[] stream = [.. plan.Commands, 1, 2, 3, 4];
        RecordingCommands native = new();
        FrameRecorder recorder = new(native);

        Assert.Throws<InvalidOperationException>(() => recorder.Record(_commands, GraphicsInternals.NewFramePlan(0, 0, stream, []), objects.Context));

        Assert.Equal(4, native.Calls.Count);
    }

    [Fact]
    public void Constructor_NullArguments_Throw()
    {
        Assert.Equal("native", Assert.Throws<ArgumentNullException>(() => new FrameRecorder((FrameRecorder.INative)null!)).ParamName);
        Assert.Equal("core", Assert.Throws<ArgumentNullException>(() => new FrameRecorder((Vulkan.Devices.VulkanDeviceCore)null!)).ParamName);
    }

    // A pass with only a clear, through the real seam: the begin's clear fills the whole target and the end lets the copy
    // and the submit run validation-clean. Without the begin nothing clears the target; without the end the copy runs
    // inside the pass, which validation reports.
    [Fact]
    [Trait("Category", "Gpu")]
    public void ClearPass_RecordsAndClears()
    {
        OnEveryGpu(gpu =>
        {
            using TriangleScene scene = new(gpu);
            using PlanBuilder plan = new();
            plan.BeginPass([scene.Attachment]).EndPass();
            FrameRecorder recorder = new(gpu.Core);

            uint[] pixels = scene.Render(commands => Assert.True(recorder.Record(commands, plan.Plan, scene.Context).IsSuccess));

            Assert.True(Array.TrueForAll(pixels, p => p == TriangleScene.Clear), $"{gpu.Name}: {pixels.Count(p => p != TriangleScene.Clear)} pixels aren't the clear color");
        });
    }

    // The documented allocation-free failures, and a success, on the host with a seam that does nothing: each stream is
    // recorded once to warm up, then 100 times in the measured window.
    [Fact]
    public void Record_SuccessAndFailures_DoNotAllocate()
    {
        FakeObjects objects = new();
        AttachmentCommand color = PassRecorderTests.Color(objects.AddView(8, 8).Id);
        byte[][] streams =
        [
            Stream(p => p.BeginPass([color], color).EndPass()),
            Stream(p => p.AddDefault(CommandKind.Dispatch)),
            Stream(p => p.Add(CommandKind.BeginRenderPass, new BeginRenderPassCommand { ColorCount = 2 }, (ReadOnlySpan<AttachmentCommand>)[color])),
            Stream(p => p.BeginPass([color with { View = 999 }])),
        ];
        FrameRecorder recorder = new(new NullCommands());
        RecorderContext context = objects.Context;
        int failures = 0;
        foreach (byte[] stream in streams)
        {
            failures += recorder.Record(_commands, GraphicsInternals.NewFramePlan(0, 0, stream, []), context).IsFailure ? 1 : 0;
        }

        long start = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 100; i++)
        {
            foreach (byte[] stream in streams)
            {
                failures += recorder.Record(_commands, GraphicsInternals.NewFramePlan(0, 0, stream, []), context).IsFailure ? 1 : 0;
            }
        }

        long allocated = GC.GetAllocatedBytesForCurrentThread() - start;
        Assert.Equal(0, allocated);
        Assert.Equal(101 * (streams.Length - 1), failures);
    }

    private static byte[] Stream(Func<PlanBuilder, PlanBuilder> build)
    {
        using PlanBuilder plan = new();
        return build(plan).Commands.ToArray();
    }

    // The real seam's pass calls observed through the driver: the begin's clear fills the corners, the reset viewport and
    // scissor let the raw draw run validation-clean (a draw with either dynamic state unset is a validation error) and put
    // the triangle where the flipped full viewport puts it, and the end lets the copy and the submit run clean.
    [Fact]
    [Trait("Category", "Gpu")]
    public void ClearPass_WithRawDraw_RecordsAndRendersCleanly()
    {
        OnEveryGpu(gpu =>
        {
            using TriangleScene scene = new(gpu);
            using PlanBuilder begin = new();
            using PlanBuilder end = new();
            begin.BeginPass([scene.Attachment]);
            end.EndPass();
            FrameRecorder recorder = new(gpu.Core);

            uint[] pixels = scene.Render(commands =>
            {
                Assert.True(recorder.Record(commands, begin.Plan, scene.Context).IsSuccess);
                scene.DrawRaw(commands);
                Assert.True(recorder.Record(commands, end.Plan, scene.Context).IsSuccess);
            });

            AssertTriangle(gpu, pixels);
        });
    }

    // The red triangle (left half, apex up), checked inside and at a point outside it mirrored top to bottom, so a
    // viewport that isn't flipped fails; the corners, the top middle and the right half are the clear color.
    internal static void AssertTriangle(Gpu gpu, uint[] pixels)
    {
        (int X, int Y, uint Expected)[] samples =
        [
            (0, 0, TriangleScene.Clear), (63, 0, TriangleScene.Clear), (0, 63, TriangleScene.Clear), (63, 63, TriangleScene.Clear), (32, 2, TriangleScene.Clear),
            (16, 40, TriangleScene.Red), (8, 56, TriangleScene.Red), (8, 7, TriangleScene.Clear), (48, 40, TriangleScene.Clear), (40, 56, TriangleScene.Clear),
        ];
        foreach ((int x, int y, uint expected) in samples)
        {
            uint actual = TriangleScene.Pixel(pixels, x, y);
            Assert.True(expected == actual, $"{gpu.Name}: pixel ({x}, {y}) is 0x{actual:X8}, expected 0x{expected:X8}");
        }
    }

    /// <summary>A seam that does nothing, for the host allocation row.</summary>
    private sealed class NullCommands : FrameRecorder.INative
    {
        public void BeginRendering(VkCommandBuffer commands, VkRenderingInfo* info)
        {
        }

        public void EndRendering(VkCommandBuffer commands)
        {
        }

        public void SetViewport(VkCommandBuffer commands, VkViewport* viewport)
        {
        }

        public void SetScissor(VkCommandBuffer commands, VkRect2D* scissor)
        {
        }
    }

    // Runs a row on every suitable adapter, checking the instance's validation counts didn't change.
    private void OnEveryGpu(Action<Gpu> body)
    {
        foreach (Gpu gpu in fixture.Gpus)
        {
            (long Errors, long Warnings) counts = (fixture.Instance.ValidationErrors, fixture.Instance.ValidationWarnings);
            body(gpu);
            Assert.True(counts == (fixture.Instance.ValidationErrors, fixture.Instance.ValidationWarnings), $"{gpu.Name}: validation reported {fixture.Instance.ValidationErrors - counts.Errors} errors, {fixture.Instance.ValidationWarnings - counts.Warnings} warnings: {string.Join(" | ", fixture.Sink.Entries.TakeLast(3))}");
        }
    }
}
