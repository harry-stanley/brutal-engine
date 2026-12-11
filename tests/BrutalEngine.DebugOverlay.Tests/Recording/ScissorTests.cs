using System.Linq;
using Brutal.Numerics;
using BrutalEngine.Graphics;
using BrutalEngine.Graphics.Backend;
using Xunit;

namespace BrutalEngine.DebugOverlay.Tests.Recording;

/// <summary>
/// <c>Record</c>'s scissors (docs/design/debug-overlay.md section 4, "Draw data", step 3) on a 640 x 480 target, smaller
/// than the 800 x 600 display, so clamping to the display instead of the target shows.
/// </summary>
public sealed class ScissorTests
{
    // Each row: the draw data's DisplayPos and FramebufferScale, every command's clip rectangle (x1, y1, x2, y2), and the
    // scissor expected: (ClipRect - DisplayPos) x FramebufferScale, clamped to the target, floor and ceiling; null: skipped.
    public static TheoryData<string, float[], float[], float[], int[]?> Rows() => new()
    {
        { "scale 1", [0, 0], [1, 1], [10, 20, 110, 70], [10, 20, 100, 50] },
        { "scale 2", [5, 8], [2, 2], [10, 20, 110, 70], [10, 24, 200, 100] },
        { "scale 2 by 3", [5, 8], [2, 3], [10, 20, 110, 70], [10, 36, 200, 150] },
        { "partly outside, top left", [0, 0], [1, 1], [-10, -20, 50, 700], [0, 0, 50, 480] },
        { "partly outside, bottom right", [0, 0], [1, 1], [600, 400, 900, 650], [600, 400, 40, 80] },
        { "fully outside, right", [0, 0], [1, 1], [650, 10, 700, 50], null },
        { "fully outside, below", [0, 0], [1, 1], [10, 490, 50, 550], null },
        { "fully outside, above", [0, 0], [1, 1], [10, -50, 50, -10], null },
        { "zero width", [0, 0], [1, 1], [10, 10, 10, 50], null },
        { "zero height", [0, 0], [1, 1], [10, 10, 50, 10], null },
        { "fractional edges", [0, 0], [1, 1], [10.25f, 20.75f, 30.5f, 40.1f], [10, 20, 21, 21] },
        { "scale 2, partly outside", [0, 0], [2, 2], [300, 200, 400, 300], [600, 400, 40, 80] },
        { "scale 2, partly outside, display offset", [5, 8], [2, 2], [300, 200, 400, 300], [590, 384, 50, 96] },
        { "scale 2, fractional edges", [0, 0], [2, 2], [10.25f, 20.75f, 30.3f, 40.1f], [20, 41, 41, 40] },
    };

    [Theory]
    [MemberData(nameof(Rows))]
    public void Scissor_ProjectsAndClamps(string row, float[] position, float[] scale, float[] clip, int[]? expected)
    {
        _ = row;
        using var rig = new RecordRig();
        OverlayTarget target = rig.Target(TextureFormat.Rgba8Unorm, 640, 480);
        rig.Layout(RecordRig.Windows(1));
        rig.Change(data =>
        {
            data.DisplayPos = new float2(position[0], position[1]);
            data.FramebufferScale = new float2(scale[0], scale[1]);
        });
        rig.ChangeCommands((_, _, cmd) => cmd.ClipRect = new float4(clip[0], clip[1], clip[2], clip[3]));
        int commands = rig.Read()!.AllCommands.Length;

        RecordRig.Recorded recorded = rig.Record(target);

        ScissorRect[] scissors = recorded.Of<ScissorRect>(CommandKind.SetScissor);
        if (expected is null)
        {
            // A skipped command sets no scissor or bind group and draws nothing.
            Assert.Empty(scissors);
            Assert.Equal(0, recorded.Count(CommandKind.SetBindGroup));
            Assert.Equal((0, 0), (recorded.Count(CommandKind.DrawIndexed), recorded.Stats.DrawCalls));
            return;
        }

        var rect = new ScissorRect(expected[0], expected[1], expected[2], expected[3]);
        Assert.Equal(Enumerable.Repeat(rect, commands), scissors);
        Assert.Equal(commands, recorded.Count(CommandKind.DrawIndexed));
    }
}
