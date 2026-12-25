using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
using BrutalEngine.Graphics;
using BrutalEngine.Rendering2D.Materials;
using BrutalEngine.Rendering2D.Tests.Rendering;
using Xunit;

namespace BrutalEngine.Rendering2D.Tests.Materials;

public sealed class MaterialSet2DTests
{
    [Theory]
    [InlineData("options", 4096)]
    [InlineData("Renderer", 4096)]
    [InlineData("MaxMaterials", int.MinValue)]
    [InlineData("MaxMaterials", 0)]
    [InlineData("MaxMaterials", 65_536)]
    [InlineData("MaxMaterials", int.MaxValue)]
    [InlineData(null, 1)]
    [InlineData(null, 65_535)]
    public void Create_ChecksItsOptions(string? refused, int maxMaterials)
    {
        using RendererRig rig = new();
        MaterialSet2DOptions options = new() { Renderer = rig.Renderer };
        Assert.Equal((null, 4096), (options.Logger, options.MaxMaterials));
        options = options with { MaxMaterials = maxMaterials };
        if (refused is null)
        {
            MaterialSet2D set = MaterialSet2D.Create(options).Value;
            Assert.Same(rig.Renderer, set.Renderer);
            Assert.Same(set, rig.Renderer.Materials);
            return;
        }

        // The renderer can't have a set either, so the exception shows that the options are checked first.
        rig.Renderer.Dispose();
        options = refused switch
        {
            "options" => null!,
            "Renderer" => options with { Renderer = null! },
            _ => options,
        };

        ArgumentException e = Assert.ThrowsAny<ArgumentException>(() => MaterialSet2D.Create(options));

        Assert.Equal("options", e.ParamName);
        if (e is ArgumentOutOfRangeException range)
        {
            Assert.Equal(("MaxMaterials", maxMaterials), (refused, range.ActualValue));
            Assert.Contains("MaterialSet2DOptions.MaxMaterials must be from 1 to 65,535.", e.Message, StringComparison.Ordinal);
        }
        else
        {
            Assert.IsType<ArgumentNullException>(e);
            Assert.Contains(refused == "options" ? "options" : "MaterialSet2DOptions.Renderer", e.Message, StringComparison.Ordinal);
            Assert.NotEqual("MaxMaterials", refused);
        }

        Assert.Null(rig.Renderer.Materials);
    }

    [Fact]
    public void SecondSet_Throws()
    {
        using RendererRig rig = new();
        using Logger disposed = new(new LoggerOptions { Sinks = [] });
        disposed.Dispose();
        MaterialSet2DOptions options = new() { Renderer = rig.Renderer };
        MaterialSet2D first = MaterialSet2D.Create(options).Value;

        // The device is checked before the set the renderer has, and the logger after it.
        rig.LoseDevice();
        Assert.Equal(ErrorKind.Unavailable, MaterialSet2D.Create(options).Error.Kind);
        Assert.True(rig.Device.Recover().IsSuccess);
        InvalidOperationException e = Assert.Throws<InvalidOperationException>(() => MaterialSet2D.Create(options with { Logger = disposed }));
        Assert.Contains("already has a material set", e.Message, StringComparison.Ordinal);
        Assert.Same(first, rig.Renderer.Materials);
        Assert.Same(rig.Renderer, first.Renderer);

        // Another renderer of the device has a set of its own.
        Renderer2D other = rig.Create(rig.Options).Value;
        MaterialSet2D others = MaterialSet2D.Create(options with { Renderer = other }).Value;
        Assert.Same(others, other.Materials);

        first.Dispose();
        Assert.Null(rig.Renderer.Materials);
        MaterialSet2D second = MaterialSet2D.Create(options).Value;
        Assert.Same(rig.Renderer, second.Renderer);

        // Disposing the first once more leaves the second alone.
        first.Dispose();
        Assert.Same(second, rig.Renderer.Materials);
        Assert.Same(others, other.Materials);
    }

    [Theory]
    [InlineData("lost device")]
    [InlineData("lost device, disposed logger")]
    [InlineData("disposed renderer, lost device")]
    [InlineData("disposed device")]
    [InlineData("other thread")]
    [InlineData("disposed logger")]
    [InlineData("full logger")]
    public void Create_Fails_LinksNothing(string failure)
    {
        using RendererRig rig = new();
        using Logger logger = new(new LoggerOptions { Sinks = [] });
        Renderer2D renderer = rig.Renderer;
        MaterialSet2DOptions options = new() { Renderer = renderer, Logger = logger };
        switch (failure)
        {
            case "lost device":
                rig.LoseDevice();
                AssertUnavailable();
                break;
            case "lost device, disposed logger":
                rig.LoseDevice();
                logger.Dispose();
                AssertUnavailable();
                break;
            case "disposed renderer, lost device":
                rig.LoseDevice();
                renderer.Dispose();
                AssertDisposed(typeof(Renderer2D));
                break;
            case "disposed device":
                (GraphicsDevice device, renderer) = NewDevice(rig);
                device.Dispose();
                options = options with { Renderer = renderer };
                AssertDisposed(typeof(GraphicsDevice));
                Assert.Throws<ObjectDisposedException>(renderer.Dispose);
                break;
            case "other thread":
                WrongThreadException wrong = Assert.IsType<WrongThreadException>(RunOnOtherThread(() => MaterialSet2D.Create(options)));
                Assert.Equal("Renderer2D.Device", wrong.ApiName);
                break;
            case "disposed logger":
                logger.Dispose();
                AssertDisposed(typeof(Logger));
                break;
            default:
                for (int i = 0; i < 1024; i++)
                {
                    _ = logger.CreateCategory($"Category{i}");
                }

                InvalidOperationException e = Assert.Throws<InvalidOperationException>(() => MaterialSet2D.Create(options));
                Assert.Contains("'Rendering2D.Materials' was not created", e.Message, StringComparison.Ordinal);
                break;
        }

        Assert.Null(renderer.Materials);
        if (failure.StartsWith("disposed renderer", StringComparison.Ordinal) || failure == "disposed device")
        {
            return;
        }

        // With what was wrong put right, the renderer gets its set.
        if (rig.Device.IsLost)
        {
            Assert.True(rig.Device.Recover().IsSuccess);
        }

        MaterialSet2D set = MaterialSet2D.Create(options with { Logger = null }).Value;
        Assert.Same(set, renderer.Materials);

        void AssertUnavailable()
        {
            Result<MaterialSet2D> created = MaterialSet2D.Create(options);
            Assert.False(created.IsSuccess);
            Assert.Equal(ErrorKind.Unavailable, created.Error.Kind);
            Assert.Contains("MaterialSet2D.Create: the device is lost", created.Error.Message, StringComparison.Ordinal);
        }

        void AssertDisposed(Type type) =>
            Assert.Equal(type.FullName, Assert.Throws<ObjectDisposedException>(() => MaterialSet2D.Create(options)).ObjectName);
    }

    // The logger keeps what a sink throws to itself, all but an OutOfMemoryException.
    [Theory]
    [InlineData("quiet", true)]
    [InlineData("quiet", false)]
    [InlineData("throws", true)]
    [InlineData("throws", false)]
    [InlineData("out of memory", true)]
    [InlineData("out of memory", false)]
    public void RendererDisposedFirst_DisposesTheSet(string sink, bool hasLogger)
    {
        using RendererRig rig = new();
        Exception? thrown = sink switch
        {
            "quiet" => null,
            "throws" => new InvalidOperationException("The sink's own."),
            _ => new InsufficientMemoryException("The sink's own."),
        };
        Renderer2D? renderer = null;
        MaterialSet2D? set = null;
        List<(LogLevel, string, string)> lines = [];
        List<(bool, bool)> disposedBefore = [];
        using Logger logger = new(new LoggerOptions { Sinks = [new RendererRig.ListSink(lines), new CallbackSink(Observe)] });
        renderer = rig.Create(hasLogger ? rig.Options : rig.Options with { Logger = logger }).Value;
        set = MaterialSet2D.Create(new MaterialSet2DOptions { Renderer = renderer, Logger = hasLogger ? logger : null }).Value;
        int others = rig.Log.Count;

        Exception? escaped = Record.Exception(renderer.Dispose);

        Assert.Same(sink == "out of memory" ? thrown : null, escaped);
        Assert.True(IsDisposed(() => set.Renderer) && IsDisposed(() => renderer.Device));
        Assert.Null(renderer.Materials);
        rig.RendererMemory.ThrowIfLeaks();
        rig.Device.ThrowIfLeaks();

        // One warning, after both were disposed. The later calls add none.
        set.Dispose();
        renderer.Dispose();
        (LogLevel level, string category, string message) = Assert.Single(lines);
        Assert.Equal((LogLevel.Warning, hasLogger ? "Rendering2D.Materials" : "Rendering2D"), (level, category));
        Assert.Contains("The material set was disposed with its renderer.", message, StringComparison.Ordinal);
        Assert.Equal([(true, true)], disposedBefore);
        Assert.Equal(others, rig.Log.Count);

        void Observe()
        {
            disposedBefore.Add((IsDisposed(() => set!.Renderer), IsDisposed(() => renderer!.Device)));
            if (thrown is not null)
            {
                throw thrown;
            }
        }
    }

    [Fact]
    public void RendererDisposedFirst_LostDevice_DisposesTheSet()
    {
        using RendererRig rig = new();
        MaterialSet2D set = MaterialSet2D.Create(new MaterialSet2DOptions { Renderer = rig.Renderer }).Value;
        rig.LoseDevice();
        int lines = rig.Log.Count;

        rig.Renderer.Dispose();

        Assert.True(IsDisposed(() => set.Renderer));
        Assert.Null(rig.Renderer.Materials);
        Assert.Contains("The material set was disposed", Assert.Single(rig.Log[lines..]).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void SetDisposedFirst_LogsNothing()
    {
        using RendererRig rig = new();
        MaterialSet2D set = MaterialSet2D.Create(new MaterialSet2DOptions { Renderer = rig.Renderer }).Value;
        int lines = rig.Log.Count;

        set.Dispose();
        rig.Renderer.Dispose();

        Assert.Equal(lines, rig.Log.Count);
    }

    [Fact]
    public void Registration_EndsWithTheSet()
    {
        using RendererRig rig = new();
        int owners = OwnerCount(rig.Renderer.Device);

        MaterialSet2D set = MaterialSet2D.Create(new MaterialSet2DOptions { Renderer = rig.Renderer }).Value;
        Assert.Equal(owners + 1, OwnerCount(rig.Device));

        set.Dispose();
        set.Dispose();
        Assert.Equal(owners, OwnerCount(rig.Device));
    }

    [Fact]
    public void DeviceDisposedFirst_StillDisposesTheSet()
    {
        using RendererRig rig = new();
        (GraphicsDevice device, Renderer2D renderer) = NewDevice(rig);
        MaterialSet2D set = MaterialSet2D.Create(new MaterialSet2DOptions { Renderer = renderer }).Value;
        Shader2D first = set.CreateShader(new ShaderPayloadBuilder().Build(), "first").Value;
        Shader2D second = set.CreateShader(new ShaderPayloadBuilder().Build(), "second").Value;
        MaterialOptions2D options = new() { Kind = MaterialKind.Custom, Shader = second, EntryPoint = "main" };
        Material material = set.CreateMaterial(options).Value;
        Material other = set.CreateMaterial(options).Value;
        device.Dispose();
        int lines = rig.Log.Count;

        // The device has destroyed the objects itself, and makes no new ones.
        first.Dispose();
        material.Dispose();
        Assert.Equal(typeof(GraphicsDevice).FullName, Assert.Throws<ObjectDisposedException>(() => set.CreateShader([], "third")).ObjectName);
        Assert.Equal(typeof(GraphicsDevice).FullName, Assert.Throws<ObjectDisposedException>(() => set.CreateMaterial(options)).ObjectName);
        Assert.Equal(new MaterialSet2DStatistics { Materials = 1, Shaders = 1 }, set.Statistics);

        // The renderer's own exception, which is all there is: no warning about the set.
        ObjectDisposedException e = Assert.Throws<ObjectDisposedException>(renderer.Dispose);

        Assert.Equal(typeof(GraphicsDevice).FullName, e.ObjectName);
        Assert.True(IsDisposed(() => set.Renderer) && IsDisposed(() => renderer.Device) && second.IsDisposed && other.IsDisposed);
        Assert.Null(renderer.Materials);
        Assert.Equal(lines, rig.Log.Count);
    }

    [Fact]
    public void DeviceLoss_KeepsTheSet()
    {
        using RendererRig rig = new();
        SwapchainHandle swapchain = rig.NewSwapchain();
        MaterialSet2D set = MaterialSet2D.Create(new MaterialSet2DOptions { Renderer = rig.Renderer }).Value;

        rig.LoseDevice();
        Assert.Same(rig.Renderer, set.Renderer);
        Assert.True(rig.Device.Recover().IsSuccess);

        Assert.Same(set, rig.Renderer.Materials);

        // It has no materials, so the renderer refuses every handle but the default.
        Sprite2D sprite = RendererRig.At(0f, rig.Renderer.WhiteTexture);
        rig.Renderer.Prepare([RendererRig.View(swapchain, rig.NewPacket(sprite))]);
        FramePacket2D packet = rig.NewPacket(sprite with { Material = new MaterialHandle(1, 1) });
        Assert.Throws<StaleHandleException>(() => rig.Renderer.Prepare([RendererRig.View(swapchain, packet)]));
    }

    [Theory]
    [InlineData("Renderer", false)]
    [InlineData("Renderer", true)]
    [InlineData("Statistics", false)]
    [InlineData("Statistics", true)]
    [InlineData("CreateShader", false)]
    [InlineData("CreateShader", true)]
    [InlineData("CreateMaterial", false)]
    [InlineData("CreateMaterial", true)]
    [InlineData("Dispose", false)]
    [InlineData("Dispose", true)]
    public void Disposed_Members(string member, bool byTheRenderer)
    {
        using RendererRig rig = new();
        MaterialSet2D set = MaterialSet2D.Create(new MaterialSet2DOptions { Renderer = rig.Renderer }).Value;
        if (byTheRenderer)
        {
            rig.Renderer.Dispose();
        }
        else
        {
            set.Dispose();
        }

        Exception? thrown = Record.Exception(() => Call(set, member));

        if (member == "Dispose")
        {
            Assert.Null(thrown);
        }
        else
        {
            Assert.Equal(typeof(MaterialSet2D).FullName, Assert.IsType<ObjectDisposedException>(thrown).ObjectName);
        }
    }

    [Theory]
    [InlineData("Renderer")]
    [InlineData("Statistics")]
    [InlineData("CreateShader")]
    [InlineData("CreateMaterial")]
    [InlineData("Dispose")]
    public void WrongThread_Throws(string member)
    {
        using RendererRig rig = new();
        MaterialSet2D set = MaterialSet2D.Create(new MaterialSet2DOptions { Renderer = rig.Renderer }).Value;

        AssertWrongThread();
        Assert.Same(rig.Renderer, set.Renderer);
        Assert.Same(set, rig.Renderer.Materials);

        // The thread is checked before the disposal.
        set.Dispose();
        AssertWrongThread();

        void AssertWrongThread() => Assert.Equal(
            $"MaterialSet2D.{member}", Assert.IsType<WrongThreadException>(RunOnOtherThread(() => Call(set, member))).ApiName);
    }

    // A device of the row's own, which it can dispose before the renderer.
    private static (GraphicsDevice Device, Renderer2D Renderer) NewDevice(RendererRig rig)
    {
        GraphicsDevice device = GraphicsDevice.Create(rig.Backend, new GraphicsDeviceOptions { Logger = rig.Options.Logger }).Value;
        return (device, Renderer2D.Create(rig.Options with { Device = device }).Value);
    }

    private static void Call(MaterialSet2D set, string member)
    {
        switch (member)
        {
            case "Dispose":
                set.Dispose();
                break;
            case "Statistics":
                _ = set.Statistics;
                break;
            case "CreateShader":
                // The name is checked last.
                _ = set.CreateShader([], null!);
                break;
            case "CreateMaterial":
                _ = set.CreateMaterial(null!);
                break;
            default:
                _ = set.Renderer;
                break;
        }
    }

    // Internal to the graphics module.
    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "get_RegisteredOwnerCount")]
    private static extern int OwnerCount(GraphicsDevice device);

    private static bool IsDisposed(Func<object?> read) => Record.Exception(read) is ObjectDisposedException;

    // Runs an action on a new thread and returns what it threw, or null.
    private static Exception? RunOnOtherThread(Action action)
    {
        Exception? failure = null;
        Thread thread = new(() => failure = Record.Exception(action));
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(30)), "The other thread didn't finish.");
        return failure;
    }

    private sealed class CallbackSink(Action onWrite) : ILogSink
    {
        public void Write(scoped in LogEntry entry) => onWrite();

        public void Flush()
        {
        }
    }
}
