using System;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
using BrutalEngine.Core.Memory;
using BrutalEngine.Graphics;
using BrutalEngine.Rendering2D.Internal.Planning;
using BrutalEngine.Rendering2D.Tests.Planning;
using Xunit;

namespace BrutalEngine.Rendering2D.Tests.Rendering;

public sealed class Renderer2DTests
{
    // The members that throw after Dispose, by the name the thread and disposal rows call them with. The undefined mode and the
    // missing options show that the thread and disposal checks run before the argument check.
    public static TheoryData<string> MembersButDispose =>
        ["Device", "WhiteTexture", "GetLayerSort", "SetLayerSort", "SetLayerSort(undefined)", "CreateRetainedBatch", "CreateRetainedBatch(null)", "Prepare", "Record"];

    public static TheoryData<string> Members => ["Create", "Dispose", .. MembersButDispose.Select(row => row.Data)];

    [Theory]
    [InlineData("options")]
    [InlineData("Device")]
    [InlineData("Logger")]
    [InlineData("MaxInstancesPerFrame")]
    [InlineData("MaxViews")]
    [InlineData("SpriteFilter")]
    public void Create_BadOptions_ThrowsBeforeTheDeviceChecks(string option)
    {
        // The device can't serve a renderer either, so an exception shows that the options are checked first.
        using RendererRig rig = new(pushConstantBytes: 0);
        rig.LoseDevice();
        Renderer2DOptions options = option switch
        {
            "options" => null!,
            "Device" => rig.Options with { Device = null! },
            "Logger" => rig.Options with { Logger = null! },
            "MaxInstancesPerFrame" => rig.Options with { MaxInstancesPerFrame = 0 },
            "MaxViews" => rig.Options with { MaxViews = 0 },
            _ => rig.Options with { SpriteFilter = (Filter)2 },
        };

        ArgumentException e = Assert.ThrowsAny<ArgumentException>(() => rig.Create(options));

        Assert.Equal("options", e.ParamName);
        Assert.Contains(option, e.Message, StringComparison.Ordinal);
        AssertNothingMade(rig);
    }

    [Theory]
    [InlineData(true, 128, ErrorKind.Unavailable, "the device is lost")]
    [InlineData(true, 63, ErrorKind.Unavailable, "the device is lost")]
    [InlineData(false, 0, ErrorKind.Unsupported, "MaxPushConstantBytes is 0, and a sprite draw needs 64.")]
    [InlineData(false, 63, ErrorKind.Unsupported, "MaxPushConstantBytes is 63, and a sprite draw needs 64.")]
    // The smallest limit that serves.
    [InlineData(false, 64, null, "")]
    public void Create_DeviceCantServe_Fails(bool lost, int pushConstantBytes, ErrorKind? expected, string message)
    {
        using RendererRig rig = new(pushConstantBytes);
        if (lost)
        {
            rig.LoseDevice();
        }

        Result<Renderer2D> created = rig.Create(rig.Options);

        if (expected is null)
        {
            Assert.True(created.IsSuccess, created.ToString());
            return;
        }

        Assert.False(created.IsSuccess);
        Assert.Equal(expected, created.Error.Kind);
        Assert.Contains(message, created.Error.Message, StringComparison.Ordinal);
        AssertNothingMade(rig);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(12)]
    public void Create_GpuObjectFails_ReturnsTheDevicesError(int step)
    {
        using RendererRig rig = new();
        rig.Recorder.FailAt = step;

        Result<Renderer2D> created = rig.Create(rig.Options);

        Assert.Equal(rig.Recorder.Error, created.Error);
        Assert.Equal(0, rig.RendererMemory.TotalAllocations);
        Assert.Equal(0, rig.Device.Statistics.LiveObjects);
    }

    [Fact]
    public void Create_RecoveredDevice_Succeeds()
    {
        using RendererRig rig = new();
        rig.LoseDevice();
        Assert.True(rig.Device.Recover().IsSuccess);

        Assert.Same(rig.Device, rig.Renderer.Device);
    }

    [Theory]
    [InlineData("Device")]
    [InlineData("Logger")]
    public void Create_DisposedDependency_Throws(string option)
    {
        using RendererRig rig = new();
        GraphicsDevice device = GraphicsDevice.Create(rig.Backend, new GraphicsDeviceOptions { Logger = rig.Options.Logger }).Value;
        device.Dispose();
        Logger logger = new(new LoggerOptions { Sinks = [] });
        logger.Dispose();
        Renderer2DOptions options = option == "Device" ? rig.Options with { Device = device } : rig.Options with { Logger = logger };

        ObjectDisposedException e = Assert.Throws<ObjectDisposedException>(() => rig.Create(options));

        Assert.EndsWith(option, e.ObjectName, StringComparison.Ordinal);
        AssertNothingMade(rig);
    }

    [Fact]
    public void Create_OutOfMemory_LeaksNothing()
    {
        using RendererRig rig = new();
        _ = rig.Renderer;
        long blocks = rig.RendererMemory.TotalAllocations;
        Assert.NotEqual(0, blocks);
        int objects = rig.Device.Statistics.LiveObjects;

        for (int succeeded = 0; succeeded < blocks; succeeded++)
        {
            PlanningAllocator allocator = new() { FailAfter = succeeded };

            Exception thrown = Assert.ThrowsAny<OutOfMemoryException>(() => rig.Create(rig.Options with { Allocator = allocator }));

            Assert.Same(allocator.Failure, thrown);
            Assert.Equal(succeeded, allocator.TotalAllocations);
            allocator.ThrowIfLeaks();
            Assert.Equal(objects, rig.Device.Statistics.LiveObjects);
        }
    }

    [Fact]
    public void Create_TakesMemoryForEverySprite()
    {
        using RendererRig rig = new();

        // The documented 28 bytes per sprite, without the fixed part.
        Assert.Equal(999 * 28, LiveBytes(1_000) - LiveBytes(1));

        // And the documented 300 or so managed bytes per view, with its place in the drawing order and its target's size.
        Assert.InRange(Unsafe.SizeOf<PlannedView>() + sizeof(int) + Unsafe.SizeOf<TargetSize>(), 280, 320);

        long LiveBytes(int sprites)
        {
            TrackingAllocator memory = new(new HeapAllocator(), "renderer");
            using Renderer2D renderer = Renderer2D.Create(rig.Options with { Allocator = memory, MaxInstancesPerFrame = sprites }).Value;
            return memory.LiveBytes;
        }
    }

    [Fact]
    public void Create_NoAllocator_UsesItsOwn()
    {
        using RendererRig rig = new();

        Renderer2D renderer = rig.Create(rig.Options with { Allocator = null }).Value;

        Assert.Same(rig.Device, renderer.Device);
        Assert.Equal(0, rig.RendererMemory.TotalAllocations);
    }

    [Fact]
    public void Create_TakesItsLogCategory()
    {
        using RendererRig rig = new();
        rig.Renderer.Log.Information($"A message.");

        Assert.Equal((LogLevel.Information, "Rendering2D", "A message."), rig.Log[^1]);
    }

    [Fact]
    public void LayerSort_IsPerLayer()
    {
        using RendererRig rig = new();
        var expected = new LayerSortMode[64];
        Assert.Equal(expected, Modes(rig.Renderer));

        for (int layer = 0; layer < expected.Length; layer++)
        {
            expected[layer] = layer % 2 == 0 ? LayerSortMode.YSort : LayerSortMode.Submission;
            rig.Renderer.SetLayerSort(new RenderLayer(layer), expected[layer]);
            Assert.Equal(expected, Modes(rig.Renderer));
        }

        expected[40] = LayerSortMode.Batched;
        rig.Renderer.SetLayerSort(new RenderLayer(40), LayerSortMode.Batched);
        Assert.Equal(expected, Modes(rig.Renderer));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(3)]
    public void SetLayerSort_UndefinedMode_ThrowsAndChangesNothing(int mode)
    {
        using RendererRig rig = new();
        rig.Renderer.SetLayerSort(new RenderLayer(5), LayerSortMode.YSort);
        LayerSortMode[] before = Modes(rig.Renderer);

        ArgumentOutOfRangeException e = Assert.Throws<ArgumentOutOfRangeException>(
            () => rig.Renderer.SetLayerSort(new RenderLayer(5), (LayerSortMode)mode));

        Assert.Equal("mode", e.ParamName);
        Assert.Equal((LayerSortMode)mode, e.ActualValue);
        Assert.Equal(before, Modes(rig.Renderer));
    }

    [Fact]
    public void LayerSort_DoesNotAllocate()
    {
        using RendererRig rig = new();
        _ = Exercise(rig.Renderer, 3);
        GC.Collect();
        long before = GC.GetAllocatedBytesForCurrentThread();

        long checksum = Exercise(rig.Renderer, 1_000);

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0, allocated);
        Assert.NotEqual(0, checksum);
    }

    [Theory]
    [MemberData(nameof(Members))]
    public void OtherThread_Throws(string member)
    {
        using RendererRig rig = new();
        Renderer2D renderer = rig.Renderer;
        (int Live, long Total) memory = Memory();

        AssertWrongThread();

        // Nothing changed, by Dispose and SetLayerSort included.
        Assert.Equal(memory, Memory());
        Assert.All(Modes(renderer), mode => Assert.Equal(LayerSortMode.Batched, mode));

        // The thread check comes before the disposal check.
        renderer.Dispose();
        AssertWrongThread();

        (int Live, long Total) Memory() => (rig.RendererMemory.LiveAllocations, rig.RendererMemory.TotalAllocations);

        void AssertWrongThread()
        {
            WrongThreadException e = Assert.IsType<WrongThreadException>(RunOnOtherThread(() => Call(rig, renderer, member)));
            string api = member.Split('(')[0];
            Assert.Equal(member == "Create" ? "GraphicsDevice.IsLost" : $"Renderer2D.{api}", e.ApiName);
            Assert.Equal(Environment.CurrentManagedThreadId, e.ExpectedThreadId);
        }
    }

    [Theory]
    [MemberData(nameof(MembersButDispose))]
    public void AfterDispose_Throws(string member)
    {
        using RendererRig rig = new();
        rig.Renderer.Dispose();

        ObjectDisposedException e = Assert.Throws<ObjectDisposedException>(() => Call(rig, rig.Renderer, member));

        Assert.Equal(typeof(Renderer2D).FullName, e.ObjectName);
    }

    [Fact]
    public void Dispose_FreesEverything()
    {
        using RendererRig rig = new();
        Renderer2D renderer = rig.Renderer;
        Assert.NotEqual(0, rig.RendererMemory.LiveAllocations);
        Assert.NotEqual(0, rig.Device.Statistics.LiveObjects);

        renderer.Dispose();
        rig.RendererMemory.ThrowIfLeaks();
        rig.Device.ThrowIfLeaks();
        renderer.Dispose();

        // The device and the allocator still work: the device submits a frame, and both serve another renderer.
        Assert.Equal(FrameStatus.Ready, rig.Device.BeginFrame(out CommandList commands));
        Assert.Equal(FrameStatus.Ready, rig.Device.SubmitFrame(commands));
        _ = rig.Create(rig.Options).Value;
        Assert.NotEqual(0, rig.RendererMemory.LiveAllocations);
    }

    [Fact]
    public void WhiteTexture_FollowsTheDevice()
    {
        using RendererRig rig = new();
        TextureViewHandle first = rig.Renderer.WhiteTexture;
        rig.Renderer.SetLayerSort(new RenderLayer(5), LayerSortMode.YSort);
        LayerSortMode[] modes = Modes(rig.Renderer);
        Assert.Equal(rig.Device.GetDefaultView(rig.Recorder.All<TextureViewDescription>()[0].Texture), first);

        rig.LoseDevice();
        Assert.Equal(default, rig.Renderer.WhiteTexture);
        Assert.True(rig.Device.Recover().IsSuccess);

        TextureViewHandle second = rig.Renderer.WhiteTexture;
        Assert.NotEqual(first, second);
        Assert.Equal(rig.Device.GetDefaultView(rig.Recorder.All<TextureViewDescription>()[1].Texture), second);
        Assert.Equal(modes, Modes(rig.Renderer));

        rig.LoseDevice();
        rig.Recorder.FailAt = rig.Recorder.Created.Count;
        Assert.Equal(rig.Recorder.Error, rig.Device.Recover().Error);
        Assert.False(rig.Device.IsLost);
        Assert.Equal(default, rig.Renderer.WhiteTexture);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Dispose_AfterALoss_FreesEverything(bool recovered)
    {
        using RendererRig rig = new();
        Renderer2D renderer = rig.Renderer;
        rig.LoseDevice();
        if (recovered)
        {
            Assert.True(rig.Device.Recover().IsSuccess);
        }

        renderer.Dispose();

        rig.RendererMemory.ThrowIfLeaks();
        rig.Device.ThrowIfLeaks();
    }

    // The checks come before anything is made: no memory, and nothing asked of the backend.
    private static void AssertNothingMade(RendererRig rig)
    {
        Assert.Equal(0, rig.RendererMemory.TotalAllocations);
        Assert.Empty(rig.Recorder.Created);
    }

    private static LayerSortMode[] Modes(Renderer2D renderer) =>
        [.. Enumerable.Range(0, 64).Select(layer => renderer.GetLayerSort(new RenderLayer(layer)))];

    // Every member documented as allocating nothing.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static long Exercise(Renderer2D renderer, int rounds)
    {
        long checksum = 0;
        for (int i = 0; i < rounds; i++)
        {
            var layer = new RenderLayer(i % 64);
            renderer.SetLayerSort(layer, (LayerSortMode)(i % 3));
            checksum += (int)renderer.GetLayerSort(layer) + (renderer.Device is null || renderer.WhiteTexture.IsNull ? 0 : 1);
        }

        return checksum;
    }

    private static void Call(RendererRig rig, Renderer2D renderer, string member)
    {
        switch (member)
        {
            case "Create":
                _ = Renderer2D.Create(rig.Options);
                break;
            case "Device":
                _ = renderer.Device;
                break;
            case "WhiteTexture":
                _ = renderer.WhiteTexture;
                break;
            case "GetLayerSort":
                _ = renderer.GetLayerSort(default);
                break;
            case "SetLayerSort":
                renderer.SetLayerSort(default, LayerSortMode.YSort);
                break;
            case "SetLayerSort(undefined)":
                renderer.SetLayerSort(default, (LayerSortMode)3);
                break;
            case "CreateRetainedBatch":
                _ = renderer.CreateRetainedBatch(new RetainedBatch2DOptions { Capacity = 1 });
                break;
            case "CreateRetainedBatch(null)":
                _ = renderer.CreateRetainedBatch(null!);
                break;
            case "Prepare":
                renderer.Prepare(new RenderView2D[1]);
                break;
            case "Record":
                _ = renderer.Record(default, []);
                break;
            case "Dispose":
                renderer.Dispose();
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(member), member, "Not a Renderer2D member.");
        }
    }

    // Runs an action on a new thread and returns what it threw, or null.
    private static Exception? RunOnOtherThread(Action action)
    {
        Exception? failure = null;
        Thread thread = new(() => failure = Record.Exception(action));
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(30)), "The other thread didn't finish.");
        return failure;
    }
}
