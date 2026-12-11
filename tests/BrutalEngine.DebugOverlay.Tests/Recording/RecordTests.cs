using System;
using System.Linq;
using BrutalEngine.Graphics;
using BrutalEngine.Graphics.Backend;
using BrutalEngine.Platform;
using BrutalEngine.TestUtilities;
using Xunit;

namespace BrutalEngine.DebugOverlay.Tests.Recording;

/// <summary><c>Record</c>'s checks, early returns and pass (docs/design/debug-overlay.md section 4, "Draw data").</summary>
public sealed class RecordTests
{
    // Each early-return row lays a frame out on a fresh overlay, so recording it would make the pipeline and the atlas:
    // the row asserts neither is made and nothing is recorded, then that the next laid-out frame makes both.
    [Fact]
    public void Hidden_DrawsNothing()
    {
        using var rig = new RecordRig();
        OverlayTarget target = rig.Target();
        rig.Layout(RecordRig.Windows(1));
        rig.Overlay.SetVisible(false);
        rig.Layout();

        RecordRig.Recorded hidden = rig.Record(target);

        // The draw data rendered before the hide is still there to draw, but a hidden overlay records nothing.
        Assert.NotNull(rig.Read());
        AssertNothing(rig, hidden);
        rig.Overlay.SetVisible(true);
        AssertNextFrameRecords(rig, target);
    }

    [Theory]
    [InlineData(0, 600)]
    [InlineData(800, 0)]
    public void Minimised_DrawsNothing(int width, int height)
    {
        using var rig = new RecordRig();
        OverlayTarget target = rig.Target();
        rig.Layout(RecordRig.Windows(1));
        rig.Host.FakeWindow.ChangePixelSize(new WindowSize(width, height));
        rig.Layout();

        RecordRig.Recorded minimised = rig.Record(target);

        Assert.NotNull(rig.Read());
        AssertNothing(rig, minimised);
        rig.Host.FakeWindow.ChangePixelSize(new WindowSize(800, 600));
        AssertNextFrameRecords(rig, target);
    }

    [Theory]
    [InlineData("before any frame")]
    [InlineData("frame begun, not finished")]
    public void WithoutLaidOutFrame_DrawsNothing(string when)
    {
        using var rig = new RecordRig();
        OverlayTarget target = rig.Target();
        if (when != "before any frame")
        {
            // A finished frame, then a new one begun: ImGui's NewFrame invalidates the finished frame's draw data.
            rig.Layout(RecordRig.Windows(1));
            rig.Host.Frame(rig.Overlay);
            OverlayFixture.Draw(rig.Overlay, RecordRig.Windows(2));
        }

        RecordRig.Recorded recorded = rig.Record(target);

        AssertNothing(rig, recorded);
        AssertNextFrameRecords(rig, target);
    }

    public static TheoryData<int, int, TextureFormat, string?> Targets()
    {
        var rows = new TheoryData<int, int, TextureFormat, string?>
        {
            { 0, 600, TextureFormat.Rgba8Unorm, "OverlayTarget.Width" },
            { -1, 600, TextureFormat.Rgba8Unorm, "OverlayTarget.Width" },
            { int.MinValue, 600, TextureFormat.Rgba8Unorm, "OverlayTarget.Width" },
            { 800, 0, TextureFormat.Rgba8Unorm, "OverlayTarget.Height" },
            { 800, -1, TextureFormat.Rgba8Unorm, "OverlayTarget.Height" },
            { 800, int.MinValue, TextureFormat.Rgba8Unorm, "OverlayTarget.Height" },
            { 800, 600, TextureFormat.Undefined, "OverlayTarget.Format" },
            { 800, 600, (TextureFormat)(-1), "OverlayTarget.Format" },
            { 800, 600, (TextureFormat)int.MinValue, "OverlayTarget.Format" },
            { 800, 600, TextureFormat.Depth32Float + 1, "OverlayTarget.Format" },
            { 1, 1, TextureFormat.Rgba8Unorm, null },
            { int.MaxValue, int.MaxValue, TextureFormat.Rgba8Unorm, null },
        };
        foreach (TextureFormat format in Enum.GetValues<TextureFormat>().Where(f => f != TextureFormat.Undefined))
        {
            rows.Add(800, 600, format, null);
        }

        return rows;
    }

    [Theory]
    [MemberData(nameof(Targets))]
    public void InvalidTarget_Throws(int width, int height, TextureFormat format, string? member)
    {
        using var rig = new RecordRig();
        var target = new OverlayTarget(default, width, height, format);

        RecordRig.Command[] commands = rig.Frame(list =>
        {
            if (member is null)
            {
                // Accepted: with no laid-out frame there is nothing to draw.
                Assert.Equal(default, rig.Overlay.Record(list, target).Value);
                return;
            }

            ArgumentOutOfRangeException e = Assert.Throws<ArgumentOutOfRangeException>(() => rig.Overlay.Record(list, target));
            Assert.Equal("target", e.ParamName);
            Assert.Contains(member, e.Message, StringComparison.Ordinal);
        });

        Assert.DoesNotContain(commands, c => c.Kind == CommandKind.BeginRenderPass);
    }

    [Fact]
    public void InvalidTarget_WithLaidOutFrame_ThrowsBeforeAnyStep()
    {
        using var rig = new RecordRig();
        rig.Layout(RecordRig.Windows(1));
        int textures = rig.Backend.Textures.Count;
        var target = new OverlayTarget(default, 800, 0, TextureFormat.Rgba8Unorm);

        RecordRig.Command[] commands = rig.Frame(list => Assert.Throws<ArgumentOutOfRangeException>(() => rig.Overlay.Record(list, target)));

        // Neither the pipeline nor the atlas was created, and nothing was recorded.
        Assert.DoesNotContain(commands, c => c.Kind is CommandKind.BeginRenderPass or CommandKind.DrawIndexed);
        Assert.Equal(textures, rig.Backend.Textures.Count);
        Assert.DoesNotContain(rig.Backend.LastFake.Calls, c => c.Operation == FakeBackendOperation.CreateGraphicsPipeline);
    }

    // Default stats, no pipeline or texture made (the target is the only texture), and no pass or draw recorded.
    private static void AssertNothing(RecordRig rig, RecordRig.Recorded recorded)
    {
        Assert.Equal(default, recorded.Stats);
        Assert.Single(rig.Backend.Textures);
        Assert.DoesNotContain(rig.Backend.LastFake.Calls, c => c.Operation == FakeBackendOperation.CreateGraphicsPipeline);
        Assert.DoesNotContain(recorded.Commands, c => c.Kind is CommandKind.BeginRenderPass or CommandKind.DrawIndexed or CommandKind.SetVertexBuffer);
    }

    private static void AssertNextFrameRecords(RecordRig rig, in OverlayTarget target)
    {
        rig.Layout(RecordRig.Windows(1));
        OverlayRecordStats stats = rig.Record(target).Stats;
        Assert.Equal((1, 1), (stats.TexturesCreated, stats.PipelinesCreated));
    }
}
