using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
using BrutalEngine.Graphics;
using BrutalEngine.Graphics.Backend;
using BrutalEngine.Runtime.Splash;
using BrutalEngine.TestUtilities;
using Xunit;

namespace BrutalEngine.Runtime.Tests.Splash;

/// <summary>
/// The splash renderer on a real <see cref="GraphicsDevice"/> over the fake backend: the objects it makes, the pass it
/// records (read back from the fake's frame plans), device loss, failures and misuse.
/// </summary>
public sealed class SplashRendererTests
{
    // The creations the renderer makes, in the order it makes them; the theory below fails each in turn.
    public static TheoryData<FakeBackendOperation> CreationSteps => new(
        FakeBackendOperation.CreateShaderModule, FakeBackendOperation.CreateBindGroupLayout, FakeBackendOperation.CreatePipelineLayout,
        FakeBackendOperation.CreateSampler, FakeBackendOperation.CreateTexture, FakeBackendOperation.CreateBuffer,
        FakeBackendOperation.CreateBindGroup, FakeBackendOperation.CreateGraphicsPipeline);

    [Fact]
    public void Create_ObjectsAndPipelinePerFormat()
    {
        using Rig rig = new();
        using SplashRenderer renderer = rig.Create(TextureFormat.Rgba8UnormSrgb);

        // Two shader modules, one bind group layout, one pipeline layout, one sampler, one texture, one bind group and
        // one pipeline; the texture's upload waits in a pending block (CreateBuffer) for the next frame.
        Assert.Equal(Expected(pipelines: 1), rig.Creations());
        Assert.True(rig.Frame(renderer, TextureFormat.Rgba8UnormSrgb).IsSuccess);
        Assert.True(rig.Frame(renderer, TextureFormat.Bgra8UnormSrgb).IsSuccess);
        Assert.True(rig.Frame(renderer, TextureFormat.Bgra8UnormSrgb).IsSuccess);

        // A second format with the same encoding adds one pipeline and nothing else, and each frame uses its format's.
        Assert.Equal(Expected(pipelines: 2), rig.Creations());
        ulong[] pipelines = rig.Ids(FakeBackendOperation.CreateGraphicsPipeline);
        Assert.Equal([pipelines[0], pipelines[1], pipelines[1]], rig.Fake.Plans.Select(plan => Read(plan).Pipeline));
    }

    [Fact]
    public void Record_ClearAndDraw()
    {
        using Rig rig = new();
        using SplashRenderer renderer = rig.Create(TextureFormat.Bgra8Unorm);

        // An 84x200 target leaves 20x136 inside the 32-pixel margins: the 40x20 logo scales to 20x10, centred.
        Assert.True(rig.Frame(renderer, TextureFormat.Bgra8Unorm, new PixelSize(84, 200)).IsSuccess);

        Pass pass = Read(rig.Fake.Plans.Single());
        Assert.Equal(1, pass.Passes);
        Assert.Equal(rig.Fake.Objects.GetId(rig.View(TextureFormat.Bgra8Unorm)), pass.Attachment.View);
        Assert.Equal((LoadOp.Clear, StoreOp.Store, new ColorValue(0f, 0f, 0f, 1f)), (pass.Attachment.Load, pass.Attachment.Store, pass.Attachment.ClearColor));
        Assert.Equal([CommandKind.SetPipeline, CommandKind.SetBindGroup, CommandKind.PushConstants, CommandKind.Draw], pass.Inside);
        Assert.Equal(rig.Ids(FakeBackendOperation.CreateGraphicsPipeline).Single(), pass.Pipeline);
        Assert.Equal((0, rig.Ids(FakeBackendOperation.CreateBindGroup).Single()), pass.Group);
        Assert.Equal((ShaderStages.Vertex, 0), pass.PushStages);
        Assert.Equal([32f, 95f, 20f, 10f, 84f, 200f], pass.Push);
        Assert.Equal(new DrawArguments(6), pass.Draw);

        // The first frame uploads the composited logo into the texture.
        Assert.Equal([(rig.Ids(FakeBackendOperation.CreateTexture)[0], new TextureRegion(0, 0, 40, 20))], pass.Uploads);
    }

    [Fact]
    public void Record_NewEncoding_ReplacesTextureAndUploads()
    {
        using Rig rig = new();
        using SplashRenderer renderer = rig.Create(TextureFormat.Rgba8UnormSrgb);
        Assert.True(rig.Frame(renderer, TextureFormat.Rgba8UnormSrgb).IsSuccess);
        Assert.True(rig.Frame(renderer, TextureFormat.Rgba8Unorm).IsSuccess);

        // A UNORM target after an sRGB one: a new texture and bind group, uploaded before the pass that samples them.
        ulong[] textures = rig.Ids(FakeBackendOperation.CreateTexture);
        Assert.Equal(2, textures.Length); // the logo in each encoding
        Pass second = Read(rig.Fake.Plans[1]);
        Assert.Equal([(textures[1], new TextureRegion(0, 0, 40, 20))], second.Uploads);
        Assert.Equal(rig.Ids(FakeBackendOperation.CreateBindGroup)[1], second.Group.Id);
        renderer.Dispose();
        rig.AssertNothingLive();
    }

    [Fact]
    public void Dispose_ReleasesAll()
    {
        using Rig rig = new();
        SplashRenderer renderer = rig.Create(TextureFormat.Rgba8Unorm);
        Assert.True(rig.Frame(renderer, TextureFormat.Rgba8Unorm).IsSuccess);
        Assert.True(rig.Frame(renderer, TextureFormat.Bgra8UnormSrgb).IsSuccess);
        renderer.Dispose();
        renderer.Dispose();
        rig.AssertNothingLive();
        Assert.Throws<ObjectDisposedException>(() => renderer.Record(default, rig.View(TextureFormat.Rgba8Unorm), new PixelSize(84, 200), TextureFormat.Rgba8Unorm));

        // Unregistered: a recovery doesn't call it, so the new device gets nothing.
        rig.LoseAndRecover().ThrowIfFailed();
        Assert.Empty(rig.Creations());
    }

    [Fact]
    public void DeviceLost_ThenRecreated_RecordsAgain()
    {
        using Rig rig = new();
        using SplashRenderer renderer = rig.Create(TextureFormat.Rgba8Unorm);
        Assert.True(rig.Frame(renderer, TextureFormat.Rgba8Unorm).IsSuccess);
        Assert.True(rig.Frame(renderer, TextureFormat.Bgra8Unorm).IsSuccess);
        FakeBackendDevice lost = rig.Fake;
        int before = lost.Calls.Count;

        rig.LoseAndRecover().ThrowIfFailed();

        // The lost device only waited and was disposed: nothing of the renderer's was destroyed through it.
        Assert.Equal([FakeBackendOperation.WaitIdle, FakeBackendOperation.Dispose], lost.Calls.Skip(before).Select(call => call.Operation));
        Assert.NotSame(lost, rig.Fake);
        Assert.Equal(Expected(pipelines: 2), rig.Creations());
        rig.NewTargets();
        Assert.True(rig.Frame(renderer, TextureFormat.Bgra8Unorm).IsSuccess);
        Pass pass = Read(rig.Fake.Plans.Single());
        Assert.Equal([(rig.Ids(FakeBackendOperation.CreateTexture)[0], new TextureRegion(0, 0, 40, 20))], pass.Uploads);
        Assert.Equal(rig.Ids(FakeBackendOperation.CreateGraphicsPipeline)[1], pass.Pipeline);
        Assert.Equal([CommandKind.SetPipeline, CommandKind.SetBindGroup, CommandKind.PushConstants, CommandKind.Draw], pass.Inside);
    }

    [Fact]
    public void OnDeviceLost_LiveDevice_DropsHandlesWithoutDeviceCalls()
    {
        using Rig rig = new();
        using SplashRenderer renderer = rig.Create(TextureFormat.Rgba8Unorm);
        Assert.True(rig.Frame(renderer, TextureFormat.Rgba8Unorm).IsSuccess);
        int live = rig.Device.Statistics.LiveObjects;
        int calls = rig.Fake.Calls.Count;

        // Called directly on a device that isn't lost, so a destroy through it would show: nothing reaches the device.
        renderer.OnDeviceLost(rig.Device);

        Assert.Equal(live, rig.Device.Statistics.LiveObjects);
        Assert.Equal(calls, rig.Fake.Calls.Count);
    }

    [Fact]
    public void RecreationFails_RecordUnavailableWithoutDeviceCalls()
    {
        using Rig rig = new();
        using SplashRenderer renderer = rig.Create(TextureFormat.Rgba8Unorm);
        rig.Backend.Script.FailNext(FakeBackendOperation.CreateGraphicsPipeline, new EngineError(ErrorKind.OutOfMemory, "No pipeline."));

        Result recovered = rig.LoseAndRecover();

        Assert.Equal(ErrorKind.OutOfMemory, recovered.Error.Kind);
        Assert.Equal(0, rig.Device.Statistics.LiveObjects);
        rig.NewTargets();
        int before = rig.Fake.Calls.Count;
        Result recorded = rig.Frame(renderer, TextureFormat.Rgba8Unorm);
        Assert.Equal(ErrorKind.Unavailable, recorded.Error.Kind);
        Assert.Equal(0, Read(rig.Fake.Plans.Single()).Passes);
        Assert.DoesNotContain(rig.Fake.Calls.Skip(before), call => call.Kind is not null);
    }

    [Theory]
    [MemberData(nameof(CreationSteps))]
    public void Create_StepFails_DestroysWhatItMade(FakeBackendOperation step)
    {
        using Rig rig = new();
        rig.Backend.Script.FailNext(step, new EngineError(ErrorKind.OutOfMemory, "Scripted."));

        Result<SplashRenderer> created = SplashRenderer.Create(rig.Device, Logo(), TextureFormat.Rgba8Unorm);

        Assert.Equal("Scripted.", created.Error.Message);
        rig.AssertNothingLive();
        rig.LoseAndRecover().ThrowIfFailed(); // never registered
        Assert.Empty(rig.Creations());
    }

    [Theory]
    [InlineData(FakeBackendOperation.CreateGraphicsPipeline, TextureFormat.Bgra8Unorm)]
    [InlineData(FakeBackendOperation.CreateTexture, TextureFormat.Rgba8UnormSrgb)]
    [InlineData(FakeBackendOperation.CreateBindGroup, TextureFormat.Bgra8UnormSrgb)]
    public void Record_NewFormatFails_RecordsNothingThenRetries(FakeBackendOperation step, TextureFormat format)
    {
        using Rig rig = new();
        using SplashRenderer renderer = rig.Create(TextureFormat.Rgba8Unorm);
        rig.Backend.Script.FailNext(step, new EngineError(ErrorKind.OutOfMemory, "Scripted."));

        Assert.Equal("Scripted.", rig.Frame(renderer, format).Error.Message);
        Assert.True(rig.Frame(renderer, format).IsSuccess);

        Assert.Equal([0, 1], rig.Fake.Plans.Select(plan => Read(plan).Passes));
        renderer.Dispose();
        rig.AssertNothingLive();
    }

    [Theory]
    [InlineData(TextureFormat.Rg8Unorm)]
    [InlineData(TextureFormat.R16Float)]
    [InlineData((TextureFormat)(-1))]
    public void Create_OtherFormat_Throws(TextureFormat format)
    {
        using Rig rig = new();
        Assert.Equal("format", Assert.Throws<ArgumentOutOfRangeException>(() => SplashRenderer.Create(rig.Device, Logo(), format)).ParamName);
        Assert.Throws<ArgumentNullException>(() => SplashRenderer.Create(null!, Logo(), TextureFormat.Rgba8Unorm));
        Assert.Throws<ArgumentNullException>(() => SplashRenderer.Create(rig.Device, null!, TextureFormat.Rgba8Unorm));
        Assert.Empty(rig.Creations());
    }

    [Theory]
    [InlineData(TextureFormat.Rg8Unorm, 84, 200, false)]
    [InlineData(TextureFormat.R16Float, 84, 200, false)]
    [InlineData(TextureFormat.Bgra8Unorm, 0, 200, false)]
    [InlineData(TextureFormat.Bgra8Unorm, 84, 0, false)]
    [InlineData(TextureFormat.Bgra8Unorm, 84, 200, true)]
    public void Record_Misuse_ThrowsBeforeAnyEffect(TextureFormat format, int width, int height, bool nullView)
    {
        using Rig rig = new();
        using SplashRenderer renderer = rig.Create(TextureFormat.Rgba8Unorm);
        int before = rig.Fake.Calls.Count;
        TextureViewHandle view = nullView ? default : rig.View(TextureFormat.Bgra8Unorm);
        Assert.Equal(FrameStatus.Ready, rig.Device.BeginFrame(out CommandList commands));

        ArgumentException thrown = Assert.ThrowsAny<ArgumentException>(() => renderer.Record(commands, view, new PixelSize(width, height), format));

        Assert.Equal(nullView ? "target" : width == 84 && height == 200 ? "format" : "size", thrown.ParamName);
        Assert.Equal(FrameStatus.Ready, rig.Device.SubmitFrame(commands));
        Assert.Equal(0, Read(rig.Fake.Plans.Single()).Passes);
        Assert.DoesNotContain(rig.Fake.Calls.Skip(before), call => call.Operation == FakeBackendOperation.CreateGraphicsPipeline);
    }

    [Fact]
    public void Record_SeenFormat_AllocatesNothing()
    {
        using Rig rig = new(recordPlans: false);
        using SplashRenderer renderer = rig.Create(TextureFormat.Bgra8UnormSrgb);
        PixelSize size = new(84, 200);
        TextureViewHandle view = rig.View(TextureFormat.Bgra8UnormSrgb);
        long allocated = 0;
        for (int frame = 0; frame < 20; frame++)
        {
            Assert.Equal(FrameStatus.Ready, rig.Device.BeginFrame(out CommandList commands));
            long before = GC.GetAllocatedBytesForCurrentThread();
            Result recorded = renderer.Record(commands, view, size, TextureFormat.Bgra8UnormSrgb);
            allocated += frame < 10 ? 0 : GC.GetAllocatedBytesForCurrentThread() - before; // the first 10 frames warm up
            Assert.True(recorded.IsSuccess);
            Assert.Equal(FrameStatus.Ready, rig.Device.SubmitFrame(commands));
        }

        Assert.Equal(0L, allocated);
    }

    [Fact]
    public void Shaders_EmbeddedSpirV16_MissingResourceThrows()
    {
        foreach (string name in new[] { SplashShaders.VertexResourceName, SplashShaders.FragmentResourceName })
        {
            ReadOnlySpan<byte> code = SplashShaders.Module(name, "test").Code.Span[0].Bytes.Span;
            Assert.Equal(0x07230203u, BinaryPrimitives.ReadUInt32LittleEndian(code)); // the SPIR-V magic number
            Assert.Equal(0x00010600u, BinaryPrimitives.ReadUInt32LittleEndian(code[4..])); // version 1.6
        }

        InvalidOperationException missing = Assert.Throws<InvalidOperationException>(() => SplashShaders.Load(null, "missing.spv"));
        Assert.Contains("missing.spv", missing.Message, StringComparison.Ordinal);
    }

    // A 40x20 logo with distinct, partly transparent pixels.
    internal static SplashLogo Logo()
    {
        byte[] rgba = new byte[40 * 20 * 4];
        for (int i = 0; i < rgba.Length; i++)
        {
            rgba[i] = (byte)((i * 7) + (i / 160));
        }

        return SplashLogo.FromRgba(40, 20, rgba);
    }

    private static Dictionary<FakeBackendOperation, int> Expected(int pipelines) => new()
    {
        [FakeBackendOperation.CreateShaderModule] = 2,
        [FakeBackendOperation.CreateBindGroupLayout] = 1,
        [FakeBackendOperation.CreatePipelineLayout] = 1,
        [FakeBackendOperation.CreateSampler] = 1,
        [FakeBackendOperation.CreateTexture] = 1,
        [FakeBackendOperation.CreateBuffer] = 1,
        [FakeBackendOperation.CreateBindGroup] = 1,
        [FakeBackendOperation.CreateGraphicsPipeline] = pipelines,
    };

    // The parts of a frame plan the tests check: the copies into textures, and the one pass (if any).
    private static Pass Read(RecordedPlan plan)
    {
        Pass pass = new();
        CommandReader reader = new(plan.Commands);
        bool inside = false;
        while (reader.MoveNext())
        {
            CommandKind kind = reader.Kind;
            inside = kind != CommandKind.EndRenderPass && (inside || kind == CommandKind.BeginRenderPass);
            if (inside && kind != CommandKind.BeginRenderPass)
            {
                pass.Inside.Add(kind);
            }

            switch (kind)
            {
                case CommandKind.CopyBufferToTexture:
                    pass.Uploads.Add((reader.Payload<CopyBufferTextureCommand>().Texture, reader.Payload<CopyBufferTextureCommand>().Region));
                    break;
                case CommandKind.BeginRenderPass:
                    pass.Passes++;
                    pass.Attachment = reader.Trailing<AttachmentCommand>().ToArray().Single();
                    break;
                case CommandKind.SetPipeline:
                    pass.Pipeline = reader.Payload<SetPipelineCommand>().Pipeline;
                    break;
                case CommandKind.SetBindGroup:
                    pass.Group = (reader.Payload<SetBindGroupCommand>().Index, reader.Payload<SetBindGroupCommand>().BindGroup);
                    break;
                case CommandKind.PushConstants:
                    pass.PushStages = (reader.Payload<PushConstantsCommand>().Stages, reader.Payload<PushConstantsCommand>().Offset);
                    pass.Push = MemoryMarshal.Cast<byte, float>(reader.Trailing<byte>()).ToArray();
                    break;
                case CommandKind.Draw:
                    pass.Draw = reader.Payload<DrawCommand>().Arguments;
                    break;
                default:
                    break;
            }
        }

        return pass;
    }

    private sealed class Pass
    {
        public int Passes { get; set; }

        public List<(ulong Texture, TextureRegion Region)> Uploads { get; } = [];

        public List<CommandKind> Inside { get; } = [];

        public AttachmentCommand Attachment { get; set; }

        public ulong Pipeline { get; set; }

        public (int Index, ulong Id) Group { get; set; }

        public (ShaderStages Stages, int Offset) PushStages { get; set; }

        public float[] Push { get; set; } = [];

        public DrawArguments Draw { get; set; }
    }

    // A device over the fake backend with an 84x200 target texture of each format; frames complete as the device waits.
    private sealed class Rig : IDisposable
    {
        private readonly Logger _logger = new(new LoggerOptions { Sinks = [] });
        private readonly TextureHandle[] _targets = new TextureHandle[4];
        private readonly HashSet<ulong> _targetIds = [];

        public Rig(bool recordPlans = true)
        {
            Backend = new FakeGraphicsBackend(new FakeBackendScript { RecordPlans = recordPlans });
            Device = GraphicsDevice.Create(Backend, new GraphicsDeviceOptions { Logger = _logger }).Value;
            NewTargets();
        }

        public FakeGraphicsBackend Backend { get; }

        public GraphicsDevice Device { get; }

        public FakeBackendDevice Fake => Backend.LastDevice!;

        // The default view of the target of a format (Rgba8Unorm and the next three).
        public TextureViewHandle View(TextureFormat format) => Device.GetDefaultView(_targets[format - TextureFormat.Rgba8Unorm]);

        // Targets on the current backend device (a recovery makes the old ones stale).
        public void NewTargets()
        {
            _targetIds.Clear();
            for (int i = 0; i < _targets.Length; i++)
            {
                _targets[i] = Device.CreateTexture(new TextureDescription
                {
                    Format = TextureFormat.Rgba8Unorm + i,
                    Width = 84,
                    Height = 200,
                    Usage = TextureUsage.ColorTarget,
                    DebugName = "target",
                }).Value;
                _ = _targetIds.Add(Fake.Objects.GetId(_targets[i]));
            }
        }

        public SplashRenderer Create(TextureFormat format) => SplashRenderer.Create(Device, Logo(), format).Value;

        // One frame: the renderer's Record into the target, then the submit.
        public Result Frame(SplashRenderer renderer, TextureFormat format, PixelSize? size = null)
        {
            Assert.Equal(FrameStatus.Ready, Device.BeginFrame(out CommandList commands));
            Result recorded = renderer.Record(commands, View(format), size ?? new PixelSize(84, 200), format);
            Assert.Equal(FrameStatus.Ready, Device.SubmitFrame(commands));
            return recorded;
        }

        // The creations on the current backend device, by operation: the targets and the default views (which come with
        // each texture) excluded.
        public Dictionary<FakeBackendOperation, int> Creations() => Fake.Calls
            .Where(call => call.Operation is >= FakeBackendOperation.CreateBuffer and <= FakeBackendOperation.CreateComputePipeline)
            .Where(call => call.Operation != FakeBackendOperation.CreateTextureView && !IsTarget(call))
            .GroupBy(call => call.Operation).ToDictionary(group => group.Key, group => group.Count());

        // The ids the current backend device returned for an operation, in order, the targets' excluded.
        public ulong[] Ids(FakeBackendOperation operation) => [.. Fake.Calls.Where(call => call.Operation == operation && !IsTarget(call)).Select(call => call.Id)];

        // A loss reported by WaitIdle, then Recover's result; the current backend device is the new one.
        public Result LoseAndRecover()
        {
            Backend.Script.FailNext(FakeBackendOperation.WaitIdle, new EngineError(ErrorKind.Unavailable, "Lost.", -4));
            Assert.Equal(ErrorKind.Unavailable, Device.WaitIdle().Error.Kind);
            return Device.Recover();
        }

        // Nothing but the targets left on the device (the leak check throws otherwise); then new targets.
        public void AssertNothingLive()
        {
            foreach (TextureHandle target in _targets)
            {
                Device.Destroy(target);
            }

            Device.ThrowIfLeaks();
            NewTargets();
        }

        public void Dispose()
        {
            Device.Dispose();
            _logger.Dispose();
        }

        // A target's creation on the current backend device (ids restart on each backend device).
        private bool IsTarget(FakeBackendCall call) => call.Operation == FakeBackendOperation.CreateTexture && _targetIds.Contains(call.Id);
    }
}
