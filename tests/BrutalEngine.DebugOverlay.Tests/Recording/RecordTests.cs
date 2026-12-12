using System;
using System.Linq;
using Brutal.Numerics;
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
    [InlineData(0, 600)]
    [InlineData(800, 0)]
    public void MinimisedBeginFrame_RestoredBeforeRecord_DrawsNothing(int width, int height)
    {
        using var rig = new RecordRig();
        OverlayTarget target = rig.Target();
        rig.Layout(RecordRig.Windows(1));
        Assert.Equal(1, rig.Record(target).Count(CommandKind.BeginRenderPass));

        // The minimised BeginFrame starts no ImGui frame, so the recorded frame's draw data stays valid; the window is
        // restored before Record, but no frame was laid out since that BeginFrame.
        rig.Host.FakeWindow.ChangePixelSize(new WindowSize(width, height));
        rig.Layout();
        rig.Host.FakeWindow.ChangePixelSize(new WindowSize(800, 600));

        RecordRig.Recorded stale = rig.Record(target);

        Assert.NotNull(rig.Read());
        Assert.Equal(default, stale.Stats);
        Assert.DoesNotContain(stale.Commands, c => c.Kind is CommandKind.BeginRenderPass or CommandKind.SetVertexBuffer or CommandKind.DrawIndexed);
        rig.Layout(RecordRig.Windows(1));
        Assert.Equal(1, rig.Record(target).Count(CommandKind.BeginRenderPass));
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

    [Theory]
    [InlineData("hidden")]
    [InlineData("minimised")]
    public void InvalidTarget_WhenNothingIsDrawn_StillThrows(string state)
    {
        using var rig = new RecordRig();
        rig.Layout(RecordRig.Windows(1));
        if (state == "hidden")
        {
            rig.Overlay.SetVisible(false);
        }
        else
        {
            rig.Host.FakeWindow.ChangePixelSize(new WindowSize(0, 600));
        }

        rig.Layout();
        var target = new OverlayTarget(default, 0, 600, TextureFormat.Rgba8Unorm);

        // Both conditions hold: the target check comes before the early returns.
        RecordRig.Command[] commands = rig.Frame(list =>
        {
            ArgumentOutOfRangeException e = Assert.Throws<ArgumentOutOfRangeException>(() => rig.Overlay.Record(list, target));
            Assert.Equal("target", e.ParamName);
            Assert.Contains("OverlayTarget.Width", e.Message, StringComparison.Ordinal);
        });

        Assert.DoesNotContain(commands, c => c.Kind == CommandKind.BeginRenderPass);
    }

    [Fact]
    public void EmptyFrame_RecordsNoPass()
    {
        using var rig = new RecordRig();
        OverlayTarget target = rig.Target();
        rig.Layout();
        Assert.Equal(0, rig.Read()!.TotalVtxCount);

        RecordRig.Recorded recorded = rig.Record(target);

        // The pipeline and the atlas are still made, but nothing is drawn (an allocation of 0 bytes would throw).
        Assert.Equal(new OverlayRecordStats(0, 0, 0, 1, 0, 0, 1), recorded.Stats);
        Assert.DoesNotContain(recorded.Commands, c => c.Kind is CommandKind.BeginRenderPass or CommandKind.SetVertexBuffer or CommandKind.DrawIndexed);
    }

    [Theory]
    [InlineData("no vertices")]
    [InlineData("no indices")]
    public void EmptyGeometry_RecordsNoPass(string which)
    {
        using var rig = new RecordRig();
        OverlayTarget target = rig.Target();
        rig.Layout(RecordRig.Windows(1));
        rig.Change(data =>
        {
            if (which == "no vertices")
            {
                data.TotalVtxCount = 0;
            }
            else
            {
                data.TotalIdxCount = 0;
            }
        });

        RecordRig.Recorded recorded = rig.Record(target);

        Assert.Equal(new OverlayRecordStats(0, 0, 0, 1, 0, 0, 1), recorded.Stats);
        Assert.DoesNotContain(recorded.Commands, c => c.Kind is CommandKind.BeginRenderPass or CommandKind.SetVertexBuffer or CommandKind.DrawIndexed);
    }

    [Fact]
    public void Pass_LoadsAndStoresTargetWithLabel()
    {
        using var rig = new RecordRig();
        OverlayTarget target = rig.Target(TextureFormat.Rgba8Unorm, 1024, 512);
        rig.Layout(RecordRig.Windows(2));

        RecordRig.Recorded recorded = rig.Record(target);

        // One pass with one colour attachment, the target's view loaded and stored, named "DebugOverlay".
        BeginRenderPassCommand pass = Assert.Single(recorded.Of<BeginRenderPassCommand>(CommandKind.BeginRenderPass));
        Assert.Equal((1, false), (pass.ColorCount, pass.HasDepth));
        Assert.Equal(rig.Device.CreateDebugLabel("DebugOverlay"), pass.Label);
        AttachmentCommand attachment = Assert.Single(recorded.Commands.Single(c => c.Kind == CommandKind.BeginRenderPass).Attachments);
        Assert.Equal((rig.Backend.LastFake.Objects.GetId(target.View), LoadOp.Load, StoreOp.Store), (attachment.View, attachment.Load, attachment.Store));
        Assert.Equal(1, recorded.Count(CommandKind.EndRenderPass));

        // The viewport is the 1280 x 720 display, not the target, and one pipeline draws (the pass refuses one of another
        // format).
        Assert.Equal(new Viewport(0, 0, 1280, 720), Assert.Single(recorded.Of<Viewport>(CommandKind.SetViewport)));
        Assert.Single(recorded.Of<SetPipelineCommand>(CommandKind.SetPipeline));
        Assert.True(recorded.Stats.Vertices > 0);
    }

    [Fact]
    public void Record_TargetSmallerThanWindow_ViewportCoversDisplay()
    {
        using var rig = new RecordRig();
        rig.Host.FakeWindow.ChangePixelSize(new WindowSize(960, 440));
        OverlayTarget target = rig.Target(TextureFormat.Rgba8Unorm, 600, 300);
        rig.Layout(RecordRig.Windows(2));

        RecordRig.Recorded recorded = rig.Record(target);

        // The projection maps the whole display onto the viewport, so a viewport of the display's size draws the panels at
        // 1:1; the target only cuts them.
        Assert.Equal(new Viewport(0, 0, 960, 440), Assert.Single(recorded.Of<Viewport>(CommandKind.SetViewport)));
    }

    [Theory]
    [InlineData("window display scale 2")]
    [InlineData("draw data scale 2 by 3, display offset")]
    public void Record_FramebufferScale_ViewportScaled(string row)
    {
        using var rig = new RecordRig();
        OverlayTarget target = rig.Target(TextureFormat.Rgba8Unorm, 640, 480);
        Viewport expected;
        if (row == "window display scale 2")
        {
            // A 480 x 220 display at a framebuffer scale of 2.
            rig.Host.FakeWindow.ChangePixelSize(new WindowSize(960, 440));
            rig.Host.FakeWindow.ChangeDisplayScale(2f);
            rig.Layout(RecordRig.Windows(1));
            Assert.Equal((new float2(480, 220), new float2(2, 2)), (rig.Read()!.DisplaySize, rig.Read()!.FramebufferScale));
            expected = new Viewport(0, 0, 960, 440);
        }
        else
        {
            // Different scales per axis catch swapped axes; the display's position moves the projection, not the viewport.
            rig.Layout(RecordRig.Windows(1));
            rig.Change(data =>
            {
                data.DisplayPos = new float2(5, 8);
                data.DisplaySize = new float2(300, 100);
                data.FramebufferScale = new float2(2, 3);
            });
            expected = new Viewport(0, 0, 600, 300);
        }

        RecordRig.Recorded recorded = rig.Record(target);

        Assert.Equal(expected, Assert.Single(recorded.Of<Viewport>(CommandKind.SetViewport)));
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
