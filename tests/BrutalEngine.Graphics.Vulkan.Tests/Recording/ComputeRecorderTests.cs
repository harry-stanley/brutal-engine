using System;
using System.Linq;
using System.Runtime.InteropServices;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using BrutalEngine.Core;
using BrutalEngine.Graphics.Backend;
using BrutalEngine.Graphics.Vulkan.Recording;
using BrutalEngine.Graphics.Vulkan.Tests.Resources;
using Xunit;
using Gpu = BrutalEngine.Graphics.Vulkan.Tests.Resources.GpuResourceFixture.Gpu;

namespace BrutalEngine.Graphics.Vulkan.Tests.Recording;

/// <summary>
/// Compute passes, dispatches and push constants (docs/design/graphics-vulkan.md section 9, "Shader modules and
/// pipelines", its "Push constants" bullet, and section 13, rule 3) over the recording seam and made-up tables: each record's one call with its values, the last pipeline's
/// layout, and the guards that keep a dispatch or a push from reaching a driver without a pass, a pipeline or its bytes;
/// and on every suitable real adapter of one shared validated instance dispatch.slang's readback after a recorded
/// dispatch, the pushed bytes as the shader saw them, and 1,000 frames that allocate nothing.
/// </summary>
public sealed unsafe class ComputeRecorderTests(GpuResourceFixture fixture) : IClassFixture<GpuResourceFixture>
{
    private const long WaitNanoseconds = 5_000_000_000;
    private static readonly VkCommandBuffer _commands = new(0x7400);

    /// <summary>20 bytes (not a multiple of 16), each distinct, the last one 0xA5.</summary>
    private static readonly byte[] _bytes = [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18, 19, 0xA5];

    private static nint Timeout => unchecked((nint)WaitNanoseconds);

    // A push record becomes one call with the last pipeline's layout, the stages' flags (VERTEX 0x1, FRAGMENT 0x10,
    // COMPUTE 0x20, the Vulkan specification's values), the offset, and every byte of the record's trailing part.
    [Theory]
    [InlineData(ShaderStages.Compute, 0x20, 0)]
    [InlineData(ShaderStages.Vertex | ShaderStages.Fragment, 0x11, 4)]
    public void PushConstants_RecordsStagesOffsetAndEveryByte(ShaderStages stages, int flags, int offset)
    {
        FakeObjects objects = new();
        using PlanBuilder plan = new();
        plan.Add(CommandKind.SetPipeline, new SetPipelineCommand { Pipeline = objects.AddPipeline(true, 0x3002, 0x3102), IsCompute = true })
            .Add(CommandKind.PushConstants, new PushConstantsCommand { Stages = stages, Offset = offset, Size = _bytes.Length }, (ReadOnlySpan<byte>)_bytes);
        RecordingCommands native = new();

        Assert.True(new FrameRecorder(native).Record(_commands, plan.Plan, objects.Context).IsSuccess);

        Assert.Equal(2, native.Calls.Count);
        Assert.Equal(new RecordingCommands.PushConstantsCall(_commands, new VkPipelineLayout(0x3102), (VkShaderStageFlags)flags, offset, _bytes), native.Calls[1]);
    }

    // The last pipeline record sets the layout a push uses: after a compute pipeline and then a graphics one (each with
    // its own layout), the graphics layout; in the reverse order the compute one.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PushConstants_AfterSecondPipeline_UsesItsLayout(bool computeFirst)
    {
        FakeObjects objects = new();
        SetPipelineCommand graphics = new() { Pipeline = objects.AddPipeline(false, 0x3001, 0x3101) };
        SetPipelineCommand compute = new() { Pipeline = objects.AddPipeline(true, 0x3002, 0x3102), IsCompute = true };
        using PlanBuilder plan = new();
        plan.Add(CommandKind.SetPipeline, computeFirst ? compute : graphics).Add(CommandKind.SetPipeline, computeFirst ? graphics : compute)
            .Add(CommandKind.PushConstants, new PushConstantsCommand { Stages = ShaderStages.Vertex, Size = 4 }, (ReadOnlySpan<byte>)[9, 8, 7, 6]);
        RecordingCommands native = new();

        Assert.True(new FrameRecorder(native).Record(_commands, plan.Plan, objects.Context).IsSuccess);

        RecordingCommands.PushConstantsCall push = Assert.IsType<RecordingCommands.PushConstantsCall>(native.Calls[2]);
        Assert.Equal(new VkPipelineLayout(computeFirst ? 0x3101 : 0x3102), push.Layout);
    }

    [Fact]
    public void PushConstants_BeforeAnyPipeline_IsNativeWithNoCall()
    {
        using PlanBuilder plan = new();
        plan.Add(CommandKind.PushConstants, new PushConstantsCommand { Stages = ShaderStages.Compute, Size = 4 }, (ReadOnlySpan<byte>)[1, 2, 3, 4]);
        AssertFails(new FakeObjects(), plan, ComputeRecorder.NoPipeline);
    }

    // A size that isn't the trailing part's length (or no bytes at all) would make the driver read outside the record.
    [Theory]
    [InlineData(8, 4)]
    [InlineData(4, 8)]
    [InlineData(0, 0)]
    public void PushConstants_SizeOtherThanItsBytes_IsNativeWithNoCall(int size, int count)
    {
        FakeObjects objects = new();
        using PlanBuilder plan = new();
        plan.Add(CommandKind.SetPipeline, new SetPipelineCommand { Pipeline = objects.AddPipeline(true, 0x3002, 0x3102), IsCompute = true })
            .Add(CommandKind.PushConstants, new PushConstantsCommand { Stages = ShaderStages.Compute, Size = size }, (ReadOnlySpan<byte>)new byte[count]);
        AssertFails(objects, plan, ComputeRecorder.MalformedPushConstants, callsBefore: 1);
    }

    [Fact]
    public void PushConstants_UndefinedStages_Throws()
    {
        FakeObjects objects = new();
        using PlanBuilder plan = new();
        plan.Add(CommandKind.SetPipeline, new SetPipelineCommand { Pipeline = objects.AddPipeline(true, 0x3002, 0x3102), IsCompute = true })
            .Add(CommandKind.PushConstants, new PushConstantsCommand { Stages = (ShaderStages)8, Size = 4 }, (ReadOnlySpan<byte>)[1, 2, 3, 4]);
        RecordingCommands native = new();

        Assert.Throws<ArgumentOutOfRangeException>(() => new FrameRecorder(native).Record(_commands, plan.Plan, objects.Context));

        Assert.IsType<RecordingCommands.Pipeline>(Assert.Single(native.Calls));
    }

    // Two compute passes in a row: each dispatch is one call with its group counts, and neither pass begin nor end makes
    // a call of its own. A graphics pipeline bound between them leaves the compute one bound, as Vulkan keeps one per bind
    // point.
    [Fact]
    public void Dispatch_InTwoComputePasses_RecordsEachGroupCount()
    {
        FakeObjects objects = new();
        using PlanBuilder plan = new();
        plan.Add(CommandKind.SetPipeline, new SetPipelineCommand { Pipeline = objects.AddPipeline(true, 0x3002, 0x3102), IsCompute = true })
            .AddDefault(CommandKind.BeginComputePass).Add(CommandKind.Dispatch, new DispatchCommand { GroupCountX = 3, GroupCountY = 2, GroupCountZ = 5 }).AddDefault(CommandKind.EndComputePass)
            .Add(CommandKind.SetPipeline, new SetPipelineCommand { Pipeline = objects.AddPipeline(false, 0x3001, 0x3101) })
            .AddDefault(CommandKind.BeginComputePass).Add(CommandKind.Dispatch, new DispatchCommand { GroupCountX = 4, GroupCountY = 1, GroupCountZ = 7 }).AddDefault(CommandKind.EndComputePass);
        RecordingCommands native = new();

        Assert.True(new FrameRecorder(native).Record(_commands, plan.Plan, objects.Context).IsSuccess);

        Assert.Equal(
            [
                new RecordingCommands.Pipeline(_commands, VkPipelineBindPoint.Compute, new VkPipeline(0x3002)), new RecordingCommands.DispatchCall(_commands, 3, 2, 5),
                new RecordingCommands.Pipeline(_commands, VkPipelineBindPoint.Graphics, new VkPipeline(0x3001)), new RecordingCommands.DispatchCall(_commands, 4, 1, 7),
            ],
            native.Calls);
    }

    // Outside a compute pass, a dispatch is the internal error with no call: with no pass and no pipeline at all (the
    // pass is checked first), after a pass's end, and inside a render pass.
    [Theory]
    [InlineData("NoPassNoPipeline", 0)]
    [InlineData("AfterEnd", 1)]
    [InlineData("InRenderPass", 4)]
    public void Dispatch_OutsideComputePass_IsNativeWithNoCall(string where, int callsBefore)
    {
        FakeObjects objects = new();
        SetPipelineCommand compute = new() { Pipeline = objects.AddPipeline(true, 0x3002, 0x3102), IsCompute = true };
        using PlanBuilder plan = new();
        _ = where switch
        {
            "NoPassNoPipeline" => plan,
            "AfterEnd" => plan.Add(CommandKind.SetPipeline, compute).AddDefault(CommandKind.BeginComputePass).AddDefault(CommandKind.EndComputePass),
            _ => plan.Add(CommandKind.SetPipeline, compute).BeginPass([PassRecorderTests.Color(objects.AddView(8, 8).Id)]),
        };
        plan.Add(CommandKind.Dispatch, new DispatchCommand { GroupCountX = 1, GroupCountY = 1, GroupCountZ = 1 });
        AssertFails(objects, plan, ComputeRecorder.NoComputePass, callsBefore);
    }

    // In a compute pass, a dispatch before any compute pipeline (none at all, or only a graphics one) is the internal
    // error with no call: drivers crash on a dispatch with no compute pipeline bound.
    // A graphics pipeline record before the compute one (a render pass, then a compute pass, in one frame): the later
    // compute pipeline record still lets the dispatch through.
    [Fact]
    public void Dispatch_AfterGraphicsThenComputePipeline_Records()
    {
        FakeObjects objects = new();
        using PlanBuilder plan = new();
        plan.Add(CommandKind.SetPipeline, new SetPipelineCommand { Pipeline = objects.AddPipeline(false, 0x3001, 0x3101) })
            .Add(CommandKind.SetPipeline, new SetPipelineCommand { Pipeline = objects.AddPipeline(true, 0x3002, 0x3102), IsCompute = true })
            .AddDefault(CommandKind.BeginComputePass).Add(CommandKind.Dispatch, new DispatchCommand { GroupCountX = 2, GroupCountY = 3, GroupCountZ = 4 }).AddDefault(CommandKind.EndComputePass);
        RecordingCommands native = new();

        Result result = new FrameRecorder(native).Record(_commands, plan.Plan, objects.Context);

        Assert.True(result.IsSuccess, result.ToString());
        Assert.Equal(new RecordingCommands.DispatchCall(_commands, 2, 3, 4), Assert.Single(native.Calls.OfType<RecordingCommands.DispatchCall>()));
        Assert.Equal(3, native.Calls.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Dispatch_WithoutComputePipeline_IsNativeWithNoCall(bool graphicsPipeline)
    {
        FakeObjects objects = new();
        using PlanBuilder plan = new();
        if (graphicsPipeline)
        {
            plan.Add(CommandKind.SetPipeline, new SetPipelineCommand { Pipeline = objects.AddPipeline(false, 0x3001, 0x3101) });
        }

        plan.AddDefault(CommandKind.BeginComputePass).Add(CommandKind.Dispatch, new DispatchCommand { GroupCountX = 1, GroupCountY = 1, GroupCountZ = 1 });
        AssertFails(objects, plan, ComputeRecorder.NoComputePipeline, graphicsPipeline ? 1 : 0);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EndComputePass_OutsideComputePass_IsNative(bool afterAnEnd)
    {
        using PlanBuilder plan = new();
        if (afterAnEnd)
        {
            plan.AddDefault(CommandKind.BeginComputePass).AddDefault(CommandKind.EndComputePass);
        }

        plan.AddDefault(CommandKind.EndComputePass);
        AssertFails(new FakeObjects(), plan, ComputeRecorder.NoComputePass);
    }

    // The pass and the pipelines last for one Record call: the next call starts with neither.
    [Theory]
    [InlineData(CommandKind.Dispatch, ComputeRecorder.NoComputePass)]
    [InlineData(CommandKind.BeginComputePass, ComputeRecorder.NoComputePipeline)]
    [InlineData(CommandKind.PushConstants, ComputeRecorder.NoPipeline)]
    public void State_FromAnEarlierCall_IsNotKept(CommandKind second, string message)
    {
        FakeObjects objects = new();
        using PlanBuilder first = new();
        using PlanBuilder next = new();
        first.Add(CommandKind.SetPipeline, new SetPipelineCommand { Pipeline = objects.AddPipeline(true, 0x3002, 0x3102), IsCompute = true }).AddDefault(CommandKind.BeginComputePass);
        _ = second switch
        {
            CommandKind.PushConstants => next.Add(second, new PushConstantsCommand { Stages = ShaderStages.Compute, Size = 4 }, (ReadOnlySpan<byte>)[1, 2, 3, 4]),
            CommandKind.BeginComputePass => next.AddDefault(second).AddDefault(CommandKind.Dispatch),
            _ => next.AddDefault(second),
        };
        RecordingCommands native = new();
        FrameRecorder recorder = new(native);
        Assert.True(recorder.Record(_commands, first.Plan, objects.Context).IsSuccess);

        Result result = recorder.Record(_commands, next.Plan, objects.Context);

        Assert.Equal((ErrorKind.Native, message), (result.Error.Kind, result.Error.Message));
        Assert.Single(native.Calls);
    }

    // AC1: a compute pass through the recorder and the real seam runs dispatch.slang on a 3 x 2 x 2 grid: exactly those
    // twelve groups write their ids (x | y << 8 | z << 16, plus the top bit, at word 8 + x + 4y + 16z), and every other
    // group word stays zero. Validation is checked before the submit.
    [Fact]
    [Trait("Category", "Gpu")]
    public void Dispatch_WritesStorageBuffer()
    {
        OnEveryGpu(gpu =>
        {
            using ComputeScene scene = new(gpu);
            using PlanBuilder plan = Pass(scene, plan => plan.Add(CommandKind.Dispatch, new DispatchCommand { GroupCountX = 3, GroupCountY = 2, GroupCountZ = 2 }));
            FrameRecorder recorder = new(gpu.Core);

            uint[] words = scene.Run(commands => RecordClean(gpu, recorder, commands, plan, scene.Context));

            uint[] expected = new uint[ComputeScene.Words - 5];
            for (int z = 0; z < 2; z++)
            {
                for (int y = 0; y < 2; y++)
                {
                    for (int x = 0; x < 3; x++)
                    {
                        expected[3 + x + (4 * y) + (16 * z)] = 0x80000000u | (uint)x | ((uint)y << 8) | ((uint)z << 16);
                    }
                }
            }

            Assert.True(expected.AsSpan().SequenceEqual(words.AsSpan(5)), $"{gpu.Name}: words 5 on are {string.Join(", ", words.Skip(5).Select(w => $"0x{w:X}"))}");
        });
    }

    // AC2: the shader copies the 20 push-constant bytes it sees: a 20-byte push, then a 12-byte push at offset 8 that
    // ends on the last byte (0x5A, where the first push had 0xA5, so only the second push's last byte reads back as
    // 0x5A). The block holds the first push's bytes 0 to 7 and the second push's 12 bytes, byte
    // for byte, the last one included.
    [Fact]
    [Trait("Category", "Gpu")]
    public void PushConstants_ReachShaderExactly()
    {
        byte[] second = [0xB1, 0xB2, 0xB3, 0xB4, 0xB5, 0xB6, 0xB7, 0xB8, 0xB9, 0xBA, 0xBB, 0x5A];
        byte[] expected = [.. _bytes.AsSpan(0, 8), .. second];
        OnEveryGpu(gpu =>
        {
            using ComputeScene scene = new(gpu);
            using PlanBuilder plan = Pass(scene, plan => plan
                .Add(CommandKind.PushConstants, new PushConstantsCommand { Stages = ShaderStages.Compute, Offset = 8, Size = second.Length }, (ReadOnlySpan<byte>)second)
                .Add(CommandKind.Dispatch, new DispatchCommand { GroupCountX = 1, GroupCountY = 1, GroupCountZ = 1 }));
            FrameRecorder recorder = new(gpu.Core);

            uint[] words = scene.Run(commands => RecordClean(gpu, recorder, commands, plan, scene.Context));

            byte[] seen = MemoryMarshal.AsBytes(words.AsSpan(0, 5)).ToArray();
            Assert.True(expected.AsSpan().SequenceEqual(seen), $"{gpu.Name}: the shader saw {Convert.ToHexString(seen)}, expected {Convert.ToHexString(expected)}");
        });
    }

    // AC4: 1,000 frames of a labelled compute pass with a push and a dispatch, then a debug group, through the real seam
    // with labels on. The two warm-up frames are the measured frame once per slot (the JIT, the slots' first use).
    [Fact]
    [Trait("Category", "Gpu")]
    public void Record_DoesNotAllocate()
    {
        OnEveryGpu(gpu =>
        {
            using ComputeScene scene = new(gpu);
            DebugLabel label = GraphicsInternals.AddLabel(scene.Objects, 1, "Dispatch ü");
            using PlanBuilder plan = Pass(scene, plan => plan.Add(CommandKind.Dispatch, new DispatchCommand { GroupCountX = 3, GroupCountY = 2, GroupCountZ = 2 }), label)
                .Add(CommandKind.PushDebugGroup, new DebugGroupCommand { Label = label }).Add(CommandKind.PopDebugGroup, new DebugGroupCommand { Label = label });
            FrameRecorder recorder = new(gpu.Core);
            Assert.True(recorder.Labels, gpu.Name);
            FramePlan frame = plan.Plan;
            RecorderContext context = scene.Context;
            bool ok = true;
            long start = 0;
            for (int i = 0; i < 1_002; i++)
            {
                if (i == 2)
                {
                    start = GC.GetAllocatedBytesForCurrentThread();
                }

                int slot = i % 2;
                ok &= scene.Slots.Wait(slot, Timeout).IsSuccess;
                ok &= scene.Slots.Begin(slot).IsSuccess;
                Result<CommandBuffer> commands = scene.Slots.BeginRecording(slot);
                ok &= commands.IsSuccess;
                VkCommandBuffer handle = commands.IsSuccess ? commands.Value.Handle : default;
                scene.Prepare(handle);
                ok &= recorder.Record(handle, frame, context).IsSuccess;
                ok &= scene.Slots.Submit(slot, [], []).IsSuccess;
            }

            long allocated = GC.GetAllocatedBytesForCurrentThread() - start;
            Assert.True(ok, $"{gpu.Name}: a frame failed");
            Assert.True(allocated == 0, $"{gpu.Name}: 1,000 frames allocated {allocated} bytes");
        });
    }

    // The scene's pipeline and bind group, then a compute pass with the 20-byte push and the caller's records.
    private static PlanBuilder Pass(ComputeScene scene, Func<PlanBuilder, PlanBuilder> records, DebugLabel label = default)
    {
        PlanBuilder plan = new();
        plan.Add(CommandKind.SetPipeline, new SetPipelineCommand { Pipeline = scene.Pipeline, IsCompute = true })
            .Add(CommandKind.SetBindGroup, new SetBindGroupCommand { Index = 0, BindGroup = scene.BindGroup })
            .Add(CommandKind.BeginComputePass, new BeginComputePassCommand { Label = label, TimestampQueryIndex = -1 })
            .Add(CommandKind.PushConstants, new PushConstantsCommand { Stages = ShaderStages.Compute, Size = _bytes.Length }, (ReadOnlySpan<byte>)_bytes);
        return records(plan).Add(CommandKind.EndComputePass, new EndPassCommand { TimestampQueryIndex = -1 });
    }

    private static void AssertFails(FakeObjects objects, PlanBuilder plan, string message, int callsBefore = 0)
    {
        RecordingCommands native = new();

        Result result = new FrameRecorder(native).Record(_commands, plan.Plan, objects.Context);

        Assert.Equal((ErrorKind.Native, message), (result.Error.Kind, result.Error.Message));
        Assert.Equal(callsBefore, native.Calls.Count);
    }

    // Records a plan and checks validation reported nothing while recording, before the submit.
    private void RecordClean(Gpu gpu, FrameRecorder recorder, VkCommandBuffer commands, PlanBuilder plan, in RecorderContext context)
    {
        (long Errors, long Warnings) counts = (fixture.Instance.ValidationErrors, fixture.Instance.ValidationWarnings);
        Assert.True(recorder.Record(commands, plan.Plan, context).IsSuccess);
        Assert.True(counts == (fixture.Instance.ValidationErrors, fixture.Instance.ValidationWarnings), $"{gpu.Name}: {string.Join(" | ", fixture.Sink.Entries.TakeLast(2))}");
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
