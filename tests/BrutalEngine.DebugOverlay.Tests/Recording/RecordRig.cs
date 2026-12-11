using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using BrutalEngine.Core;
using BrutalEngine.DebugOverlay.Tests.Textures;
using BrutalEngine.Graphics;
using BrutalEngine.Graphics.Backend;
using BrutalEngine.TestUtilities;
using Xunit;

namespace BrutalEngine.DebugOverlay.Tests.Recording;

/// <summary>
/// An overlay on a device over a <see cref="TextureBackend"/> that keeps every submitted plan, driven one frame at a
/// time: <c>BeginFrame</c>, raw ImGui content and the frame-finish step (<see cref="Layout"/>), then a device frame
/// around <see cref="Overlay.Record"/> (<see cref="Record"/>). One per test; disposing it disposes the overlay, the
/// targets, the device and the fixture, which checks its allocator for leaks.
/// </summary>
internal sealed class RecordRig : IDisposable
{
    private readonly List<TextureHandle> _targets = [];

    /// <summary>The device's upload ring per frame: the smallest allowed, so poked geometry counts overflow it.</summary>
    public const int RingBytes = 64 * 1024;

    public RecordRig()
    {
        Backend = new TextureBackend(new FakeGraphicsBackend(Script));
        Device = GraphicsDevice.Create(Backend, new GraphicsDeviceOptions { Logger = Host.Logger, UploadRingBytesPerFrame = RingBytes }).Value;
        Overlay = Overlay.Create(Host.Options() with { Device = Device }, Host.Native, Host.Allocator).Value;
    }

    public OverlayFixture Host { get; } = new();

    public FakeBackendScript Script { get; } = new() { RecordPlans = true };

    public TextureBackend Backend { get; }

    public GraphicsDevice Device { get; }

    public Overlay Overlay { get; }

    /// <summary>A colour target texture of the format and size, and the target naming its default view.</summary>
    public OverlayTarget Target(TextureFormat format = TextureFormat.Rgba8Unorm, int width = 800, int height = 600)
    {
        TextureHandle texture = Device.CreateTexture(new TextureDescription { Format = format, Width = width, Height = height, Usage = TextureUsage.ColorTarget }).Value;
        _targets.Add(texture);
        return new OverlayTarget(Device.GetDefaultView(texture), width, height, format);
    }

    /// <summary>
    /// <paramref name="count"/> sized windows side by side, each with its own text, so each is a draw list of its own with
    /// different vertices (ImGui hides an auto-sized window in its first frame).
    /// </summary>
    public static Action Windows(int count) => () =>
    {
        for (int i = 0; i < count; i++)
        {
            ImGui.SetNextWindowPos(new float2(10f + (190f * i), 10f + (20f * i)));
            ImGui.SetNextWindowSize(new float2(180f, 90f + (10f * i)));
            _ = ImGui.Begin($"window {i}");
            ImGui.Text(new string('x', i + 1));
            ImGui.End();
        }
    };

    /// <summary>Starts a frame, draws <paramref name="content"/> and finishes the frame.</summary>
    public void Layout(Action? content = null)
    {
        Host.Frame(Overlay);
        if (content is not null)
        {
            OverlayFixture.Draw(Overlay, content);
        }

        Overlay.FinishFrame();
    }

    /// <summary>Changes the draw data ImGui last rendered, inside the overlay's scope.</summary>
    public void Change(Action<ImDrawDataPtr> change) => OverlayFixture.Draw(Overlay, () => change(ImGui.GetDrawData()));

    /// <summary>Runs <paramref name="change"/> on every draw command, with the list's index and the command's index in it.</summary>
    public unsafe void ChangeCommands(Action<int, int, ImDrawCmdPtr> change) => Change(data =>
    {
        for (int list = 0; list < data.CmdListsCount; list++)
        {
            ImDrawListPtr drawList = data.CmdLists[list];
            for (int i = 0; i < drawList.CmdBuffer.Count; i++)
            {
                change(list, i, new ImDrawCmdPtr(drawList.CmdBuffer.DataRaw + i));
            }
        }
    });

    /// <summary>A copy of the draw data ImGui last rendered; null when there is none.</summary>
    public Snapshot? Read() => OverlayFixture.ReadContext(Overlay, _ => ImGui.GetDrawData() is { } data && !data.IsNull() ? new Snapshot(data) : null);

    /// <summary>Records the overlay in a device frame of its own and submits it, asserting the submit doesn't throw.</summary>
    public Recorded Record(in OverlayTarget target)
    {
        OverlayTarget copy = target;
        Result<OverlayRecordStats> result = default;
        Command[] commands = Frame(list => result = Overlay.Record(list, copy));
        return new Recorded(result, commands);
    }

    /// <summary>
    /// Runs <paramref name="work"/> in a device frame and submits it; returns the commands of the plan the backend executed,
    /// none when it executed no plan (on a lost device).
    /// </summary>
    public Command[] Frame(Action<CommandList> work)
    {
        int plans = Backend.LastFake.Plans.Count;
        _ = Device.BeginFrame(out CommandList commands);
        try
        {
            work(commands);
        }
        finally
        {
            _ = Device.SubmitFrame(commands);
        }

        return Backend.LastFake.Plans.Count > plans ? Commands(Backend.LastFake.Plans[^1]) : [];
    }

    /// <summary>The bytes of a host-visible buffer of the newest fake device, from the offset on.</summary>
    public byte[] Bytes(ulong buffer, long offset, int length)
    {
        (_, _, nint mapped, long size) = Backend.HostBuffers.Single(b => b.Id == buffer);
        Assert.True(offset + length <= size);
        byte[] bytes = new byte[length];
        Marshal.Copy(mapped + (nint)offset, bytes, 0, length);
        return bytes;
    }

    /// <summary>The size of a host-visible buffer of the newest fake device.</summary>
    public long BufferSize(ulong buffer) => Backend.HostBuffers.Single(b => b.Id == buffer).Size;

    /// <summary>The backend id of the bind group the texture table holds for a texture id.</summary>
    public ulong BindGroupId(nint id) => Backend.LastFake.Objects.GetId(Overlay.Gpu!.Textures.Lookup(id));

    /// <summary>Loses the device as a driver would: its next frame's open fails with <see cref="ErrorKind.Unavailable"/>.</summary>
    public void LoseDevice()
    {
        Script.FailNext(FakeBackendOperation.BeginFrame, new EngineError(ErrorKind.Unavailable, "scripted loss", -4));
        _ = Device.BeginFrame(out CommandList commands);
        Assert.Equal(FrameStatus.DeviceLost, Device.SubmitFrame(commands));
    }

    public void Dispose()
    {
        try
        {
            Overlay.Dispose();
            _targets.ForEach(Device.Destroy);
            Device.Dispose();
        }
        finally
        {
            Host.Dispose();
        }
    }

    private static Command[] Commands(RecordedPlan plan)
    {
        var commands = new List<Command>();
        for (var reader = new CommandReader(plan.Commands); reader.MoveNext();)
        {
            object? payload = reader.Kind switch
            {
                CommandKind.BeginRenderPass => reader.Payload<BeginRenderPassCommand>(),
                CommandKind.SetPipeline => reader.Payload<SetPipelineCommand>(),
                CommandKind.SetBindGroup => reader.Payload<SetBindGroupCommand>(),
                CommandKind.SetVertexBuffer => reader.Payload<SetVertexBufferCommand>(),
                CommandKind.SetIndexBuffer => reader.Payload<SetIndexBufferCommand>(),
                CommandKind.SetViewport => reader.Payload<SetViewportCommand>().Viewport,
                CommandKind.SetScissor => reader.Payload<SetScissorCommand>().Scissor,
                CommandKind.PushConstants => reader.Payload<PushConstantsCommand>(),
                CommandKind.DrawIndexed => reader.Payload<DrawIndexedCommand>().Arguments,
                _ => null,
            };
            byte[] bytes = reader.Kind == CommandKind.PushConstants ? reader.Trailing<byte>().ToArray() : [];
            AttachmentCommand[] attachments = reader.Kind == CommandKind.BeginRenderPass ? reader.Trailing<AttachmentCommand>().ToArray() : [];
            commands.Add(new Command(reader.Kind, payload, bytes, attachments));
        }

        return [.. commands];
    }

    /// <summary>One recorded command: its kind, its payload (or the value it carries), and its trailing part.</summary>
    internal sealed record Command(CommandKind Kind, object? Payload, byte[] Bytes, AttachmentCommand[] Attachments);

    /// <summary>What one <see cref="Record"/> returned and the commands of its frame.</summary>
    internal sealed record Recorded(Result<OverlayRecordStats> Result, Command[] Commands)
    {
        public OverlayRecordStats Stats
        {
            get
            {
                Assert.True(Result.IsSuccess, Result.IsSuccess ? null : Result.Error.ToString());
                return Result.Value;
            }
        }

        public T[] Of<T>(CommandKind kind) => [.. Commands.Where(c => c.Kind == kind).Select(c => (T)c.Payload!)];

        public int Count(CommandKind kind) => Commands.Count(c => c.Kind == kind);
    }

    /// <summary>A copy of one draw list: its vertex and index bytes and its commands.</summary>
    internal sealed record DrawList(byte[] Vertices, byte[] Indices, int VertexCount, int IndexCount, DrawCommand[] Commands);

    /// <summary>A copy of one draw command's fields; <c>Texture</c> is the id it draws with.</summary>
    internal readonly record struct DrawCommand(float4 ClipRect, nint Texture, uint VtxOffset, uint IdxOffset, uint ElemCount);

    /// <summary>A copy of the draw data's totals, display rectangle, scale and lists.</summary>
    internal sealed record Snapshot(int TotalVtxCount, int TotalIdxCount, float2 DisplayPos, float2 DisplaySize, float2 FramebufferScale, DrawList[] Lists)
    {
        public unsafe Snapshot(ImDrawDataPtr data)
            : this(data.TotalVtxCount, data.TotalIdxCount, data.DisplayPos, data.DisplaySize, data.FramebufferScale, [.. data.CmdLists.Span.ToArray().Select(Copy)])
        {
        }

        public DrawCommand[] AllCommands => [.. Lists.SelectMany(l => l.Commands)];

        private static unsafe DrawList Copy(ImDrawListPtr list) => new(
            MemoryMarshal.AsBytes(list.VtxBuffer.Span).ToArray(),
            MemoryMarshal.AsBytes(list.IdxBuffer.Span).ToArray(),
            list.VtxBuffer.Count,
            list.IdxBuffer.Count,
            [.. list.CmdBuffer.Span.ToArray().Select(c => new DrawCommand(
                c.ClipRect,
                c.TexRef._TexData.IsNull() ? c.TexRef._TexID.Value : c.TexRef._TexData.TexID.Value,
                c.VtxOffset,
                c.IdxOffset,
                c.ElemCount))]);
    }
}
