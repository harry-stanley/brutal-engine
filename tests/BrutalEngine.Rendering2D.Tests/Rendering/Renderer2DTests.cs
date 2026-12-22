using System;
using System.Linq;
using System.Threading;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
using BrutalEngine.Core.Memory;
using BrutalEngine.Graphics;
using BrutalEngine.Rendering2D.Tests.Planning;
using Xunit;

namespace BrutalEngine.Rendering2D.Tests.Rendering;

public sealed class Renderer2DTests
{
    // The members that throw after Dispose, by the name the thread and disposal rows call them with.
    public static TheoryData<string> MembersButDispose => ["Device"];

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

        ArgumentException e = Assert.ThrowsAny<ArgumentException>(() => Renderer2D.Create(options));

        Assert.Equal("options", e.ParamName);
        Assert.Contains(option, e.Message, StringComparison.Ordinal);
        Assert.Equal(0, rig.RendererMemory.TotalAllocations);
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

        Result<Renderer2D> created = Renderer2D.Create(rig.Options);

        if (expected is null)
        {
            created.Value.Dispose();
            return;
        }

        Assert.False(created.IsSuccess);
        Assert.Equal(expected, created.Error.Kind);
        Assert.Contains(message, created.Error.Message, StringComparison.Ordinal);
        Assert.Equal(0, rig.RendererMemory.TotalAllocations);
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

        ObjectDisposedException e = Assert.Throws<ObjectDisposedException>(() => Renderer2D.Create(options));

        Assert.EndsWith(option, e.ObjectName, StringComparison.Ordinal);
        Assert.Equal(0, rig.RendererMemory.TotalAllocations);
    }

    [Fact]
    public void Create_OutOfMemory_LeaksNothing()
    {
        using RendererRig rig = new();
        _ = rig.Renderer;
        long blocks = rig.RendererMemory.TotalAllocations;
        Assert.NotEqual(0, blocks);

        for (int succeeded = 0; succeeded < blocks; succeeded++)
        {
            PlanningAllocator allocator = new() { FailAfter = succeeded };

            Exception thrown = Assert.ThrowsAny<OutOfMemoryException>(() => Renderer2D.Create(rig.Options with { Allocator = allocator }));

            Assert.Same(allocator.Failure, thrown);
            Assert.Equal(succeeded, allocator.TotalAllocations);
            allocator.ThrowIfLeaks();
        }
    }

    [Fact]
    public void Create_TakesMemoryForEverySprite()
    {
        using RendererRig rig = new();

        // The documented 24 bytes per sprite, without the fixed part.
        Assert.Equal(999 * 24, LiveBytes(1_000) - LiveBytes(1));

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

        using Renderer2D renderer = Renderer2D.Create(rig.Options with { Allocator = null }).Value;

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

    [Theory]
    [MemberData(nameof(Members))]
    public void OtherThread_Throws(string member)
    {
        using RendererRig rig = new();
        Renderer2D renderer = rig.Renderer;
        (int Live, long Total) memory = Memory();

        AssertWrongThread();

        // Nothing changed, by Dispose included.
        Assert.Equal(memory, Memory());

        // The thread check comes before the disposal check.
        renderer.Dispose();
        AssertWrongThread();

        (int Live, long Total) Memory() => (rig.RendererMemory.LiveAllocations, rig.RendererMemory.TotalAllocations);

        void AssertWrongThread()
        {
            WrongThreadException e = Assert.IsType<WrongThreadException>(RunOnOtherThread(() => Call(rig, renderer, member)));
            Assert.Equal(member == "Create" ? "GraphicsDevice.IsLost" : $"Renderer2D.{member}", e.ApiName);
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
        int deviceCalls = rig.Backend.LastDevice!.Calls.Count;
        Assert.NotEqual(0, rig.RendererMemory.LiveAllocations);

        renderer.Dispose();
        rig.RendererMemory.ThrowIfLeaks();
        renderer.Dispose();
        Assert.Equal(deviceCalls, rig.Backend.LastDevice.Calls.Count);

        // The device and the allocator still work: the device submits a frame, and both serve another renderer.
        Assert.Equal(FrameStatus.Ready, rig.Device.BeginFrame(out CommandList commands));
        Assert.Equal(FrameStatus.Ready, rig.Device.SubmitFrame(commands));
        using Renderer2D second = Renderer2D.Create(rig.Options).Value;
        Assert.NotEqual(0, rig.RendererMemory.LiveAllocations);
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
