using System;
using System.Collections.Generic;
using System.Drawing;
using BrutalEngine.Graphics.Conformance.Shaders;
using BrutalEngine.TestUtilities;
using Xunit;

namespace BrutalEngine.Graphics.Conformance.Passes;

/// <summary>
/// The golden images of the Passes and pipelines category (docs/design/graphics.md section 15, docs/05 "Golden
/// image"): frames rendered through <see cref="GraphicsDevice"/> compared with references produced on lavapipe.
/// </summary>
/// <remarks>
/// Each test renders on every adapter the backend accepts: a CPU adapter (lavapipe, the driver that produced the
/// references) is compared with <see cref="ImageDiff.Default"/>, any other (a real GPU) with
/// <see cref="ImageDiff.RealGpu"/>. A failure writes expected, actual and diff images into
/// <c>golden-diffs/&lt;test&gt;-&lt;adapter index&gt;</c> in the output directory, which CI uploads. To refresh a
/// reference on purpose, render it on lavapipe and copy that run's <c>actual.png</c> into <c>Golden/</c>.
/// </remarks>
[Trait("Category", "Gpu")]
public sealed class GoldenTests(ITestOutputHelper output)
{
    // One triangle with a red, a green and a blue corner, no two edges axis-aligned or symmetric, so a flipped, mirrored
    // or rotated frame and a wrong interpolation all change many pixels; on a dark blue clear.
    [Fact]
    public void Triangle_MatchesReference() => ConformanceFixture.Run(fixture =>
    {
        byte[] reference = Png.Decode(ConformanceShaders.Load("Golden/triangle.png"), out Size size);
        Assert.Equal(PassKit.Size, size);
        var failures = new List<string>();
        int compared = 0;
        foreach (GraphicsAdapterInfo adapter in fixture.EnumerateAdapters(fixture.Options))
        {
            if (adapter.RejectionReasons.Count != 0)
            {
                continue;
            }

            GraphicsDevice device = fixture.CreateDevice(fixture.Options with { Adapter = AdapterSelection.ByIndex(adapter.Index) }).Value;
            byte[] actual = RenderTriangle(device);
            ImageDiff tolerance = adapter.Type == AdapterType.Cpu ? ImageDiff.Default : ImageDiff.RealGpu;
            ImageDiffResult result = tolerance.Compare(size, reference, actual);
            output.WriteLine($"adapter {adapter.Index} '{adapter.Name}' ({adapter.Type}): {result}");
            string? written = result.WriteImagesOnFailure($"{nameof(GoldenTests)}.{nameof(Triangle_MatchesReference)}-{adapter.Index}");
            if (written is not null)
            {
                failures.Add($"adapter {adapter.Index} '{adapter.Name}': {result}; images in {written}");
            }

            compared++;
            fixture.Close(device);
        }

        Assert.True(compared > 0, "No adapter was accepted.");
        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    });

    private static byte[] RenderTriangle(GraphicsDevice device)
    {
        using var kit = new PassKit(device);
        GraphicsPipelineHandle pipeline = kit.Pipeline(new[] { PassKit.Standard });
        float[] vertices =
        [
            -0.8f, -0.8f, 0, 1, 0, 0, 1,
            0.8f, -0.55f, 0, 0, 1, 0, 1,
            -0.25f, 0.85f, 0, 0, 0, 1, 1,
        ];
        BufferHandle buffer = kit.Vertices<float>(vertices);
        Assert.Equal(FrameStatus.Ready, device.BeginFrame(out CommandList commands));
        RenderPassEncoder pass = kit.Begin(commands, LoadOp.Clear, new ColorValue(0.05f, 0.05f, 0.2f, 1));
        pass.SetPipeline(pipeline);
        pass.SetVertexBuffer(0, buffer);
        pass.Draw(new DrawArguments(3));
        pass.End();
        kit.CopyTarget(commands);
        Assert.Equal(FrameStatus.Ready, device.SubmitFrame(commands));
        return kit.ReadTarget();
    }
}
