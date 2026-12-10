using System;
using BrutalEngine.Core;
using BrutalEngine.Graphics.Backend;
using Xunit;

namespace BrutalEngine.Graphics.Tests.FrameGraph;

/// <summary>The first-use rule: a transient texture starts each frame undefined, so its first use can't load it.</summary>
public sealed partial class TransientTextureTests
{
    [Theory]
    [InlineData(LoadOp.Load)]
    [InlineData(LoadOp.Clear)]
    [InlineData(LoadOp.DontCare)]
    public void FirstUse_Load_Throws(LoadOp load)
    {
        TextureHandle scene = _device.CreateTexture(_light with { DebugName = "scene" }).Value;
        _ = _device.BeginFrame(out CommandList commands);
        TextureHandle light = commands.CreateTransientTexture(_light).Value;

        // The transient attachment comes after a persistent one that loads.
        commands.BeginRenderPass(new RenderPassDescription
        {
            ColorAttachments = new[] { new ColorAttachment(_device.GetDefaultView(scene), LoadOp.Load, StoreOp.Store), new ColorAttachment(_device.GetDefaultView(light), load, StoreOp.Store) },
        }).End();

        if (load != LoadOp.Load)
        {
            Assert.Equal(FrameStatus.Ready, _device.SubmitFrame(commands));
            return;
        }

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => _device.SubmitFrame(commands));
        Assert.Contains("pass 0 loads transient texture 'light' (mip 0, layer 0) at its first use in the frame", error.Message, StringComparison.Ordinal);
        Assert.Equal(0, _device.FrameNumber);
    }

    [Fact]
    public void FirstUse_LoadOfDepthAttachment_Throws()
    {
        var depth = new TextureDescription { Format = TextureFormat.Depth32Float, Width = 64, Height = 32, Usage = TextureUsage.DepthStencilTarget };
        _ = _device.BeginFrame(out CommandList commands);
        TextureHandle color = commands.CreateTransientTexture(_light).Value;
        TextureHandle target = commands.CreateTransientTexture(depth).Value;
        ulong id = Id(target);
        commands.BeginRenderPass(new RenderPassDescription
        {
            ColorAttachments = new[] { new ColorAttachment(_device.GetDefaultView(color), LoadOp.Clear, StoreOp.Store) },
            Depth = new DepthAttachment(_device.GetDefaultView(target), LoadOp.Load, StoreOp.Store),
        }).End();

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => _device.SubmitFrame(commands));

        Assert.Contains($"loads transient texture with backend id {id} (mip 0, layer 0)", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void FirstUse_LoadInALaterFrame_Throws()
    {
        ulong first = InFrame(commands => Clear(commands, commands.CreateTransientTexture(_light).Value));
        _ = _device.BeginFrame(out CommandList commands);
        TextureHandle reused = commands.CreateTransientTexture(_light).Value;
        Assert.Equal(first, Id(reused));
        Pass(commands, LoadOp.Load, reused);

        Assert.Throws<InvalidOperationException>(() => _device.SubmitFrame(commands));
    }

    [Fact]
    public void Load_AfterTheFirstUseInTheFrame_Accepted()
    {
        _ = _device.BeginFrame(out CommandList commands);
        TextureHandle light = commands.CreateTransientTexture(_light).Value;
        ulong id = Id(light);
        Pass(commands, LoadOp.Clear, light);
        Pass(commands, LoadOp.Load, light);

        Assert.Equal(FrameStatus.Ready, _device.SubmitFrame(commands));

        Assert.Equal(
            [$"Barrier: t{id}[m0+1,l0+1] Undefined>ColorTarget", "BeginRenderPass", "EndRenderPass", $"Barrier: t{id}[m0+1,l0+1] ColorTarget>ColorTarget", "BeginRenderPass", "EndRenderPass"],
            TransitionText.Lines(_fixture.BackendDevice.Plans[^1].Commands));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Load_OfASubresourceNothingUsedYet_Throws(bool bothLayersWritten)
    {
        TextureDescription layered = _light with { ArrayLayers = 2, Usage = TextureUsage.ColorTarget | TextureUsage.CopyDestination, DebugName = "layers" };
        TextureHandle source = _device.CreateTexture(_light with { Usage = TextureUsage.CopySource, DebugName = "source" }).Value;
        _ = _device.BeginFrame(out CommandList commands);
        TextureHandle texture = commands.CreateTransientTexture(layered).Value;

        // Copies write layer 0, or both layers; then a pass loads the default view, which covers both.
        for (int layer = 0; layer < (bothLayersWritten ? 2 : 1); layer++)
        {
            commands.CopyTextureToTexture(new TextureCopy { Source = new TextureLocation(source), SourceRegion = new TextureRegion(0, 0, 64, 32), Destination = new TextureLocation(texture, ArrayLayer: layer) });
        }

        Pass(commands, LoadOp.Load, texture);

        if (bothLayersWritten)
        {
            Assert.Equal(FrameStatus.Ready, _device.SubmitFrame(commands));
            return;
        }

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => _device.SubmitFrame(commands));
        Assert.Contains("pass 0 loads transient texture 'layers' (mip 0, layer 1)", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ReusedTexture_FirstUseStartsUndefined_WhateverTheLastFrameLeft()
    {
        ulong id = InFrame(commands => Clear(commands, commands.CreateTransientTexture(_light).Value));
        Assert.Equal((1 << (int)ResourceState.ColorTarget, ShaderStages.None), _device.Planner.States.Committed(true, id));

        _ = InFrame(commands => Clear(commands, commands.CreateTransientTexture(_light).Value));

        Assert.Equal($"Barrier: t{id}[m0+1,l0+1] Undefined>ColorTarget", TransitionText.Lines(_fixture.BackendDevice.Plans[^1].Commands)[0]);
    }

    [Fact]
    public void FirstUse_Load_ThrowsBeforeAnyEffect()
    {
        TextureHandle scene = _device.CreateTexture(_light with { Usage = TextureUsage.ColorTarget | TextureUsage.CopySource, DebugName = "scene" }).Value;
        TextureHandle copy = _device.CreateTexture(_light with { Usage = TextureUsage.CopyDestination, DebugName = "copy" }).Value;
        _ = InFrame(commands => Clear(commands, scene));
        ulong sceneId = Id(scene);
        (int States, ShaderStages Stages)? committed = _device.Planner.States.Committed(true, sceneId);
        _ = _device.BeginFrame(out CommandList frame);
        TextureHandle light = frame.CreateTransientTexture(_light).Value;
        frame.CopyTextureToTexture(new TextureCopy { Source = new TextureLocation(scene), SourceRegion = new TextureRegion(0, 0, 64, 32), Destination = new TextureLocation(copy) });
        Pass(frame, LoadOp.Load, light);
        int calls = _fixture.BackendDevice.Calls.Count;
        int plans = _fixture.BackendDevice.Plans.Count;
        int raised = 0;
        _device.DeviceLost += (_, _) => raised++;

        Assert.Throws<InvalidOperationException>(() => _device.SubmitFrame(frame));

        Assert.Equal(calls, _fixture.BackendDevice.Calls.Count);
        Assert.Equal(plans, _fixture.BackendDevice.Plans.Count);
        Assert.Equal(committed, _device.Planner.States.Committed(true, sceneId));
        Assert.Equal(1, _device.FrameNumber);
        Assert.Equal(0, raised);
        _ = _device.GetDefaultView(light);
        Assert.Throws<InvalidOperationException>(() => _device.SubmitFrame(frame));
    }

    [Fact]
    public void FirstUse_LoadOnALostDevice_NotPlannedSoNotRefused()
    {
        _ = _device.BeginFrame(out CommandList commands);
        TextureHandle light = commands.CreateTransientTexture(_light).Value;
        Pass(commands, LoadOp.Load, light);
        LoseInFrame();

        Assert.Equal(FrameStatus.DeviceLost, _device.SubmitFrame(commands));

        Assert.Throws<StaleHandleException>(() => _device.GetDefaultView(light));
    }

    // Clears the texture in a pass of its own and returns its backend id.
    private ulong Clear(CommandList commands, TextureHandle texture)
    {
        Pass(commands, LoadOp.Clear, texture);
        return Id(texture);
    }
}
