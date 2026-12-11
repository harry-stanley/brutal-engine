using System;
using Brutal.ImGuiApi;
using BrutalEngine.Core;
using BrutalEngine.TestUtilities;
using Xunit;
using Texture = BrutalEngine.DebugOverlay.Tests.Textures.TextureRig.Texture;

namespace BrutalEngine.DebugOverlay.Tests.Textures;

/// <summary>A texture request that fails (docs/design/debug-overlay.md section 4, "Textures", "Failures").</summary>
public sealed class TextureFailureTests
{
    public static TheoryData<string> FailingSteps() => ["create", "write", "bind group", "lost device"];

    [Theory]
    [MemberData(nameof(FailingSteps))]
    public void Failure_KeepsStatusAndRetries(string step)
    {
        using var rig = new TextureRig();
        var scripted = new EngineError(ErrorKind.OutOfMemory, $"scripted {step} failure", 12);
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

        Result failed = rig.Frame();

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
        Assert.Equal((ImTextureStatus.WantCreate, 0), (kept.Status, (int)kept.TexId));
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
}
