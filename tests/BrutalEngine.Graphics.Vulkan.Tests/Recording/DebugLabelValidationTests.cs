using System;
using System.Linq;
using BrutalEngine.Graphics.Backend;
using BrutalEngine.Graphics.Vulkan.Recording;
using BrutalEngine.Graphics.Vulkan.Tests.Resources;
using Xunit;
using Gpu = BrutalEngine.Graphics.Vulkan.Tests.Resources.GpuResourceFixture.Gpu;

namespace BrutalEngine.Graphics.Vulkan.Tests.Recording;

/// <summary>
/// The recorder's end label observed through a deliberate validation error, in a class of its own: the layer checks label
/// balance per queue at each submit, and in a local run (layer 1.4.363) later unmatched end labels on a queue went
/// unreported after this row's report, which hid what the validation-clean row of <see cref="DebugGroupRecorderTests"/>
/// observes while they shared a device.
/// </summary>
public sealed class DebugLabelValidationTests(GpuResourceFixture fixture) : IClassFixture<GpuResourceFixture>
{
    // The real end label observed through the driver: a group pushed and popped through the recorder (labels on, as the
    // device says), then one more end label with the raw call. Only a group whose end label the recorder recorded leaves
    // that raw end with no label open, which validation reports.
    [Fact]
    [Trait("Category", "Gpu")]
    public unsafe void Labels_GroupThenRawEnd_IsReportedAsUnmatched()
    {
        foreach (Gpu gpu in fixture.Gpus)
        {
            using ComputeScene scene = new(gpu);
            DebugLabel frame = GraphicsInternals.AddLabel(scene.Objects, 1, "Frame");
            using PlanBuilder plan = new();
            plan.Add(CommandKind.PushDebugGroup, new DebugGroupCommand { Label = frame }).Add(CommandKind.PopDebugGroup, new DebugGroupCommand { Label = frame });
            FrameRecorder recorder = new(gpu.Core);
            (long Errors, long Warnings) counts = (fixture.Instance.ValidationErrors, fixture.Instance.ValidationWarnings);
            int entries = fixture.Sink.Entries.Count;

            _ = scene.Run(commands =>
            {
                Assert.True(recorder.Record(commands, plan.Plan, scene.Context).IsSuccess);
                Assert.True(counts == (fixture.Instance.ValidationErrors, fixture.Instance.ValidationWarnings), $"{gpu.Name}: {string.Join(" | ", fixture.Sink.Entries.Skip(entries))}");
                gpu.Core.Device.PInvoke.vkCmdEndDebugUtilsLabelEXT.Invoke(commands);
            });

            Assert.True(fixture.Instance.ValidationErrors > counts.Errors, $"{gpu.Name}: the raw end label wasn't reported, so the recorder's end label didn't close the group");
            Assert.Contains(fixture.Sink.Entries.Skip(entries), e => e.Message.Contains("vkCmdEndDebugUtilsLabelEXT", StringComparison.Ordinal));
        }
    }
}
