using System;
using System.Runtime.InteropServices;
using Brutal.Numerics;
using BrutalEngine.Graphics;
using BrutalEngine.Graphics.Backend;
using Xunit;

namespace BrutalEngine.DebugOverlay.Tests.Recording;

/// <summary>
/// <c>Record</c>'s push constants (docs/design/debug-overlay.md section 4, "Projection" and "Pipelines and the shader"):
/// <c>Scale</c>, <c>Translate</c>, <c>DecodeSrgb</c> and 4 reserved bytes.
/// </summary>
public sealed class ProjectionTests
{
    [Fact]
    public void PushConstants_AreYUp()
    {
        using var rig = new RecordRig();
        OverlayTarget target = rig.Target();
        rig.Layout(RecordRig.Windows(1));
        rig.Change(data =>
        {
            data.DisplayPos = new float2(10f, 20f);
            data.DisplaySize = new float2(400f, 300f);
        });

        RecordRig.Recorded recorded = rig.Record(target);

        RecordRig.Command push = Assert.Single(recorded.Commands, c => c.Kind == CommandKind.PushConstants);
        var header = (PushConstantsCommand)push.Payload!;
        Assert.Equal((ShaderStages.Vertex, 0, 24), (header.Stages, header.Offset, header.Size));
        float[] constants = MemoryMarshal.Cast<byte, float>(push.Bytes.AsSpan(0, 16)).ToArray();
        Assert.Equal(0u, BitConverter.ToUInt32(push.Bytes, 20));

        // clip = pos x Scale + Translate: ImGui's top left (DisplayPos) is clip space's top left, (-1, 1), as clip space
        // is y-up; its bottom right (DisplayPos + DisplaySize) is (1, -1), and the centre is the origin.
        (float X, float Y) Clip(float x, float y) => ((x * constants[0]) + constants[2], (y * constants[1]) + constants[3]);
        AssertNear((-1f, 1f), Clip(10f, 20f));
        AssertNear((1f, -1f), Clip(410f, 320f));
        AssertNear((0f, 0f), Clip(210f, 170f));
        Assert.Equal((2f / 400f, -2f / 300f), (constants[0], constants[1]));
    }

    [Theory]
    [InlineData(TextureFormat.Rgba8Unorm, 0u)]
    [InlineData(TextureFormat.Rgba8UnormSrgb, 1u)]
    [InlineData(TextureFormat.Bgra8Unorm, 0u)]
    [InlineData(TextureFormat.Bgra8UnormSrgb, 1u)]
    [InlineData(TextureFormat.Rgba16Float, 0u)]
    public void DecodeSrgb_FollowsTargetFormat(TextureFormat format, uint decode)
    {
        using var rig = new RecordRig();
        OverlayTarget target = rig.Target(format);
        rig.Layout(RecordRig.Windows(1));

        RecordRig.Recorded recorded = rig.Record(target);

        RecordRig.Command push = Assert.Single(recorded.Commands, c => c.Kind == CommandKind.PushConstants);
        Assert.Equal(decode, BitConverter.ToUInt32(push.Bytes, 16));
        Assert.Equal(1, recorded.Stats.PipelinesCreated);
    }

    private static void AssertNear((float X, float Y) expected, (float X, float Y) actual)
    {
        Assert.Equal(expected.X, actual.X, 1e-5f);
        Assert.Equal(expected.Y, actual.Y, 1e-5f);
    }
}
