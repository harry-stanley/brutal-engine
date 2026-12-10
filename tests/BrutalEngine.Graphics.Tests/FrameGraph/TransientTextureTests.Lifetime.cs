using System;
using System.Collections.Generic;
using System.Linq;
using BrutalEngine.Core;
using BrutalEngine.Graphics.Backend;
using BrutalEngine.TestUtilities;
using Xunit;
using Op = BrutalEngine.TestUtilities.FakeBackendOperation;

namespace BrutalEngine.Graphics.Tests.FrameGraph;

/// <summary>The pool's lifetime: recovery discards it, disposal destroys it, and warm frames allocate nothing.</summary>
public sealed partial class TransientTextureTests
{
    [Fact]
    public void Recover_DiscardsWithoutDestroy()
    {
        (ulong a, ulong b) = InFrame(commands => (Id(commands.CreateTransientTexture(_light).Value), Id(commands.CreateTransientTexture(_light with { Width = 16 }).Value)));
        FakeBackendDevice old = _fixture.BackendDevice;
        _fixture.Script.FailNext(Op.WaitForFrame, new EngineError(ErrorKind.Unavailable, "lost", -4));
        _ = _device.BeginFrame(out CommandList lost);
        _ = _device.SubmitFrame(lost);
        int oldCalls = old.Calls.Count;

        Assert.True(_device.Recover().IsSuccess);

        Assert.True(old.IsDisposed);
        Assert.DoesNotContain(old.Calls.Skip(oldCalls), call => call.Operation == Op.Destroy);
        Assert.Null(_device.Planner.States.Committed(true, a));
        Assert.Null(_device.Planner.States.Committed(true, b));

        // The recovered device makes its own pool, and the first-use rule holds there too.
        Assert.NotSame(old, _fixture.BackendDevice);
        _ = _device.BeginFrame(out CommandList commands);
        TextureHandle remade = commands.CreateTransientTexture(_light).Value;
        Assert.Equal(1, Creates());
        Pass(commands, LoadOp.Load, remade);
        Assert.Throws<InvalidOperationException>(() => _device.SubmitFrame(commands));
    }

    [Theory]
    [InlineData("healthy")]
    [InlineData("lost")]
    [InlineData("open frame")]
    public void Dispose_DestroysPooled(string state)
    {
        FakeBackendDevice backend = _fixture.BackendDevice;
        _ = _device.BeginFrame(out CommandList commands);
        TextureHandle first = commands.CreateTransientTexture(_light).Value;
        TextureHandle second = commands.CreateTransientTexture(_light with { Format = TextureFormat.Rgba8Unorm }).Value;
        ulong[] textures = [Id(first), Id(second)];
        ulong[] views = [backend.Objects.GetId(_device.GetDefaultView(first)), backend.Objects.GetId(_device.GetDefaultView(second))];
        if (state != "open frame")
        {
            _ = _device.SubmitFrame(commands);
        }

        if (state == "lost")
        {
            LoseInFrame();
        }

        int calls = backend.Calls.Count;

        _device.Dispose();

        FakeBackendCall[] destroyed = [.. backend.Calls.Skip(calls).Where(call => call.Operation == Op.Destroy && call.Kind is BackendObjectKind.Texture or BackendObjectKind.TextureView)];
        Assert.Equal(
            [(BackendObjectKind.TextureView, views[0]), (BackendObjectKind.Texture, textures[0]), (BackendObjectKind.TextureView, views[1]), (BackendObjectKind.Texture, textures[1])],
            destroyed.Select(call => (call.Kind!.Value, call.Id)));
        if (state == "healthy")
        {
            // Frames were submitted, so the GPU is waited for before anything it may still use is destroyed.
            List<FakeBackendCall> after = [.. backend.Calls.Skip(calls)];
            int wait = after.FindIndex(call => call.Operation == Op.WaitIdle);
            Assert.InRange(wait, 0, after.IndexOf(destroyed[0]) - 1);
        }

        Assert.DoesNotContain(_fixture.Entries(), entry => entry.Message.Contains("Leak", StringComparison.Ordinal));
    }

    [Fact]
    public void Dispose_AfterAGpuTimeout_DestroysNothing()
    {
        _ = InFrame(commands => Id(commands.CreateTransientTexture(_light).Value));
        FakeBackendDevice backend = _fixture.BackendDevice;
        _fixture.Script.FailNext(Op.WaitForFrame, new EngineError(ErrorKind.Timeout, "hung", -5));
        _ = _device.BeginFrame(out CommandList lost);
        _ = _device.SubmitFrame(lost);
        int calls = backend.Calls.Count;

        _device.Dispose();

        Assert.Equal(calls, backend.Calls.Count);
    }
}
