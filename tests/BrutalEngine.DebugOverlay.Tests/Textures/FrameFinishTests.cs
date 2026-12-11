using System;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using BrutalEngine.Core;
using Xunit;

namespace BrutalEngine.DebugOverlay.Tests.Textures;

/// <summary>The frame-finish step <c>Layout</c> will run, and the guards of it and of the texture step.</summary>
public sealed class FrameFinishTests
{
    [Fact]
    public void FinishFrame_OpenFrame_RendersIt()
    {
        using var rig = new TextureRig();
        rig.Host.Frame(rig.Overlay);
        OverlayFixture.Draw(rig.Overlay, () =>
        {
            // A sized window: ImGui hides an auto-sized one in its first frame.
            ImGui.SetNextWindowSize(new float2(120f, 60f));
            _ = ImGui.Begin("finish"u8);
            ImGui.End();
        });

        rig.Overlay.FinishFrame();

        // The frame is rendered: valid draw data with the window's list, and the atlas's first request.
        (bool valid, int lists) = OverlayFixture.ReadContext(rig.Overlay, _ => ((bool)ImGui.GetDrawData().Valid, ImGui.GetDrawData().CmdListsCount));
        Assert.True(valid);
        Assert.True(lists > 0);
        Assert.Equal(ImTextureStatus.WantCreate, Assert.Single(rig.Textures()).Status);
    }

    [Fact]
    public void FinishFrame_NoOpenFrame_RendersNothing()
    {
        using var rig = new TextureRig();
        static int Rendered(Overlay overlay) => OverlayFixture.ReadContext(overlay, context => context.FrameCountRendered);
        int never = Rendered(rig.Overlay);

        // Before the first frame, after a hidden frame, and a second call after a rendered one.
        rig.Overlay.FinishFrame();
        Assert.Equal(never, Rendered(rig.Overlay));
        Assert.True(rig.Overlay.UpdateTextures().IsSuccess);
        rig.Overlay.SetVisible(false);
        rig.Host.Frame(rig.Overlay);
        rig.Overlay.FinishFrame();
        Assert.Equal(never, Rendered(rig.Overlay));
        rig.Overlay.SetVisible(true);
        rig.Layout();
        int rendered = Rendered(rig.Overlay);
        rig.Overlay.FinishFrame();

        Assert.NotEqual(never, rendered);
        Assert.Equal(rendered, Rendered(rig.Overlay));
        Assert.Empty(rig.Backend.Textures);
    }

    public static TheoryData<string> Steps() => [nameof(Overlay.FinishFrame), nameof(Overlay.UpdateTextures)];

    [Theory]
    [MemberData(nameof(Steps))]
    public void Step_AfterDispose_ThrowsObjectDisposed(string step)
    {
        using var rig = new TextureRig();
        rig.Overlay.Dispose();

        Assert.Throws<ObjectDisposedException>(() => Run(rig.Overlay, step));
    }

    [Theory]
    [MemberData(nameof(Steps))]
    public void Step_DisposedOffOwnerThread_ThrowsWrongThread(string step)
    {
        using var rig = new TextureRig();
        using var other = new OwnerThread();
        rig.Overlay.Dispose();

        // The thread check comes first, also after disposal.
        WrongThreadException e = Assert.Throws<WrongThreadException>(() => other.Run(() => Run(rig.Overlay, step)));

        Assert.Equal("Overlay.EnterScope", e.ApiName);
    }

    private static void Run(Overlay overlay, string step)
    {
        if (step == nameof(Overlay.FinishFrame))
        {
            overlay.FinishFrame();
        }
        else
        {
            _ = overlay.UpdateTextures();
        }
    }
}
