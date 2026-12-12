using System;
using System.Linq;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
using BrutalEngine.Graphics;
using BrutalEngine.Graphics.Backend;
using BrutalEngine.Platform;
using BrutalEngine.Runtime;
using BrutalEngine.TestUtilities;
using BrutalEngine.World.Transforms;
using SpriteStress.Components;
using SpriteStress.Rendering;
using SpriteStress.Tests.Benchmark;
using Xunit;

namespace SpriteStress.Tests.Rendering;

/// <summary>The sprite renderer on the fake backend: what each frame records, what it stages, and its failure paths.</summary>
public sealed class SpriteRendererTests
{
    // 1,200 still sprites and 1,300 moving ones: two archetypes, each over several chunks.
    private const int Sprites = 2_500;
    private const int InstanceBytes = Sprites * 32;

    public static TheoryData<TextureFormat> SwapchainFormats =>
        [TextureFormat.Rgba8Unorm, TextureFormat.Rgba8UnormSrgb, TextureFormat.Bgra8Unorm, TextureFormat.Bgra8UnormSrgb];

    [Theory]
    [MemberData(nameof(SwapchainFormats))]
    public void Frame_OnePassOneDraw(TextureFormat format)
    {
        // Exactly the capacity: the inclusive bound draws every sprite.
        using SpriteRig rig = new(Sprites);
        Spawn(rig);
        long overflow = rig.Device.Statistics.UploadOverflowBytes;

        SpriteRig.Frame frame = rig.Run(format);

        // One pass, labelled, clearing the image's view; one pipeline (of the image's format: the device checks the
        // pipeline's target formats against the pass's at SetPipeline), one bind group, one draw of every sprite.
        BeginRenderPassCommand begin = frame.Single<BeginRenderPassCommand>(CommandKind.BeginRenderPass);
        Assert.Equal(rig.Device.CreateDebugLabel(SpriteRenderer.PassLabelName), begin.Label);
        Assert.Equal("SpriteStress.Sprites", SpriteRenderer.PassLabelName);
        AttachmentCommand attachment = Assert.Single(frame.Of(CommandKind.BeginRenderPass)[0].Attachments);
        Assert.Equal(rig.Backend.LastDevice!.Objects.GetId(rig.Image(format).View), attachment.View);
        Assert.Equal((LoadOp.Clear, StoreOp.Store, new ColorValue(0.0625f, 0.0625f, 0.125f, 1f)), (attachment.Load, attachment.Store, attachment.ClearColor));
        _ = frame.Single<SetPipelineCommand>(CommandKind.SetPipeline);
        Assert.Equal(0, frame.Single<SetBindGroupCommand>(CommandKind.SetBindGroup).Index);
        Assert.Equal(new DrawArguments(6, Sprites), frame.Single<DrawArguments>(CommandKind.Draw));
        Assert.Single(frame.Of(CommandKind.EndRenderPass));

        // One transient allocation of 32 bytes per sprite: the 64 KiB ring can't hold it, so it is exactly the overflow.
        Assert.Equal(InstanceBytes, rig.Device.Statistics.UploadOverflowBytes - overflow);

        // The projection of the 320x200 view, and the sRGB flag of the format.
        PushConstantsCommand push = frame.Single<PushConstantsCommand>(CommandKind.PushConstants);
        Assert.Equal((ShaderStages.Vertex, 0, 32), (push.Stages, push.Offset, push.Size));
        Assert.Equal(Push(320f, 200f, format is TextureFormat.Rgba8UnormSrgb or TextureFormat.Bgra8UnormSrgb), frame.Of(CommandKind.PushConstants)[0].Bytes);
    }

    [Fact]
    public void Frame_MostSprites_FitTheDefaultRing()
    {
        // 250,000 sprites, the --sprites maximum: 8,000,000 bytes, inside the default 8 MiB ring, so nothing overflows.
        using SpriteRig rig = new(SceneSpawner.MaxSprites, ringBytes: 8 << 20);
        rig.Spawn(SceneSpawner.MaxSprites);

        SpriteRig.Frame frame = rig.Run();

        Assert.Equal(new DrawArguments(6, 250_000), frame.Single<DrawArguments>(CommandKind.Draw));
        Assert.Equal(0, rig.Device.Statistics.UploadOverflowBytes);
        Assert.Equal(8_000_000, (long)SceneSpawner.MaxSprites * Unsafe.SizeOf<SpriteInstance>());
    }

    [Fact]
    public void Staging_MatchesWorld()
    {
        using SpriteRig rig = new(Sprites);
        Spawn(rig);

        // Neither component alone makes a sprite.
        _ = rig.World.Spawn(new WorldTransform2D { Matrix = Matrix3x2.Identity });
        _ = rig.World.Spawn(new SpriteTint { Rgba = 0x01020304 });
        SpriteInstance[] expected = rig.Expected();

        SpriteRig.Frame frame = rig.Run();

        Assert.Equal(Sprites, expected.Length);
        Assert.Equal(expected, rig.Renderer.Staged.ToArray());

        // The bound vertex buffer, the overflow block the frame made, holds the same bytes at the bound offset.
        SetVertexBufferCommand bound = frame.Single<SetVertexBufferCommand>(CommandKind.SetVertexBuffer);
        Assert.Equal(0, bound.Slot);
        byte[] block = Assert.Single(frame.NewBlocks, b => b.Length >= InstanceBytes);
        byte[] instances = block.AsSpan((int)bound.Offset, InstanceBytes).ToArray();
        Assert.Equal(MemoryMarshal.AsBytes(expected.AsSpan()).ToArray(), instances);

        // In the layout the shader reads: the matrix rows at 0, 8 and 16, the tint at 24, zero at 28.
        for (int i = 0; i < Sprites; i += 499)
        {
            Matrix3x2 m = expected[i].World;
            ReadOnlySpan<byte> bytes = instances.AsSpan(i * 32, 32);
            Assert.Equal([m.M11, m.M12, m.M21, m.M22, m.M31, m.M32], MemoryMarshal.Cast<byte, float>(bytes[..24]).ToArray());
            Assert.Equal(expected[i].Rgba, BitConverter.ToUInt32(bytes[24..28]));
            Assert.Equal(0u, BitConverter.ToUInt32(bytes[28..]));
        }

        Assert.Equal(32, Unsafe.SizeOf<SpriteInstance>());
    }

    [Fact]
    public void Steady_DoesNotAllocate()
    {
        // 10,000 sprites (the sample's default) in the default 8 MiB ring, with nothing recorded by the fake.
        using SpriteRig rig = new(10_000, ringBytes: 8 << 20, recordPlans: false);
        rig.Spawn(10_000);
        RenderTarget target = new(AcquireStatus.Acquired, rig.Image(TextureFormat.Bgra8UnormSrgb));
        long allocated = 0;

        // 10 warm-up frames make every frame slot's ring, then 1,000 measured frames of Extract and Record.
        for (int i = 0; i < 1_010; i++)
        {
            Assert.Equal(FrameStatus.Ready, rig.Device.BeginFrame(out CommandList commands));
            long before = GC.GetAllocatedBytesForCurrentThread();
            rig.Renderer.Extract(default);
            rig.Renderer.Record(default, commands, target);
            long after = GC.GetAllocatedBytesForCurrentThread();
            Assert.Equal(FrameStatus.Ready, rig.Device.SubmitFrame(commands));
            allocated += i >= 10 ? after - before : 0;
        }

        Assert.Equal(0, allocated);
        Assert.Equal(10_000, rig.Renderer.Staged.Length);
        Assert.DoesNotContain(rig.Log, entry => entry.Level >= LogLevel.Warning);
    }

    [Theory]
    [InlineData(AcquireStatus.Minimised)]
    [InlineData(AcquireStatus.Skipped)]
    [InlineData(AcquireStatus.SurfaceLost)]
    [InlineData(AcquireStatus.DeviceLost)]
    public void Record_NoImage_RecordsNothing(AcquireStatus status)
    {
        using SpriteRig rig = new(Sprites);
        Spawn(rig);

        SpriteRig.Frame frame = rig.Run(status: status);

        // No transient allocation either: the instances would overflow the 64 KiB ring.
        Assert.Empty(frame.Of(CommandKind.BeginRenderPass));
        Assert.Equal(0, rig.Device.Statistics.UploadOverflowBytes);
    }

    [Fact]
    public void Record_Recreated_Draws()
    {
        using SpriteRig rig = new(Sprites);
        Spawn(rig);

        SpriteRig.Frame frame = rig.Run(status: AcquireStatus.Recreated);

        Assert.Equal(new DrawArguments(6, Sprites), frame.Single<DrawArguments>(CommandKind.Draw));
    }

    [Fact]
    public void Record_NoSprites_ClearsWithoutDraw()
    {
        using SpriteRig rig = new(Sprites);

        SpriteRig.Frame frame = rig.Run();

        Assert.Equal(LoadOp.Clear, Assert.Single(Assert.Single(frame.Of(CommandKind.BeginRenderPass)).Attachments).Load);
        Assert.Empty(frame.Of(CommandKind.SetVertexBuffer));
        Assert.Empty(frame.Of(CommandKind.Draw));
    }

    [Fact]
    public void Record_TransientFails_ClearsWithoutDrawAndWarns()
    {
        using SpriteRig rig = new(Sprites);
        Spawn(rig);
        rig.Script.FailNext(FakeBackendOperation.CreateBuffer, new EngineError(ErrorKind.OutOfMemory, "scripted exhaustion"));

        SpriteRig.Frame failed = rig.Run();

        Assert.Single(failed.Of(CommandKind.BeginRenderPass));
        Assert.Empty(failed.Of(CommandKind.SetVertexBuffer));
        Assert.Empty(failed.Of(CommandKind.Draw));
        (LogLevel level, string message) = Assert.Single(rig.Log, entry => entry.Message.StartsWith("SpriteStress.Sprites:", StringComparison.Ordinal));
        Assert.Equal(LogLevel.Warning, level);
        Assert.Contains("no sprites this frame; the transient allocation failed: scripted exhaustion", message, StringComparison.Ordinal);

        // The next frame draws again.
        Assert.Equal(new DrawArguments(6, Sprites), rig.Run().Single<DrawArguments>(CommandKind.Draw));
    }

    [Theory]
    [InlineData(TextureFormat.Rg8Unorm)]
    [InlineData(TextureFormat.R16Float)]
    public void Record_NotASwapchainFormat_ThrowsAndRecordsNothing(TextureFormat format)
    {
        using SpriteRig rig = new(Sprites);
        Spawn(rig);

        ArgumentOutOfRangeException thrown = Assert.Throws<ArgumentOutOfRangeException>(() => rig.Run(format));

        Assert.Equal("format", thrown.ParamName);
        Assert.Contains("draws into Rgba8Unorm, Rgba8UnormSrgb, Bgra8Unorm or Bgra8UnormSrgb targets", thrown.Message, StringComparison.Ordinal);
        Assert.Empty(rig.LastFrame().Of(CommandKind.BeginRenderPass));
        Assert.Equal(0, rig.Device.Statistics.UploadOverflowBytes);
    }

    [Fact]
    public void Extract_MoreSpritesThanCapacity_Throws()
    {
        // One short: the moving sprites' last chunk doesn't fit after the still ones.
        using SpriteRig rig = new(Sprites - 1);
        Spawn(rig);
        SpriteInstance[] expected = rig.Expected();

        InvalidOperationException thrown = Assert.Throws<InvalidOperationException>(() => rig.Renderer.Extract(default));

        Assert.Equal("SpriteStress.Sprites: the world holds more than the 2499 sprites the renderer was made for.", thrown.Message);
        int staged = rig.Renderer.Staged.Length;
        Assert.InRange(staged, 1_200, Sprites - 2);
        Assert.Equal(expected[..staged], rig.Renderer.Staged.ToArray());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(int.MinValue)]
    public void Constructor_CapacityBelowOne_Throws(int capacity)
    {
        ArgumentOutOfRangeException thrown = Assert.Throws<ArgumentOutOfRangeException>(() => new SpriteRenderer(capacity));

        Assert.Equal("capacity", thrown.ParamName);
        Assert.Equal(capacity, thrown.ActualValue);
    }

    [Fact]
    public void Constructor_CapacityOne_DrawsOneSprite()
    {
        using SpriteRig rig = new(1);
        rig.Spawn(1);

        Assert.Equal(new DrawArguments(6, 1), rig.Run().Single<DrawArguments>(CommandKind.Draw));
    }

    [Theory]
    [InlineData(FakeBackendOperation.CreateShaderModule)]
    [InlineData(FakeBackendOperation.CreateBindGroupLayout)]
    [InlineData(FakeBackendOperation.CreatePipelineLayout)]
    [InlineData(FakeBackendOperation.CreateSampler)]
    [InlineData(FakeBackendOperation.CreateTexture)]
    [InlineData(FakeBackendOperation.CreateBuffer)]
    [InlineData(FakeBackendOperation.CreateBindGroup)]
    [InlineData(FakeBackendOperation.CreateGraphicsPipeline)]
    public void Initialize_StepFails_ReleasesEverything(FakeBackendOperation operation)
    {
        using SpriteRig rig = new(Sprites, initialize: false);
        int objects = rig.Device.Statistics.LiveObjects;
        rig.Script.FailNext(operation, new EngineError(ErrorKind.OutOfMemory, "scripted failure"));

        Result result = rig.Initialize();

        // The device's error unchanged; every object made before it destroyed, the staging memory freed.
        Assert.Equal((ErrorKind.OutOfMemory, "scripted failure"), (result.Error.Kind, result.Error.Message));
        Assert.Equal(objects, rig.Device.Statistics.LiveObjects);
        Assert.Equal(0, rig.RendererMemory.LiveAllocationCount);

        // Nothing is left behind that stops a second start.
        Assert.True(rig.Initialize().IsSuccess);
        rig.Spawn(3);
        Assert.Equal(new DrawArguments(6, 3), rig.Run().Single<DrawArguments>(CommandKind.Draw));
    }

    [Fact]
    public void Release_FreesEverything()
    {
        using SpriteRig rig = new(Sprites, initialize: false);
        int objects = rig.Device.Statistics.LiveObjects;
        Assert.True(rig.Initialize().IsSuccess);
        Assert.True(rig.Device.Statistics.LiveObjects > objects);

        rig.Renderer.Release();
        rig.Renderer.Release();

        Assert.Equal(objects, rig.Device.Statistics.LiveObjects);
        Assert.Equal(0, rig.RendererMemory.LiveAllocationCount);
    }

    [Fact]
    public void Game_DrawsTheScene()
    {
        // The game adds the renderer; the host starts it with the window's content size as the view and the sprite count
        // as its capacity, and stops it before the leak check. Two frames after the 120 splash frames.
        FakeGraphicsBackend backend = new(new FakeBackendScript { RecordPlans = true });
        using HeadlessHost host = SceneRuns.Host(backend, new WindowSize(320, 200));

        HostRunResult result = host.Run(new SpriteStressGame(new SampleOptions { Sprites = 37 }), 122);

        Assert.Equal(HostExitCode.Success, result.ExitCode);
        SpriteRig.Command[] commands = SpriteRig.Decode(backend.LastDevice!.Plans[^1]);
        Assert.Single(commands, c => c.Kind == CommandKind.Draw && (DrawArguments)c.Payload! == new DrawArguments(6, 37));
        int pass = Array.FindLastIndex(commands, c => c.Kind == CommandKind.BeginRenderPass && !((BeginRenderPassCommand)c.Payload!).Label.IsNull && c.Attachments[0].Load == LoadOp.Clear);
        Assert.True(pass >= 0);
        byte[] push = commands.Skip(pass).First(c => c.Kind == CommandKind.PushConstants).Bytes;
        Assert.Equal(Push(320f, 200f, false)[..24], push[..24]);
    }

    [Fact]
    public void DeviceLost_Recreated()
    {
        using SpriteRig rig = new(Sprites);
        Spawn(rig);
        _ = rig.Run();

        rig.LoseAndRecover();

        // On the new backend device: both shader modules, both layouts, the sampler, the texture, its bind group and a
        // pipeline per swapchain format.
        FakeBackendDevice fresh = rig.Backend.LastDevice!;
        FakeBackendOperation[] creations =
        [
            FakeBackendOperation.CreateShaderModule, FakeBackendOperation.CreateBindGroupLayout, FakeBackendOperation.CreatePipelineLayout,
            FakeBackendOperation.CreateSampler, FakeBackendOperation.CreateTexture, FakeBackendOperation.CreateBindGroup, FakeBackendOperation.CreateGraphicsPipeline,
        ];
        Assert.Equal([2, 1, 1, 1, 1, 1, 4], creations.Select(operation => fresh.Calls.Count(call => call.Operation == operation)));

        // The next frame draws again, with the new bind group and one of the new pipelines, and uploads the texture again:
        // its 16 x 16 RGBA texels are the frame's only upload.
        SpriteRig.Frame frame = rig.Run();

        Assert.Equal(new DrawArguments(6, Sprites), frame.Single<DrawArguments>(CommandKind.Draw));
        Assert.Equal(Created(fresh, FakeBackendOperation.CreateBindGroup).Single(), frame.Single<SetBindGroupCommand>(CommandKind.SetBindGroup).BindGroup);
        Assert.Contains(frame.Single<SetPipelineCommand>(CommandKind.SetPipeline).Pipeline, Created(fresh, FakeBackendOperation.CreateGraphicsPipeline));
        Assert.Equal(16 * 16 * 4, rig.Device.Statistics.UploadBytesLastFrame);
    }

    [Fact]
    public void Pipeline_ReadsInstancesInTheirLayout()
    {
        // The layout the shader's InstanceInput declares, at SpriteInstance's offsets: a swapped pair of matrix rows draws
        // this sample's square, symmetric sprites the same, so only this row sees it.
        using SpriteRig rig = new(1);

        GraphicsPipelineDescription description = rig.Renderer.Pipeline(TextureFormat.Bgra8UnormSrgb);

        VertexBufferLayout layout = Assert.Single(description.VertexBuffers.ToArray());
        Assert.Equal((32, VertexStepMode.Instance), (layout.Stride, layout.StepMode));
        VertexAttribute[] expected =
        [
            new(0, VertexFormat.Float32x2, 0), new(1, VertexFormat.Float32x2, 8), new(2, VertexFormat.Float32x2, 16), new(3, VertexFormat.Unorm8x4, 24),
        ];
        Assert.Equal(expected, layout.Attributes.ToArray());
        Assert.Equal((0, 24, 28), ((int)Marshal.OffsetOf<SpriteInstance>("World"), (int)Marshal.OffsetOf<SpriteInstance>("Rgba"), (int)Marshal.OffsetOf<SpriteInstance>("Reserved")));
        Assert.Equal(new ColorTargetState(TextureFormat.Bgra8UnormSrgb, BlendState.AlphaBlending), Assert.Single(description.ColorTargets.ToArray()));
    }

    [Theory]
    [InlineData(FakeBackendOperation.CreateGraphicsPipeline)]
    [InlineData(FakeBackendOperation.CreateDevice)]
    public void DeviceLost_RecoveryFails_ReleasesCleanly(FakeBackendOperation operation)
    {
        // A recovery that fails part-way (the renderer's pipelines) or before any owner runs (the backend device): the
        // renderer's handles went with the lost device, so neither the rollback nor the release destroys anything stale,
        // and the rig's leak checks at its disposal find nothing.
        using SpriteRig rig = new(Sprites);
        Spawn(rig);
        rig.LoseDevice();
        rig.Script.FailNext(operation, new EngineError(ErrorKind.OutOfMemory, "scripted failure"));

        Assert.True(rig.Device.Recover().IsFailure);

        rig.Renderer.Release();
    }

    [Fact]
    public void Release_Unregisters()
    {
        using SpriteRig rig = new(Sprites);
        rig.Renderer.Release();

        rig.LoseAndRecover();

        // A released renderer makes nothing on the recovered device (and the rig's leak checks find nothing).
        FakeBackendOperation[] creations =
        [
            FakeBackendOperation.CreateShaderModule, FakeBackendOperation.CreateBindGroupLayout, FakeBackendOperation.CreatePipelineLayout,
            FakeBackendOperation.CreateSampler, FakeBackendOperation.CreateTexture, FakeBackendOperation.CreateBindGroup, FakeBackendOperation.CreateGraphicsPipeline,
        ];
        Assert.DoesNotContain(rig.Backend.LastDevice!.Calls, call => creations.Contains(call.Operation));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void Game_DeviceLost_StaysSteady(int framesInFlight)
    {
        // A loss in the game's 20th frame. The renderer's first draw in each frame slot makes the slot's upload ring, after
        // the start and again on the recovered device, so it marks exactly those frames as not steady: framesInFlight each
        // time, and no ring lands in a steady frame.
        (HostRunResult run, int marked) = RunGame(framesInFlight, frame: 20, script: null);

        Assert.Equal(0, run.SteadyStateAllocatedBytes);
        Assert.Equal(2 * framesInFlight, marked);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public void Game_SurfaceLostAmongFirstDraws_LaterSlotsStillMarked(int framesInFlight)
    {
        // The game's second frame acquires no image (the surface is lost), so its slot draws for the first time only a
        // round later; the slots after it still get their first draw marked, and no ring lands in a steady frame.
        static void SurfaceLost(FakeBackendScript script) => script.SwapchainStatusNext(FakeBackendOperation.AcquireImage, SwapchainStatus.SurfaceLost, -1000000000);
        (HostRunResult run, int marked) = RunGame(framesInFlight, frame: 1, script: SurfaceLost);

        Assert.Equal(0, run.SteadyStateAllocatedBytes);
        Assert.Equal(framesInFlight, marked);
    }

    // The game (1,000 sprites) for 200 frames after the splash, with a probe that scripts the backend at the end of a
    // frame; the run's result and the frames the renderer marked as not steady.
    private static (HostRunResult Result, int Marked) RunGame(int framesInFlight, int frame, Action<FakeBackendScript>? script)
    {
        FakeGraphicsBackend backend = new(new FakeBackendScript { RecordCalls = false });
        using HeadlessHost host = BenchmarkRuns.Host(backend, new SampleOptions { Sprites = 1_000 }, framesInFlight);
        LossProbe probe = new(backend, frame, script);

        ProbedModules game = new(new SpriteStressGame(new SampleOptions { Sprites = 1_000 }), probe);

        HostRunResult result = host.Run(game, 120 + 200);

        Assert.Equal(HostExitCode.Success, result.ExitCode);
        Assert.True(probe.Lost);
        Assert.True(result.SteadyStateFrames >= 190, $"{result.SteadyStateFrames} steady-state frames");
        return (result, game.Renderer!.MarkedFrames);
    }

    private static ulong[] Created(FakeBackendDevice device, FakeBackendOperation operation) =>
        [.. device.Calls.Where(call => call.Operation == operation).Select(call => call.Id)];

    private static void Spawn(SpriteRig rig)
    {
        rig.Spawn(1_200);
        rig.Spawn(1_300, moving: true, seed: 5_000);
    }

    // The 32 push-constant bytes for a view: x' = 2x / width - 1, y' = 1 - 2y / height (row-vector convention), then the
    // sRGB flag and a zero.
    private static byte[] Push(float width, float height, bool srgb)
    {
        byte[] bytes = new byte[32];
        float[] matrix = [2f / width, 0f, 0f, -2f / height, -1f, 1f];
        MemoryMarshal.AsBytes(matrix.AsSpan()).CopyTo(bytes);
        bytes[24] = srgb ? (byte)1 : (byte)0;
        return bytes;
    }
}
