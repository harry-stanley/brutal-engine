using System;
using System.Linq;
using Brutal.ImGuiApi;
using BrutalEngine.Core;
using BrutalEngine.Graphics;
using BrutalEngine.Graphics.Backend;
using BrutalEngine.TestUtilities;
using Xunit;

namespace BrutalEngine.DebugOverlay.Tests.Recording;

/// <summary><c>Record</c>'s failures (docs/design/debug-overlay.md section 4, "Draw data" and "Pipelines and the shader").</summary>
public sealed class RecordFailureTests
{
    [Theory]
    [InlineData("vertices")]
    [InlineData("indices")]
    public void TransientFailure_ReturnsErrorWithoutDraws(string failing)
    {
        using var rig = new RecordRig();
        OverlayTarget target = rig.Target();

        // Two warm frames give both frame slots their ring and make the atlas and the pipeline.
        for (int i = 0; i < 2; i++)
        {
            rig.Layout(RecordRig.Windows(1));
            _ = rig.Record(target).Stats;
        }

        // The failing allocation overflows the ring, and its dedicated block can't be created; the vertices come first,
        // so when the indices fail the vertex allocation has succeeded.
        rig.Layout(RecordRig.Windows(1));
        rig.Change(data =>
        {
            if (failing == "vertices")
            {
                data.TotalVtxCount += RecordRig.RingBytes / 20;
            }
            else
            {
                data.TotalIdxCount += RecordRig.RingBytes / 2;
            }
        });
        var injected = new EngineError(ErrorKind.OutOfMemory, "scripted block failure", -2);
        rig.Script.FailNext(FakeBackendOperation.CreateBuffer, injected);
        int buffers = rig.Backend.LastFake.Calls.Count(c => c.Operation == FakeBackendOperation.CreateBuffer);

        RecordRig.Recorded failed = rig.Record(target);

        Assert.Equal(injected, failed.Result.Error);
        Assert.Equal(buffers + 1, rig.Backend.LastFake.Calls.Count(c => c.Operation == FakeBackendOperation.CreateBuffer));
        Assert.DoesNotContain(failed.Commands, c => c.Kind is CommandKind.BeginRenderPass or CommandKind.SetVertexBuffer or CommandKind.DrawIndexed);

        // The next frame records its pass again.
        rig.Layout(RecordRig.Windows(1));
        Assert.Equal(1, rig.Record(target).Count(CommandKind.BeginRenderPass));
    }

    [Fact]
    public void TextureFailure_ReturnsErrorWithoutDraws()
    {
        using var rig = new RecordRig();
        OverlayTarget target = rig.Target();
        rig.Layout(RecordRig.Windows(1));
        var injected = new EngineError(ErrorKind.OutOfMemory, "scripted texture failure", -2);
        rig.Script.FailNext(FakeBackendOperation.CreateTexture, injected);

        RecordRig.Recorded failed = rig.Record(target);

        // The draws would read the atlas, which doesn't exist: the texture step's error comes back unchanged.
        Assert.Equal(injected, failed.Result.Error);
        Assert.False(rig.Device.IsLost);
        Assert.DoesNotContain(failed.Commands, c => c.Kind is CommandKind.BeginRenderPass or CommandKind.SetVertexBuffer or CommandKind.DrawIndexed);
    }

    [Fact]
    public void UnsupportedFormat_ReturnsUnsupported()
    {
        using var rig = new RecordRig();
        rig.Script.FormatSupport = f => f == TextureFormat.Bgra8Unorm ? FakeBackendScript.DefaultFormatSupport(f) & ~FormatSupport.Blendable : FakeBackendScript.DefaultFormatSupport(f);
        OverlayTarget target = rig.Target(TextureFormat.Bgra8Unorm);
        rig.Layout(RecordRig.Windows(1));
        int textures = rig.Backend.Textures.Count;

        RecordRig.Recorded recorded = rig.Record(target);

        // The pipeline step comes first: the atlas's request waits, and nothing is recorded.
        Assert.Equal(ErrorKind.Unsupported, recorded.Result.Error.Kind);
        Assert.Contains("Blendable", recorded.Result.Error.Message, StringComparison.Ordinal);
        Assert.Equal(textures, rig.Backend.Textures.Count);
        Assert.Equal(ImTextureStatus.WantCreate, OverlayFixture.ReadContext(rig.Overlay, _ => ImGui.GetDrawData().Textures.Value[0].Status));
        Assert.DoesNotContain(recorded.Commands, c => c.Kind is CommandKind.BeginRenderPass or CommandKind.DrawIndexed);
    }

    [Fact]
    public void UserCallback_Throws() => AssertThrowsBeforeRecording(cmd => cmd.UserCallback = 1, "user callback");

    [Fact]
    public void UnknownTexture_Throws() => AssertThrowsBeforeRecording(
        cmd =>
        {
            cmd.TexRef._TexData = default;
            cmd.TexRef._TexID = new ImTextureID(99);
        },
        "texture id 99");

    [Theory]
    [InlineData("before the frame")]
    [InlineData("creating the atlas")]
    [InlineData("allocating the vertices")]
    public void LostFrame_CompletesWithoutThrowing(string when)
    {
        using var rig = new RecordRig();
        OverlayTarget target = rig.Target();
        var loss = new EngineError(ErrorKind.Unavailable, "scripted loss", -4);
        if (when == "before the frame")
        {
            rig.Layout(RecordRig.Windows(1));
            _ = rig.Record(target).Stats;
            rig.LoseDevice();
        }
        else if (when == "creating the atlas")
        {
            rig.Script.FailNext(FakeBackendOperation.CreateTexture, loss);
        }
        else
        {
            for (int i = 0; i < 2; i++)
            {
                rig.Layout(RecordRig.Windows(1));
                _ = rig.Record(target).Stats;
            }

            rig.Script.FailNext(FakeBackendOperation.CreateBuffer, loss);
        }

        rig.Layout(RecordRig.Windows(1));
        if (when == "allocating the vertices")
        {
            rig.Change(data => data.TotalVtxCount += RecordRig.RingBytes / 20);
        }

        // The frame records and submits without throwing; the device reports the loss.
        RecordRig.Recorded recorded = rig.Record(target);

        Assert.Equal(ErrorKind.Unavailable, recorded.Result.Error.Kind);
        Assert.True(rig.Device.IsLost);
        Assert.DoesNotContain(recorded.Commands, c => c.Kind is CommandKind.BeginRenderPass or CommandKind.DrawIndexed);
    }

    // Breaks the second list's first command, after good ones; Record throws before allocating or recording anything,
    // so the frame still submits.
    private static void AssertThrowsBeforeRecording(Action<ImDrawCmdPtr> change, string message)
    {
        using var rig = new RecordRig();
        OverlayTarget target = rig.Target();
        rig.Layout(RecordRig.Windows(2));
        _ = rig.Record(target).Stats;
        rig.Layout(RecordRig.Windows(2));
        rig.ChangeCommands((list, i, cmd) =>
        {
            if (list == 1 && i == 0)
            {
                change(cmd);
            }
        });

        // Vertices past the ring: an allocation before the throw would count as overflow.
        rig.Change(data => data.TotalVtxCount += RecordRig.RingBytes / 20);
        long overflow = rig.Device.Statistics.UploadOverflowBytes;

        RecordRig.Command[] commands = rig.Frame(list =>
        {
            InvalidOperationException e = Assert.Throws<InvalidOperationException>(() => rig.Overlay.Record(list, target));
            Assert.Contains(message, e.Message, StringComparison.Ordinal);
        });

        Assert.DoesNotContain(commands, c => c.Kind is CommandKind.BeginRenderPass or CommandKind.SetVertexBuffer or CommandKind.DrawIndexed);
        Assert.Equal(overflow, rig.Device.Statistics.UploadOverflowBytes);
    }
}
