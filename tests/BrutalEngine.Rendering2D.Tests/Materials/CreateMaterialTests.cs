using System;
using System.Collections.Generic;
using System.Linq;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
using BrutalEngine.Graphics;
using BrutalEngine.Rendering2D.Materials;
using BrutalEngine.Rendering2D.Tests.Planning;
using BrutalEngine.Rendering2D.Tests.Rendering;
using Xunit;

namespace BrutalEngine.Rendering2D.Tests.Materials;

/// <summary>
/// What a material set makes on the GPU, and what is left of it after a failure, a disposal or a device loss
/// (docs/design/rendering2d-materials.md, sections 3 and 8), on the fake backend.
/// </summary>
public sealed class CreateMaterialTests
{
    // Three entry points with code of their own, so with three modules.
    private static readonly ShaderPayloadBuilder _cooked = new()
    {
        EntryPoints = [("vertexMain", 1, 0, 0, 0, Code(1)), ("dissolve", 2, 0, 0, 0, Code(2)), ("glow\n", 2, 0, 0, 0, Code(3))],
        Bindings = [("sprite", 0, 1, 3, 1, 2), ("noise", 1, 2, 3, 4, 2)],
        PushConstantSize = 12,
        PushConstantStages = 1,
    };

    // The rows of Failures_LeaveNothing: each way to fail at each module.
    public static TheoryData<int, string> Steps
    {
        get
        {
            TheoryData<int, string> steps = [];
            foreach (string failure in (string[])["error", "exception", "loss", "loss, recovered", "loss, set disposed", "loss, handler throws"])
            {
                for (int step = 0; step < 3; step++)
                {
                    steps.Add(step, failure);
                }
            }

            return steps;
        }
    }

    [Fact]
    public void Modules_FollowTheEntryPoints()
    {
        using RendererRig rig = new();
        MaterialSet2D set = NewSet(rig);
        (int created, int codes, int live) = (rig.Recorder.Created.Count, rig.Recorder.ShaderCodes.Count, rig.Device.Statistics.LiveObjects);
        byte[] payload = _cooked.Build();

        Shader2D shader = set.CreateShader(payload, "a\nb").Value;
        Array.Clear(payload);

        // One module for each entry point, in their order, and nothing else.
        ShaderModuleDescription[] modules = [.. rig.Recorder.Created[created..].Cast<ShaderModuleDescription>()];
        Assert.Equal(
            ["Rendering2D shader a\\u000Ab (vertexMain)", "Rendering2D shader a\\u000Ab (dissolve)", "Rendering2D shader a\\u000Ab (glow\\u000A)"],
            modules.Select(module => module.DebugName));
        Assert.All(modules, module => Assert.Equal(ShaderCodeFormat.SpirV, Assert.Single(module.Code.ToArray()).Format));
        Assert.Equal([Code(1), Code(2), Code(3)], rig.Recorder.ShaderCodes[codes..]);
        Assert.Equal(live + 3, rig.Device.Statistics.LiveObjects);
        Assert.Equal(new MaterialSet2DStatistics { Shaders = 1 }, set.Statistics);

        // The payload isn't needed any more.
        Assert.Equal(("a\nb", 12, ShaderStages.Vertex, false), (shader.Name, shader.PushConstantSize, shader.PushConstantStages, shader.IsDisposed));
        Assert.Equal(
            [new("vertexMain", ShaderStages.Vertex), new("dissolve", ShaderStages.Fragment), new ShaderEntryPoint2D("glow\n", ShaderStages.Fragment)],
            Enumerable.Range(0, shader.EntryPointCount).Select(shader.GetEntryPoint));
        Assert.Equal(
            [
                new() { Name = "sprite", Set = 0, Binding = 1, Type = (BindingType)3, Count = 1, Visibility = ShaderStages.Fragment },
                new ShaderBinding2D { Name = "noise", Set = 1, Binding = 2, Type = (BindingType)3, Count = 4, Visibility = ShaderStages.Fragment },
            ],
            Enumerable.Range(0, shader.BindingCount).Select(shader.GetBinding));

        // A material of this set can use it, and one of another set can't.
        MaterialOptions2D options = new() { Kind = MaterialKind.Custom, Shader = shader, EntryPoint = "dissolve" };
        Assert.Same(shader, set.Add(options).Shader);
        MaterialSet2D other = MaterialSet2D.Create(new MaterialSet2DOptions { Renderer = rig.Create(rig.Options).Value }).Value;
        Assert.Throws<ArgumentException>(() => other.Add(options));
        Assert.Equal((new MaterialSet2DStatistics { Materials = 1, Shaders = 1 }, default), (set.Statistics, other.Statistics));
    }

    // Two mistakes at once show which counts first. A refused call asks the device for nothing.
    [Theory]
    [InlineData("disposed set, null name", typeof(ObjectDisposedException), "BrutalEngine.Rendering2D.Materials.MaterialSet2D")]
    [InlineData("null name, lost device", typeof(ArgumentNullException), "name")]
    [InlineData("empty name, lost device", typeof(ArgumentException), "The name has 0 characters, but it must have 1 to 64.")]
    [InlineData("65 characters, bad payload", typeof(ArgumentException), "The name has 65 characters, but it must have 1 to 64.")]
    [InlineData("lost device, bad payload", ErrorKind.Unavailable, "MaterialSet2D.CreateShader: the device is lost. Recover it before creating a shader.")]
    [InlineData("bad payload", ErrorKind.InvalidData, "Shader 'a\\u000Ab': shader payload: length 3, shorter than the 48-byte header")]
    [InlineData("newer payload", ErrorKind.Unsupported, "Shader 'a\\u000Ab': shader payload: Version 2, newer than this engine reads (1)")]
    [InlineData("1 character", null, "")]
    [InlineData("64 characters", null, "")]
    public void Refusals(string what, object? expected, string message)
    {
        using RendererRig rig = new();
        MaterialSet2D set = NewSet(rig);
        _ = set.CreateShader(_cooked.Build(), "first").Value;
        byte[] payload = _cooked.Build();
        if (what.Contains("bad payload", StringComparison.Ordinal))
        {
            payload = payload[..3];
        }
        else if (what == "newer payload")
        {
            ShaderPayloadBuilder.Replace(payload, 0, 2, 2);
        }

        if (what.Contains("lost device", StringComparison.Ordinal))
        {
            rig.LoseDevice();
        }

        if (what.StartsWith("disposed set", StringComparison.Ordinal))
        {
            set.Dispose();
        }

        (int created, int live) = (rig.Recorder.Created.Count, rig.Device.Statistics.LiveObjects);
        string name = what.Contains("null name", StringComparison.Ordinal) ? null!
            : what.StartsWith("empty", StringComparison.Ordinal) ? ""
            : what.Contains(" character", StringComparison.Ordinal) ? new string('n', int.Parse(what.Split(' ')[0], null))
            : "a\nb";

        Result<Shader2D> result = default;
        Exception? thrown = Record.Exception(() => result = set.CreateShader(payload, name));

        if (expected is null)
        {
            Assert.Null(thrown);
            Assert.Equal((name, 2), (result.Value.Name, set.Statistics.Shaders));
            return;
        }

        if (expected is Type type)
        {
            Assert.IsType(type, thrown);
            Assert.Contains(message, thrown is ObjectDisposedException disposed ? disposed.ObjectName : thrown.Message, StringComparison.Ordinal);
            Assert.Equal(thrown is ArgumentException ? "name" : null, (thrown as ArgumentException)?.ParamName);
        }
        else
        {
            Assert.Null(thrown);
            Assert.Equal(new EngineError((ErrorKind)expected, message), result.Error);
        }

        Assert.Equal((created, live), (rig.Recorder.Created.Count, rig.Device.Statistics.LiveObjects));
        if (!what.StartsWith("disposed set", StringComparison.Ordinal))
        {
            Assert.Equal(new MaterialSet2DStatistics { Shaders = 1 }, set.Statistics);
        }
    }

    [Theory]
    [MemberData(nameof(Steps))]
    public void Failures_LeaveNothing(int step, string failure)
    {
        using RendererRig rig = new();
        MaterialSet2D set = NewSet(rig);
        int live = rig.Device.Statistics.LiveObjects;
        InvalidOperationException exception = new("Thrown by the test.");
        rig.Recorder.FailAt = rig.Recorder.Created.Count + step;
        if (failure == "exception")
        {
            rig.Recorder.Exception = exception;
        }
        else if (failure != "error")
        {
            // The device's handlers run before CreateShader has cleaned up.
            rig.Recorder.Error = new EngineError(ErrorKind.Unavailable, "Scripted loss.", 9);
            rig.Device.DeviceLost += (_, _) =>
            {
                switch (failure)
                {
                    case "loss, recovered":
                        Assert.True(rig.Device.Recover().IsSuccess);
                        break;
                    case "loss, set disposed":
                        set.Dispose();
                        break;
                    case "loss, handler throws":
                        throw exception;
                    default:
                        break;
                }
            };
        }

        Result<Shader2D> result = default;
        Exception? thrown = Record.Exception(() => result = set.CreateShader(_cooked.Build(), "dissolve"));

        if (failure is "exception" or "loss, handler throws")
        {
            Assert.Same(exception, thrown);
        }
        else
        {
            Assert.Null(thrown);
            Assert.Equal(rig.Recorder.Error, result.Error);
        }

        Assert.Equal(live, rig.Device.Statistics.LiveObjects);
        Assert.Equal(failure is "loss" or "loss, set disposed" or "loss, handler throws", rig.Device.IsLost);

        // The next one works, once the device does.
        if (rig.Device.IsLost)
        {
            Assert.True(rig.Device.Recover().IsSuccess);
        }

        MaterialSet2D next = failure == "loss, set disposed" ? NewSet(rig) : set;
        Assert.Equal(default, next.Statistics);
        _ = next.CreateShader(_cooked.Build(), "next").Value;
        Assert.Equal((live + 3, 1), (rig.Device.Statistics.LiveObjects, next.Statistics.Shaders));
        Assert.DoesNotContain(rig.Log, line => line.Category == "Rendering2D");
    }

    // The two shaders, a material that uses the first one, the set and the renderer: "1", "2", "m", "s", "r".
    [Theory]
    [InlineData("1 2 m s r")]
    [InlineData("2 1 s m r")]
    [InlineData("m 1 s 2 r")]
    [InlineData("s 1 m 2 r")]
    [InlineData("s r 2 1 m")]
    [InlineData("r s m 1 2")]
    [InlineData("1 r 1 2 s")]
    public void DisposalOrders(string order)
    {
        foreach (string state in (string[])["new", "drawn", "lost"])
        {
            using RendererRig rig = new();
            MaterialSet2D set = NewSet(rig);
            Dictionary<string, Shader2D> shaders = new()
            {
                ["1"] = set.CreateShader(_cooked.Build(), "first").Value,
                ["2"] = set.CreateShader(new ShaderPayloadBuilder().Build(), "second").Value,
            };
            Material material = set.Add(new MaterialOptions2D { Kind = MaterialKind.Custom, Shader = shaders["1"], EntryPoint = "dissolve" });
            int live = rig.Device.Statistics.LiveObjects;
            if (state == "drawn")
            {
                rig.Device.BeginFrame(out CommandList commands);
                rig.Device.SubmitFrame(commands);
            }
            else if (state == "lost")
            {
                // It never recovers, and still counts every object.
                rig.LoseDevice();
            }

            HashSet<string> gone = [];
            foreach (string item in order.Split(' '))
            {
                Dispose(item);
                Dispose(item);
                _ = gone.Add(item);
                bool isSetGone = gone.Contains("s") || gone.Contains("r");
                int left = (gone.Contains("1") || isSetGone ? 0 : 3) + (gone.Contains("2") || isSetGone ? 0 : 1);
                Assert.Equal((gone.Contains("1") || isSetGone, gone.Contains("2") || isSetGone), (shaders["1"].IsDisposed, shaders["2"].IsDisposed));
                Assert.Equal(gone.Contains("m") || isSetGone, material.IsDisposed);
                Assert.Equal(gone.Contains("r") ? 0 : live - 4 + left, rig.Device.Statistics.LiveObjects);
                if (!isSetGone)
                {
                    int count = (gone.Contains("1") ? 0 : 1) + (gone.Contains("2") ? 0 : 1);
                    Assert.Equal(new MaterialSet2DStatistics { Materials = gone.Contains("m") ? 0 : 1, Shaders = count }, set.Statistics);
                }
            }

            rig.Device.ThrowIfLeaks();

            void Dispose(string item)
            {
                IDisposable disposed = item switch
                {
                    "m" => material,
                    "s" => set,
                    "r" => rig.Renderer,
                    _ => shaders[item],
                };
                disposed.Dispose();
            }
        }
    }

    // The device queues what it destroys until the GPU is done, 64 objects before the queue has to grow.
    [Theory]
    [InlineData("shader")]
    [InlineData("set")]
    [InlineData("renderer")]
    public void QueueCannotGrow_NextDisposeGoesOn(string what)
    {
        using RendererRig rig = new();
        PlanningAllocator memory = new();
        using (GraphicsDevice device = GraphicsDevice.Create(rig.Backend, new GraphicsDeviceOptions { Logger = rig.Options.Logger, Allocator = memory }).Value)
        {
            Renderer2D renderer = Renderer2D.Create(rig.Options with { Device = device }).Value;
            MaterialSet2D set = MaterialSet2D.Create(new MaterialSet2DOptions { Renderer = renderer }).Value;
            int live = device.Statistics.LiveObjects;
            Shader2D[] shaders = [.. Enumerable.Range(0, 6).Select(shader => shader < 4 ? 15 : 16).Select(count => set.CreateShader(
                new ShaderPayloadBuilder { EntryPoints = [.. Enumerable.Range(0, count).Select(i => ($"e{i}", (ushort)2, (ushort)0, (ushort)0, (ushort)0, ShaderPayloadBuilder.ShortestCode))] }.Build(), "many").Value)];
            Assert.Equal(FrameStatus.Ready, device.BeginFrame(out CommandList commands));
            Assert.Equal(FrameStatus.Ready, device.SubmitFrame(commands));
            Assert.All(shaders[..4], shader => shader.Dispose());
            IDisposable disposed = what switch { "shader" => shaders[4], "set" => set, _ => renderer };

            memory.FailAfter = 0;
            Assert.Same(memory.Failure, Assert.Throws<InsufficientMemoryException>(disposed.Dispose));
            Assert.Equal(live + 28, device.Statistics.LiveObjects);

            disposed.Dispose();
            Assert.Equal(what == "shader" ? live + 16 : what == "set" ? live : 0, device.Statistics.LiveObjects);
            set.Dispose();
            renderer.Dispose();
            Assert.All(shaders, shader => Assert.True(shader.IsDisposed));
            device.ThrowIfLeaks();
        }

        memory.ThrowIfLeaks();
    }

    [Theory]
    [InlineData(0, 0, false)]
    [InlineData(1, 0, false)]
    [InlineData(0, 1, false)]
    [InlineData(2, 3, false)]
    [InlineData(2, 3, true)]
    public void DeviceLoss(int shaderCount, int materialCount, bool sinkThrows)
    {
        using RendererRig rig = new();
        Renderer2D renderer = rig.Renderer;
        MaterialSet2D? set = null;
        List<(int, MaterialSet2DStatistics)> seen = [];
        List<(LogLevel, string, string)> lines = [];
        InsufficientMemoryException exception = new("The sink's own.");
        using Logger logger = new(new LoggerOptions { Sinks = [new RendererRig.ListSink(lines), new ThrowingSink(sinkThrows ? exception : null)] });

        // Registered before the set, so the recovery calls it right after the set's part.
        using GpuOwnerRegistration probe = rig.Device.RegisterOwner(new LossProbe(device => seen.Add((device.Statistics.LiveObjects, set!.Statistics))));
        set = MaterialSet2D.Create(new MaterialSet2DOptions { Renderer = renderer, Logger = logger }).Value;
        int objects = rig.Device.Statistics.LiveObjects;
        Shader2D[] shaders = [.. Enumerable.Range(0, shaderCount).Select(i => set.CreateShader(_cooked.Build(), $"shader {i}").Value)];
        Material[] materials = [.. Enumerable.Range(0, materialCount).Select(_ => set.Add(new MaterialOptions2D { Kind = MaterialKind.SdfText }))];
        MaterialHandle[] handles = [.. materials.Select(material => material.Handle)];

        // Nothing changes until the recovery.
        rig.LoseDevice();
        Assert.Equal(new MaterialSet2DStatistics { Shaders = shaderCount, Materials = materialCount }, set.Statistics);
        Assert.All(handles, handle => Assert.True(set.TryGet(handle, out _)));
        Assert.Empty(lines);

        if (sinkThrows)
        {
            Assert.Same(exception, Assert.Throws<InsufficientMemoryException>(() => rig.Device.Recover()));
            Assert.Equal(default, set.Statistics);
        }

        Assert.True(rig.Device.Recover().IsSuccess);

        // The device still counted every object then: the set destroyed none itself.
        Assert.Equal([(objects + (3 * shaderCount), default)], seen);
        Assert.Equal((objects, default), (rig.Device.Statistics.LiveObjects, set.Statistics));
        Assert.All(shaders, shader => Assert.True(shader.IsDisposed));
        Assert.All(materials, material => Assert.True(material.IsDisposed));
        Assert.All(handles, handle => Assert.False(set.TryGet(handle, out _)));
        if (shaderCount + materialCount == 0)
        {
            Assert.Empty(lines);
        }
        else
        {
            Assert.Equal(
                (LogLevel.Warning, "Rendering2D.Materials", $"The device was lost, which ended what the material set had: {materialCount} materials and {shaderCount} shaders. Make them again."),
                Assert.Single(lines));
        }

        // Their own disposal does nothing any more, and new ones can be made.
        Assert.All(shaders, shader => shader.Dispose());
        _ = set.CreateShader(_cooked.Build(), "new").Value;
        Assert.Equal((objects + 3, 1), (rig.Device.Statistics.LiveObjects, set.Statistics.Shaders));

        // A second loss ends the new one alone.
        rig.LoseDevice();
        if (sinkThrows)
        {
            Assert.Throws<InsufficientMemoryException>(() => rig.Device.Recover());
        }

        Assert.True(rig.Device.Recover().IsSuccess);
        Assert.Contains("0 materials and 1 shaders", lines[^1].Item3, StringComparison.Ordinal);
    }

    private static MaterialSet2D NewSet(RendererRig rig) => MaterialSet2D.Create(new MaterialSet2DOptions { Renderer = rig.Renderer }).Value;

    // The shortest code with one more word for each entry point, so no two have the same length or content.
    private static byte[] Code(int words) => [.. ShaderPayloadBuilder.ShortestCode, .. Enumerable.Range(1, words * 4).Select(i => (byte)(i * 7))];

    private sealed class LossProbe(Action<GraphicsDevice> onLost) : IGpuResourceOwner
    {
        public void OnDeviceLost(GraphicsDevice device) => onLost(device);

        public Result OnDeviceRecreated(GraphicsDevice device) => Result.Success;
    }

    private sealed class ThrowingSink(Exception? exception) : ILogSink
    {
        public void Write(scoped in LogEntry entry)
        {
            if (exception is not null)
            {
                throw exception;
            }
        }

        public void Flush()
        {
        }
    }
}
