using System;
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

    [Theory]
    [InlineData("creating the atlas")]
    public void LostFrame_CompletesWithoutThrowing(string when)
    {
        using var rig = new RecordRig();
        OverlayTarget target = rig.Target();
        var loss = new EngineError(ErrorKind.Unavailable, "scripted loss", -4);
        _ = when;
        rig.Script.FailNext(FakeBackendOperation.CreateTexture, loss);

        rig.Layout(RecordRig.Windows(1));

        // The frame records and submits without throwing; the device reports the loss.
        RecordRig.Recorded recorded = rig.Record(target);

        Assert.Equal(ErrorKind.Unavailable, recorded.Result.Error.Kind);
        Assert.True(rig.Device.IsLost);
        Assert.DoesNotContain(recorded.Commands, c => c.Kind is CommandKind.BeginRenderPass or CommandKind.DrawIndexed);
    }
}
