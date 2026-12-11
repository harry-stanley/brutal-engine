using System;
using System.Linq;
using Brutal.ImGuiApi;
using BrutalEngine.Core;
using BrutalEngine.TestUtilities;
using Xunit;
using Texture = BrutalEngine.DebugOverlay.Tests.Textures.TextureRig.Texture;

namespace BrutalEngine.DebugOverlay.Tests.Textures;

/// <summary>A texture request that fails (docs/design/debug-overlay.md section 4, "Textures", "Failures").</summary>
public sealed class TextureFailureTests
{
    public static TheoryData<string> FailingSteps() => ["create", "write", "bind group", "lost device", "update"];

    [Theory]
    [MemberData(nameof(FailingSteps))]
    public void Failure_KeepsStatusAndRetries(string step)
    {
        using var rig = new TextureRig();
        var scripted = new EngineError(ErrorKind.OutOfMemory, $"scripted {step} failure", 12);
        ImTextureStatus status = ImTextureStatus.WantCreate;
        int id = 0;
        if (step == "update")
        {
            // The atlas exists; a new font size asks for an update, whose staging block can't be created.
            Assert.True(rig.Frame().IsSuccess);
            rig.SubmitFrame();
            (status, id) = (ImTextureStatus.WantUpdates, 1);
        }

        int live = rig.LiveObjects;
        switch (step)
        {
            case "create":
                rig.Script.FailNext(FakeBackendOperation.CreateTexture, scripted);
                break;
            case "bind group":
                rig.Script.FailNext(FakeBackendOperation.CreateBindGroup, scripted);
                break;
            case "lost device":
                rig.LoseDevice();
                scripted = new EngineError(ErrorKind.Unavailable, "scripted loss", -4);
                break;
            default:
                // The first staging block of the write.
                rig.Script.FailNext(FakeBackendOperation.CreateBuffer, scripted);
                break;
        }

        Result failed = rig.Frame(step == "update" ? TextureRig.Text(40f) : null);

        // The error comes back (a lost device's as Unavailable); the request keeps its status and id, and whatever the
        // failed request created is destroyed again.
        if (step == "lost device")
        {
            Assert.Equal(ErrorKind.Unavailable, failed.Error.Kind);
        }
        else
        {
            Assert.Equal(scripted, failed.Error);
        }

        Texture kept = Assert.Single(rig.Textures());
        Assert.Equal((status, id), (kept.Status, (int)kept.TexId));
        Assert.Equal(live, rig.LiveObjects);

        // The next frame asks again and succeeds.
        if (step == "lost device")
        {
            rig.Recover();
        }

        Result retried = rig.Frame();
        Assert.True(retried.IsSuccess, retried.ToString());
        Texture done = Assert.Single(rig.Textures());
        Assert.Equal((ImTextureStatus.OK, 1), (done.Status, (int)done.TexId));
    }

    [Fact]
    public void Failure_LogsOncePerKind()
    {
        using var rig = new TextureRig();
        var memory = new EngineError(ErrorKind.OutOfMemory, "scripted out of memory", 1);
        var invalid = new EngineError(ErrorKind.InvalidData, "scripted invalid data", 2);

        // Out of memory twice, invalid data, then out of memory again from another step: the bind group.
        rig.Script.FailNext(FakeBackendOperation.CreateTexture, memory);
        Assert.Equal(memory, rig.Frame().Error);
        rig.Script.FailNext(FakeBackendOperation.CreateTexture, memory);
        Assert.Equal(memory, rig.Frame().Error);
        rig.Script.FailNext(FakeBackendOperation.CreateTexture, invalid);
        Assert.Equal(invalid, rig.Frame().Error);
        rig.Script.FailNext(FakeBackendOperation.CreateBindGroup, memory);
        Assert.Equal(memory, rig.Frame().Error);

        // One warning per kind, naming it and its first failure; every later failure of a kind logs nothing.
        string[] warnings = rig.Host.Warnings();
        Assert.Equal(2, warnings.Length);
        Assert.Contains("OutOfMemory", warnings[0], StringComparison.Ordinal);
        Assert.Contains("scripted out of memory", warnings[0], StringComparison.Ordinal);
        Assert.Contains("InvalidData", warnings[1], StringComparison.Ordinal);
        Assert.Contains("scripted invalid data", warnings[1], StringComparison.Ordinal);
    }

    [Fact]
    public void Failure_OtherTexturesStillHandled()
    {
        using var rig = new TextureRig();
        Assert.True(rig.Frame().IsSuccess);
        rig.SubmitFrame();
        var scripted = new EngineError(ErrorKind.OutOfMemory, "scripted staging failure", 3);
        rig.Script.FailNext(FakeBackendOperation.CreateBuffer, scripted);

        // Growth: the old atlas's last update comes first in the list and fails; the larger atlas after it is still created.
        Result result = rig.Frame(TextureRig.Text(60f));

        Assert.Equal(scripted, result.Error);
        Assert.Equal([(ImTextureStatus.WantUpdates, 1), (ImTextureStatus.OK, 2)], rig.Textures().Select(t => (t.Status, (int)t.TexId)));
    }

    [Fact]
    public void Failure_SeveralFail_ReturnsFirst()
    {
        using var rig = new TextureRig();
        Assert.True(rig.Frame().IsSuccess);
        rig.SubmitFrame();
        var staging = new EngineError(ErrorKind.OutOfMemory, "scripted staging failure", 3);
        var texture = new EngineError(ErrorKind.InvalidData, "scripted texture failure", 4);
        rig.Script.FailNext(FakeBackendOperation.CreateBuffer, staging);
        rig.Script.FailNext(FakeBackendOperation.CreateTexture, texture);

        // Growth again: the old atlas's update fails first, then the larger atlas's creation.
        Result result = rig.Frame(TextureRig.Text(60f));

        // The first failure is returned; the second was still tried, and logged.
        Assert.Equal(staging, result.Error);
        Assert.Equal([(ImTextureStatus.WantUpdates, 1), (ImTextureStatus.WantCreate, 0)], rig.Textures().Select(t => (t.Status, (int)t.TexId)));
        Assert.Equal(2, rig.Host.Warnings().Length);
    }
}
