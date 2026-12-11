using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using BrutalEngine.Core;
using BrutalEngine.Graphics.Tests.Device;
using BrutalEngine.TestUtilities;
using Xunit;
using Op = BrutalEngine.TestUtilities.FakeBackendOperation;
using Support = BrutalEngine.Graphics.FormatSupport;

namespace BrutalEngine.Graphics.Tests.FrameGraph;

/// <summary>
/// Transient render targets (docs/design/graphics.md section 10): <see cref="CommandList.CreateTransientTexture"/>, the
/// device's pool keyed by description, the first-use rule, recovery and disposal.
/// </summary>
public sealed partial class TransientTextureTests : IDisposable
{
    private static readonly TextureDescription _light = new()
    {
        Format = TextureFormat.Rgba16Float,
        Width = 64,
        Height = 32,
        Usage = TextureUsage.ColorTarget | TextureUsage.Sampled,
        DebugName = "light",
    };

    private readonly DeviceFixture _fixture = new();
    private readonly GraphicsDevice _device;

    public TransientTextureTests()
    {
        _fixture.Script.RecordPlans = true;

        // One frame in flight, so each frame's texture is free again in the next one; the InFlight rows cover more.
        _device = _fixture.Create(_fixture.Options() with { FramesInFlight = 1 });
    }

    public void Dispose() => _fixture.Dispose();

    [Fact]
    public void Create_UsableThisFrame_StaleAfter()
    {
        int live = _device.Statistics.LiveObjects;
        _ = _device.BeginFrame(out CommandList commands);

        TextureHandle texture = commands.CreateTransientTexture(_light).Value;

        TextureViewHandle view = _device.GetDefaultView(texture);
        ulong id = Id(texture);
        Pass(commands, LoadOp.Clear, texture);
        Assert.Equal(live, _device.Statistics.LiveObjects);
        _device.ThrowIfLeaks();
        Assert.Equal(FrameStatus.Ready, _device.SubmitFrame(commands));
        Assert.Equal($"Barrier: t{id}[m0+1,l0+1] Undefined>ColorTarget", TransitionText.Lines(_fixture.BackendDevice.Plans[^1].Commands)[0]);
        Assert.Throws<StaleHandleException>(() => _device.GetDefaultView(texture));

        // The old view is stale in the next frame too, while the pooled texture is still alive.
        _ = _device.BeginFrame(out CommandList next);
        Assert.Throws<StaleHandleException>(() => next.BeginRenderPass(new RenderPassDescription { ColorAttachments = new[] { new ColorAttachment(view, LoadOp.Clear, StoreOp.Store) } }));
        _ = _device.SubmitFrame(next);
    }

    [Fact]
    public void SameDescription_Reused()
    {
        ulong first = InFrame(commands => Id(commands.CreateTransientTexture(_light).Value));
        int creates = Creates();

        // Three later frames, so both frame slots hand it out again.
        for (int frame = 0; frame < 3; frame++)
        {
            Assert.Equal(first, InFrame(commands => Id(commands.CreateTransientTexture(_light).Value)));
        }

        Assert.Equal(creates, Creates());
    }

    [Fact]
    public void SameDescription_TwiceInOneFrame_TwoTexturesBothReused()
    {
        (ulong a, ulong b) = InFrame(commands => (Id(commands.CreateTransientTexture(_light).Value), Id(commands.CreateTransientTexture(_light).Value)));
        int creates = Creates();

        (ulong c, ulong d) = InFrame(commands => (Id(commands.CreateTransientTexture(_light).Value), Id(commands.CreateTransientTexture(_light).Value)));

        Assert.NotEqual(a, b);
        Assert.Equal(new[] { a, b }.Order(), new[] { c, d }.Order());
        Assert.Equal(creates, Creates());
    }

    [Theory]
    [InlineData("format")]
    [InlineData("width")]
    [InlineData("height")]
    [InlineData("layers")]
    [InlineData("mips")]
    [InlineData("samples")]
    [InlineData("usage")]
    [InlineData("name")]
    public void DifferentDescription_NotShared(string field)
    {
        _fixture.Script.FormatSupport = format => FakeBackendScript.DefaultFormatSupport(format) | Support.Multisample;
        TextureDescription other = field switch
        {
            "format" => _light with { Format = TextureFormat.Rgba8Unorm },
            "width" => _light with { Width = 65 },
            "height" => _light with { Height = 33 },
            "layers" => _light with { ArrayLayers = 2 },
            "mips" => _light with { MipLevels = 2 },
            "samples" => _light with { SampleCount = 4, Usage = TextureUsage.ColorTarget },
            "usage" => _light with { Usage = _light.Usage | TextureUsage.CopySource },
            _ => _light with { DebugName = "bloom" },
        };
        ulong light = InFrame(commands => Id(commands.CreateTransientTexture(_light).Value));
        int creates = Creates();

        ulong created = InFrame(commands => Id(commands.CreateTransientTexture(other).Value));

        Assert.NotEqual(light, created);
        Assert.Equal(creates + 1, Creates());

        // Each description keeps its own texture.
        Assert.Equal((light, created), InFrame(commands => (Id(commands.CreateTransientTexture(_light).Value), Id(commands.CreateTransientTexture(other).Value))));
        Assert.Equal(creates + 1, Creates());
    }

    [Fact]
    public void Create_PastThePoolsInitialRoom_EachUsableAndReused()
    {
        const int Count = 40;
        ulong[] ids = new ulong[Count];
        _ = _device.BeginFrame(out CommandList commands);
        var textures = new TextureHandle[Count];
        for (int i = 0; i < Count; i++)
        {
            textures[i] = commands.CreateTransientTexture(_light with { Width = 8 + i }).Value;
            ids[i] = Id(textures[i]);
        }

        Pass(commands, LoadOp.Clear, textures[..8]);
        Assert.Equal(FrameStatus.Ready, _device.SubmitFrame(commands));
        Assert.Equal(Count, ids.Distinct().Count());
        int creates = Creates();

        // Asked for in reverse order, each description gets its own texture back.
        _ = _device.BeginFrame(out commands);
        for (int i = Count - 1; i >= 0; i--)
        {
            TextureHandle texture = commands.CreateTransientTexture(_light with { Width = 8 + i }).Value;
            Assert.Equal(ids[i], Id(texture));
        }

        Assert.Equal(FrameStatus.Ready, _device.SubmitFrame(commands));
        Assert.Equal(creates, Creates());
    }

    [Theory]
    [InlineData(ErrorKind.OutOfMemory, false)]
    [InlineData(ErrorKind.OutOfMemory, true)]
    [InlineData(ErrorKind.Unsupported, false)]
    public void FirstCreate_Failures_Returned(ErrorKind kind, bool viewFails)
    {
        if (kind == ErrorKind.Unsupported)
        {
            _fixture.Script.FormatSupport = format => format == TextureFormat.Rgba16Float ? Support.Sampled : FakeBackendScript.DefaultFormatSupport(format);
        }
        else
        {
            _fixture.Script.FailNext(viewFails ? Op.CreateTextureView : Op.CreateTexture, new EngineError(kind, "Injected.", -2));
        }

        _ = _device.BeginFrame(out CommandList commands);
        int calls = Creates();

        Result<TextureHandle> result = commands.CreateTransientTexture(_light);

        Assert.Equal(kind, result.Error.Kind);
        Assert.Equal(calls + (kind == ErrorKind.Unsupported ? 0 : 1), Creates());
        Assert.False(_device.IsLost);
        _ = _device.SubmitFrame(commands);

        // Nothing was pooled: the next request creates the texture, and the one after reuses it.
        _fixture.Script.FormatSupport = FakeBackendScript.DefaultFormatSupport;
        ulong created = InFrame(c => Id(c.CreateTransientTexture(_light).Value));
        Assert.Equal(calls + (kind == ErrorKind.Unsupported ? 1 : 2), Creates());
        Assert.Equal(created, InFrame(c => Id(c.CreateTransientTexture(_light).Value)));
        _device.ThrowIfLeaks();
    }

    [Fact]
    public void FirstCreate_Loss_ReturnedAsUnavailableAndDeviceLost()
    {
        _ = _device.BeginFrame(out CommandList commands);
        _fixture.Script.FailNext(Op.CreateTexture, new EngineError(ErrorKind.Unavailable, "lost", -4));
        var operations = new List<string>();
        _device.DeviceLost += (_, e) => operations.Add(e.Operation);

        Assert.Equal(ErrorKind.Unavailable, commands.CreateTransientTexture(_light).Error.Kind);

        Assert.True(_device.IsLost);
        Assert.Equal(["CreateTexture"], operations);
        Assert.Equal(FrameStatus.DeviceLost, _device.SubmitFrame(commands));
    }

    [Fact]
    public void WarmPool_CannotFail()
    {
        ulong pooled = InFrame(commands => Id(commands.CreateTransientTexture(_light).Value));
        _fixture.Script.FormatSupport = _ => Support.None;
        _fixture.Script.FailNext(Op.CreateTexture, new EngineError(ErrorKind.OutOfMemory, "Injected.", -2));
        int calls = _fixture.BackendDevice.Calls.Count;

        Result<TextureHandle> result = InFrame(commands => commands.CreateTransientTexture(_light));

        Assert.True(result.IsSuccess);
        Assert.DoesNotContain(_fixture.BackendDevice.Calls.Skip(calls), call => call.Operation is Op.CreateTexture or Op.CreateTextureView);

        // The backend was never asked: its scripted failure still waits for the next creation.
        _fixture.Script.FormatSupport = FakeBackendScript.DefaultFormatSupport;
        Assert.Equal(ErrorKind.OutOfMemory, _device.CreateTexture(_light).Error.Kind);
        Assert.Equal(pooled, InFrame(commands => Id(commands.CreateTransientTexture(_light).Value)));
    }

    [Fact]
    public void Create_OnALostDevice_ReturnsUnavailableWithoutABackendCall()
    {
        _ = InFrame(commands => Id(commands.CreateTransientTexture(_light).Value));
        _ = _device.BeginFrame(out CommandList commands);
        LoseInFrame();
        int calls = _fixture.BackendDevice.Calls.Count;

        EngineError warm = commands.CreateTransientTexture(_light).Error;
        EngineError cold = commands.CreateTransientTexture(_light with { Width = 7 }).Error;

        Assert.Equal((ErrorKind.Unavailable, ErrorKind.Unavailable), (warm.Kind, cold.Kind));
        Assert.Equal(-4, warm.NativeCode);
        Assert.Equal("CommandList.CreateTransientTexture: the device is lost.", warm.Message);
        Assert.Equal(calls, _fixture.BackendDevice.Calls.Count);

        // The description is still checked first.
        Assert.ThrowsAny<ArgumentException>(() => commands.CreateTransientTexture(_light with { Width = 0 }));
        _ = _device.SubmitFrame(commands);
    }

    [Fact]
    public void Create_Misuse_Throws()
    {
        Assert.Throws<InvalidOperationException>(() => default(CommandList).CreateTransientTexture(_light));
        _ = _device.BeginFrame(out CommandList submitted);
        _ = _device.SubmitFrame(submitted);
        Assert.Throws<InvalidOperationException>(() => submitted.CreateTransientTexture(_light));

        // The open-frame guard comes before the description check.
        Assert.Throws<InvalidOperationException>(() => submitted.CreateTransientTexture(_light with { Width = 0 }));
        _ = _device.BeginFrame(out CommandList commands);
        int calls = _fixture.BackendDevice.Calls.Count;

        Assert.Equal("description", Assert.ThrowsAny<ArgumentException>(() => commands.CreateTransientTexture(_light with { Width = 0 })).ParamName);
        Assert.ThrowsAny<ArgumentException>(() => commands.CreateTransientTexture(_light with { Usage = TextureUsage.None }));
        Exception? offThread = null;
        var thread = new Thread(() => offThread = Record.Exception(() => commands.CreateTransientTexture(_light)));
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(30)));
        _ = Assert.IsType<WrongThreadException>(offThread);
        Assert.Equal(calls, _fixture.BackendDevice.Calls.Count);

        // The device owns the texture: neither it nor its view is the caller's to destroy, and it gets no other view.
        TextureHandle light = commands.CreateTransientTexture(_light).Value;
        Assert.Throws<InvalidOperationException>(() => _device.Destroy(light));
        Assert.Throws<InvalidOperationException>(() => _device.Destroy(_device.GetDefaultView(light)));
        Assert.Throws<InvalidOperationException>(() => _device.CreateTextureView(new TextureViewDescription { Texture = light }));
        _ = _device.GetDefaultView(light);
        _ = _device.SubmitFrame(commands);

        _device.Dispose();
        Assert.Throws<ObjectDisposedException>(() => commands.CreateTransientTexture(_light));
    }

    // A transient texture is used through its default view, so a usage with none (copy-only) is refused after the
    // description check and before the pool or the backend sees it, on a lost device too. The pool holds only textures the
    // backend created, so no backend call means nothing pooled. A view-compatible usage without a target stays accepted.
    [Theory]
    [InlineData(TextureUsage.CopySource, false)]
    [InlineData(TextureUsage.CopyDestination, false)]
    [InlineData(TextureUsage.CopySource | TextureUsage.CopyDestination, false)]
    [InlineData(TextureUsage.CopySource | TextureUsage.CopyDestination, true)]
    public void Create_NoViewUsage_ThrowsBeforeThePool(TextureUsage usage, bool lost)
    {
        _ = _device.BeginFrame(out CommandList commands);
        if (lost)
        {
            LoseInFrame();
        }

        int calls = _fixture.BackendDevice.Calls.Count;
        int live = _device.Statistics.LiveObjects;

        ArgumentException thrown = Assert.Throws<ArgumentException>(() => commands.CreateTransientTexture(_light with { Usage = usage }));

        Assert.Equal("description", thrown.ParamName);
        Assert.Equal(
            $"CommandList.CreateTransientTexture: TextureDescription.Usage {usage} (debug name 'light') has no usage a view can be made for, and a transient texture is used through its default view: include Sampled, Storage, ColorTarget or DepthStencilTarget. (Parameter 'description')",
            thrown.Message);
        Assert.Equal(calls, _fixture.BackendDevice.Calls.Count);
        Assert.Equal(live, _device.Statistics.LiveObjects);
        // The description check still comes first.
        Assert.Contains("TextureDescription.Width must be at least 1", Assert.ThrowsAny<ArgumentException>(() => commands.CreateTransientTexture(_light with { Width = 0, Usage = usage })).Message, StringComparison.Ordinal);
        if (!lost)
        {
            TextureHandle sampled = commands.CreateTransientTexture(_light with { Usage = TextureUsage.Sampled }).Value;
            Assert.False(_device.GetDefaultView(sampled).IsNull);
            Assert.Equal([Op.CreateTexture, Op.CreateTextureView], _fixture.BackendDevice.Calls.Skip(calls).Select(call => call.Operation).Where(op => op is Op.CreateTexture or Op.CreateTextureView));
        }

        _ = _device.SubmitFrame(commands);
    }

    private int Creates(FakeBackendDevice? backend = null) => (backend ?? _fixture.BackendDevice).Calls.Count(call => call.Operation == Op.CreateTexture);

    private ulong Id(TextureHandle texture) => _fixture.BackendDevice.Objects.GetId(texture);

    private T InFrame<T>(Func<CommandList, T> body)
    {
        _ = _device.BeginFrame(out CommandList commands);
        T result = body(commands);
        Assert.Equal(FrameStatus.Ready, _device.SubmitFrame(commands));
        return result;
    }

    private void Pass(CommandList commands, LoadOp load, params TextureHandle[] targets)
    {
        ColorAttachment[] attachments = [.. targets.Select(target => new ColorAttachment(_device.GetDefaultView(target), load, StoreOp.Store))];
        commands.BeginRenderPass(new RenderPassDescription { ColorAttachments = attachments }).End();
    }

    private void LoseInFrame()
    {
        _fixture.Script.FailNext(Op.CreateBuffer, new EngineError(ErrorKind.Unavailable, "lost", -4));
        Assert.True(_device.CreateBuffer(new BufferDescription { Size = 16, Usage = BufferUsage.Vertex }).IsFailure);
        Assert.True(_device.IsLost);
    }
}
