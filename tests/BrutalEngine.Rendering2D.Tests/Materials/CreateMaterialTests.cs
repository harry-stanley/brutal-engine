using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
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

    // Every binding that a material's shader can have. The vertex stage uses them too, which a material's layout leaves out.
    private static readonly ShaderPayloadBuilder _usable = new()
    {
        EntryPoints = [("vertexMain", 1, 0, 0, 0, Code(1)), ("dissolve", 2, 0, 0, 0, Code(2))],
        Bindings =
        [
            ("sprite", 0, 0, 3, 1, 3), ("spriteSampler", 0, 1, 5, 1, 3), ("parameters", 1, 0, 0, 1, 3), ("noise", 1, 1, 3, 1, 3),
            ("mask", 1, 2, 3, 1, 1), ("ramp", 1, 3, 3, 1, 3), ("glow", 1, 4, 3, 1, 3), ("sampler", 1, 5, 5, 1, 3),
        ],
    };

    // The rows of Failures_LeaveNothing: each way to fail at each of the shader's modules, and of the material's objects.
    public static TheoryData<string, int, string> Steps
    {
        get
        {
            TheoryData<string, int, string> steps = [];
            foreach (string failure in (string[])["error", "exception", "loss", "loss, recovered", "loss, set disposed", "loss, handler throws"])
            {
                for (int step = 0; step < 3; step++)
                {
                    steps.Add("shader", step, failure);
                    steps.Add("material", step, failure);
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

    // Which bindings the shader has: all of them, none, or the one at set:binding.
    [Theory]
    [InlineData("all", Filter.Nearest)]
    [InlineData("all", Filter.Linear)]
    [InlineData("none", Filter.Linear)]
    [InlineData("0:0", Filter.Linear)]
    [InlineData("0:1", Filter.Linear)]
    [InlineData("1:0", Filter.Linear)]
    [InlineData("1:1", Filter.Linear)]
    [InlineData("1:2", Filter.Linear)]
    [InlineData("1:3", Filter.Linear)]
    [InlineData("1:4", Filter.Linear)]
    [InlineData("1:5", Filter.Nearest)]
    public void Objects_FollowTheReflection(string which, Filter filter)
    {
        using RendererRig rig = new();
        SwapchainHandle swapchain = rig.NewSwapchain();
        MaterialSet2D set = NewSet(rig);
        ShaderPayloadBuilder cooked = _usable with { Bindings = [.. _usable.Bindings.Where(binding => which == "all" || which == $"{binding.Set}:{binding.Binding}")] };
        MaterialOptions2D options = Options(set.CreateShader(cooked.Build(), "shader").Value, which) with
        {
            Blend = MaterialBlend.Additive,
            Filter = filter,
            Name = "a\u2028b",
        };
        (int created, int live) = (rig.Recorder.Created.Count, rig.Device.Statistics.LiveObjects);

        Material material = set.CreateMaterial(options).Value;

        // The layout has set 1 as the shader declares it, for the fragment stage alone.
        object[] made = [.. rig.Recorder.Created[created..]];
        BindGroupLayoutDescription layout = Assert.IsType<BindGroupLayoutDescription>(made[0]);
        Assert.Equal("Rendering2D material a\\u2028b (layout)", layout.DebugName);
        Assert.Equal(
            cooked.Bindings.Where(binding => binding.Set == 1).Select(binding => new BindGroupLayoutEntry(binding.Binding, ShaderStages.Fragment, (BindingType)binding.Type)),
            layout.Entries.ToArray());
        List<object> others = [];
        if (which is "all" or "1:0")
        {
            others.Add(new BufferDescription { Size = 256, Usage = BufferUsage.Uniform | BufferUsage.CopyDestination, DebugName = "Rendering2D material a\\u2028b (parameters)" });
        }

        if (which is "all" or "1:5")
        {
            others.Add(new SamplerDescription { MinFilter = filter, MagFilter = filter, AddressU = AddressMode.ClampToEdge, AddressV = AddressMode.ClampToEdge, DebugName = "Rendering2D material a\\u2028b (sampler)" });
        }

        Assert.Equal(others, made[1..]);
        Assert.Equal(live + made.Length, rig.Device.Statistics.LiveObjects);
        Assert.Equal(new MaterialSet2DStatistics { Materials = 1, Shaders = 1 }, set.Statistics);

        // The material is what the options say, and its handle finds it.
        Assert.Equal((MaterialKind.Custom, MaterialBlend.Additive, filter), (material.Kind, material.Blend, material.Filter));
        Assert.Equal(("a\u2028b", "dissolve", options.Shader), (material.Name, material.EntryPoint, material.Shader));
        Assert.Equal(options.Parameters, material.Parameters.ToArray());
        Assert.Equal(options.Textures, material.Textures.ToArray());
        Assert.True(set.TryGet(material.Handle, out Material? found));
        Assert.Same(material, found);

        // Nothing draws with it yet.
        FramePacket2D packet = rig.NewPacket(RendererRig.At(0f, rig.Renderer.WhiteTexture) with { Material = material.Handle });
        Assert.Throws<StaleHandleException>(() => rig.Renderer.Prepare([RendererRig.View(swapchain, packet)]));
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

    // As Refusals, for a material. The set has room for two, and has one.
    [Theory]
    [InlineData("null options, full set", typeof(ArgumentNullException), "options")]
    [InlineData("no name, full set", typeof(ArgumentException), "MaterialOptions2D.Name is ''")]
    [InlineData("disposed shader, full set", typeof(ObjectDisposedException), "BrutalEngine.Rendering2D.Materials.Shader2D")]
    [InlineData("another set's shader, lost device", typeof(ArgumentException), "MaterialOptions2D.Shader 'foreign' wasn't made by this material set.")]
    [InlineData("a list that disposes the set", typeof(ObjectDisposedException), "BrutalEngine.Rendering2D.Materials.Shader2D")]
    [InlineData("SdfText, a list that disposes the set, full set", typeof(ObjectDisposedException), "BrutalEngine.Rendering2D.Materials.MaterialSet2D")]
    [InlineData("full set, lost device", typeof(InvalidOperationException), "MaterialSet2DOptions.MaxMaterials allows 2 ")]
    [InlineData("SdfText, full set, lost device", typeof(InvalidOperationException), "MaterialSet2DOptions.MaxMaterials allows 2 ")]
    [InlineData("lost device, broken rule", ErrorKind.Unavailable, "MaterialSet2D.CreateMaterial: the device is lost. Recover it before creating a material.")]
    [InlineData("SdfText, lost device", ErrorKind.Unavailable, "MaterialSet2D.CreateMaterial: the device is lost. Recover it before creating a material.")]
    [InlineData("SdfText", ErrorKind.Unsupported, "MaterialSet2D.CreateMaterial: only custom materials can be made yet, not SdfText.")]
    [InlineData("BitmapText", ErrorKind.Unsupported, "MaterialSet2D.CreateMaterial: only custom materials can be made yet, not BitmapText.")]
    [InlineData("broken rule", ErrorKind.InvalidData, "Shader 'a\\u000Ab': it has no entry point 'glow'.")]
    [InlineData("parameters without a buffer", ErrorKind.InvalidData, "Shader 'plain': the material has parameters, but the shader has no uniform buffer at set 1, binding 0.")]
    [InlineData("a texture without a binding", ErrorKind.InvalidData, "Shader 'plain': the material's texture 'glow' isn't a texture of set 1.")]
    public void MaterialRefusals(string what, object expected, string message)
    {
        using RendererRig rig = new();
        MaterialSet2D set = MaterialSet2D.Create(new MaterialSet2DOptions { Renderer = rig.Renderer, MaxMaterials = 2 }).Value;
        MaterialSet2D other = MaterialSet2D.Create(new MaterialSet2DOptions { Renderer = rig.Create(rig.Options).Value }).Value;
        Shader2D foreign = other.CreateShader(_usable.Build(), "foreign").Value;
        Shader2D plain = set.CreateShader(new ShaderPayloadBuilder { EntryPoints = [("dissolve", 2, 0, 0, 0, Code(1))] }.Build(), "plain").Value;
        MaterialOptions2D valid = Options(set.CreateShader(_usable.Build(), "a\nb").Value);
        _ = set.CreateMaterial(valid).Value;
        if (Has("full set"))
        {
            _ = set.CreateMaterial(valid).Value;
        }

        MaterialOptions2D options = !what.Contains("Text", StringComparison.Ordinal) ? valid
            : new() { Kind = what.StartsWith("Sdf", StringComparison.Ordinal) ? MaterialKind.SdfText : MaterialKind.BitmapText };
        options = Has("null options") ? null!
            : Has("no name") ? options with { Name = "" }
            : Has("another set's shader") ? options with { Shader = foreign }
            : Has("a list that disposes the set") ? options with { Parameters = new MaterialTests.ReadOnceList<MaterialParameter2D>([], set.Dispose) }
            : Has("broken rule") ? options with { EntryPoint = "glow" }
            : Has("parameters without a buffer") ? options with { Shader = plain }
            : Has("a texture without a binding") ? options with { Shader = plain, Parameters = [] }
            : options;
        if (Has("disposed shader"))
        {
            options.Shader!.Dispose();
        }

        if (Has("lost device"))
        {
            rig.LoseDevice();
        }

        (int created, int live, MaterialSet2DStatistics before) = (rig.Recorder.Created.Count, rig.Device.Statistics.LiveObjects, set.Statistics);

        Result<Material> result = default;
        Exception? thrown = Record.Exception(() => result = set.CreateMaterial(options));

        if (expected is Type type)
        {
            Assert.IsType(type, thrown);
            Assert.Contains(message, thrown is ObjectDisposedException disposed ? disposed.ObjectName : thrown.Message, StringComparison.Ordinal);
        }
        else
        {
            Assert.Null(thrown);
            Assert.Equal(new EngineError((ErrorKind)expected, message), result.Error);
        }

        Assert.Equal(created, rig.Recorder.Created.Count);
        if (!Has("a list that disposes the set"))
        {
            Assert.Equal((live, before), (rig.Device.Statistics.LiveObjects, set.Statistics));
        }

        bool Has(string part) => what.Contains(part, StringComparison.Ordinal);
    }

    // The set has a shader and a material already, which only a recovery or the set's disposal ends.
    [Theory]
    [MemberData(nameof(Steps))]
    public void Failures_LeaveNothing(string what, int step, string failure)
    {
        using RendererRig rig = new();
        MaterialSet2D set = NewSet(rig);
        int none = rig.Device.Statistics.LiveObjects;
        MaterialOptions2D options = Options(set.CreateShader(_usable.Build(), "first").Value);
        _ = set.CreateMaterial(options).Value;
        Assert.Equal(none + 5, rig.Device.Statistics.LiveObjects);
        InvalidOperationException exception = new("Thrown by the test.");
        rig.Recorder.FailAt = rig.Recorder.Created.Count + step;
        if (failure == "exception")
        {
            rig.Recorder.Exception = exception;
        }
        else if (failure != "error")
        {
            // The device's handlers run before the call has cleaned up.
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

        EngineError error = default;
        Exception? thrown = Record.Exception(
            () => error = what == "shader" ? set.CreateShader(_cooked.Build(), "dissolve").Error : set.CreateMaterial(options).Error);

        if (failure is "exception" or "loss, handler throws")
        {
            Assert.Same(exception, thrown);
        }
        else
        {
            Assert.Null(thrown);
            Assert.Equal(rig.Recorder.Error, error);
        }

        bool isEnded = failure is "loss, recovered" or "loss, set disposed";
        Assert.Equal(isEnded ? none : none + 5, rig.Device.Statistics.LiveObjects);
        if (failure != "loss, set disposed")
        {
            Assert.Equal(isEnded ? default : new MaterialSet2DStatistics { Materials = 1, Shaders = 1 }, set.Statistics);
        }

        Assert.Equal(failure is "loss" or "loss, set disposed" or "loss, handler throws", rig.Device.IsLost);

        // The next ones work, once the device does. No place was used up.
        if (rig.Device.IsLost)
        {
            Assert.True(rig.Device.Recover().IsSuccess);
        }

        bool hasFirst = failure is "error" or "exception";
        MaterialSet2D next = failure == "loss, set disposed" ? NewSet(rig) : set;
        Assert.Equal(hasFirst ? new MaterialSet2DStatistics { Materials = 1, Shaders = 1 } : default, next.Statistics);
        Shader2D shader = next.CreateShader(_usable.Build(), "next").Value;
        Material material = next.CreateMaterial(Options(shader)).Value;
        Assert.Equal(hasFirst ? new MaterialHandle(2, 1) : new MaterialHandle(1, (ushort)(next == set ? 2 : 1)), material.Handle);
        Assert.Equal(none + (hasFirst ? 10 : 5), rig.Device.Statistics.LiveObjects);
        Assert.Equal(
            failure is "loss" or "loss, recovered" or "loss, handler throws" ? ["1 materials and 1 shaders"] : [],
            rig.Log.Where(line => line.Category == "Rendering2D").Select(line => line.Message.Split(": ")[1].Split('.')[0]));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DisposedShader_LivesOn(bool isLost)
    {
        using RendererRig rig = new();
        MaterialSet2D set = NewSet(rig);
        int none = rig.Device.Statistics.LiveObjects;
        Shader2D shader = set.CreateShader(_usable.Build(), "shader").Value;
        MaterialOptions2D options = Options(shader);
        Material[] materials = [set.CreateMaterial(options).Value, set.CreateMaterial(options).Value];
        if (isLost)
        {
            rig.LoseDevice();
        }

        // The two modules stay for the materials, however often the shader is disposed.
        shader.Dispose();
        shader.Dispose();
        AssertLeft(2, none + 8);
        Assert.Equal(typeof(Shader2D).FullName, Assert.Throws<ObjectDisposedException>(() => set.CreateMaterial(options)).ObjectName);
        Assert.All(materials, material => Assert.Same(shader, material.Shader));

        materials[1].Dispose();
        materials[1].Dispose();
        AssertLeft(1, none + 5);
        materials[0].Dispose();
        AssertLeft(0, none);

        void AssertLeft(int count, int live) => Assert.Equal(
            (new MaterialSet2DStatistics { Materials = count }, live), (set.Statistics, rig.Device.Statistics.LiveObjects));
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
                ["1"] = set.CreateShader(_usable.Build(), "first").Value,
                ["2"] = set.CreateShader(new ShaderPayloadBuilder().Build(), "second").Value,
            };
            Material material = set.CreateMaterial(Options(shaders["1"])).Value;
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

                // The first shader's two modules stay as long as the material, which has three objects.
                int left = isSetGone ? 0 : (gone.Contains("m") ? 0 : 3) + (gone.Contains("1") && gone.Contains("m") ? 0 : 2) + (gone.Contains("2") ? 0 : 1);
                Assert.Equal((gone.Contains("1") || isSetGone, gone.Contains("2") || isSetGone), (shaders["1"].IsDisposed, shaders["2"].IsDisposed));
                Assert.Equal(gone.Contains("m") || isSetGone, material.IsDisposed);
                Assert.Equal(gone.Contains("r") ? 0 : live - 6 + left, rig.Device.Statistics.LiveObjects);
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
            Shader2D[] shaders = [.. Enumerable.Range(0, 6).Select(shader => shader < 4 ? 15 : 16).Select(count => set.CreateShader(ManyModules(count), "many").Value)];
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

    // A material whose shader is disposed: its sampler, buffer and layout and the shader's two modules go in this order, as many
    // as the queue still has room for.
    [Theory]
    [InlineData(0, "material")]
    [InlineData(1, "material")]
    [InlineData(2, "material")]
    [InlineData(3, "material")]
    [InlineData(4, "material")]
    [InlineData(0, "set")]
    [InlineData(4, "set")]
    public void QueueCannotGrow_NextDisposeGoesOnWithAMaterial(int room, string next)
    {
        using RendererRig rig = new();
        PlanningAllocator memory = new();
        using (GraphicsDevice device = GraphicsDevice.Create(rig.Backend, new GraphicsDeviceOptions { Logger = rig.Options.Logger, Allocator = memory }).Value)
        {
            using Renderer2D renderer = Renderer2D.Create(rig.Options with { Device = device }).Value;
            using MaterialSet2D set = MaterialSet2D.Create(new MaterialSet2DOptions { Renderer = renderer }).Value;
            int none = device.Statistics.LiveObjects;
            Shader2D shader = set.CreateShader(_usable.Build(), "shader").Value;
            Material material = set.CreateMaterial(Options(shader)).Value;
            Shader2D[] others = [.. Enumerable.Range(0, 4).Select(i => set.CreateShader(ManyModules(i == 0 ? 16 - room : 16), "many").Value)];
            Assert.Equal(FrameStatus.Ready, device.BeginFrame(out CommandList commands));
            Assert.Equal(FrameStatus.Ready, device.SubmitFrame(commands));
            Assert.All(others, other => other.Dispose());
            shader.Dispose();
            Assert.Equal(none + 5, device.Statistics.LiveObjects);

            memory.FailAfter = 0;
            Assert.Same(memory.Failure, Assert.Throws<InsufficientMemoryException>(material.Dispose));

            // It is disposed all the same.
            Assert.Equal(none + 5 - room, device.Statistics.LiveObjects);
            Assert.Equal((true, false, default), (material.IsDisposed, set.TryGet(material.Handle, out _), set.Statistics));
            if (next == "set")
            {
                set.Dispose();
            }
            else
            {
                material.Dispose();
                Assert.Null(set.Newest);
            }

            Assert.Equal(none, device.Statistics.LiveObjects);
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
        Shader2D[] shaders = [.. Enumerable.Range(0, shaderCount).Select(i => set.CreateShader(_usable.Build(), $"shader {i}").Value)];

        // Every second material uses the first of them, the others one that is disposed before the loss.
        Shader2D held = set.CreateShader(_usable.Build(), "held").Value;
        Material[] materials = [.. Enumerable.Range(0, materialCount).Select(i => set.CreateMaterial(Options(i % 2 == 1 ? shaders[0] : held)).Value)];
        held.Dispose();
        int made = (2 * shaderCount) + (3 * materialCount) + (materialCount > 0 ? 2 : 0);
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
        Assert.Equal([(objects + made, default)], seen);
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

        // New ones can be made, and the disposal of the old ones does nothing any more.
        _ = set.CreateMaterial(Options(set.CreateShader(_usable.Build(), "new").Value)).Value;
        Assert.All(materials, material => material.Dispose());
        Assert.All(shaders, shader => shader.Dispose());
        Assert.Equal((objects + 5, new MaterialSet2DStatistics { Materials = 1, Shaders = 1 }), (rig.Device.Statistics.LiveObjects, set.Statistics));

        // A second loss ends the new ones alone.
        rig.LoseDevice();
        if (sinkThrows)
        {
            Assert.Throws<InsufficientMemoryException>(() => rig.Device.Recover());
        }

        Assert.True(rig.Device.Recover().IsSuccess);
        Assert.Contains("1 materials and 1 shaders", lines[^1].Item3, StringComparison.Ordinal);
    }

    private static MaterialSet2D NewSet(RendererRig rig) => MaterialSet2D.Create(new MaterialSet2DOptions { Renderer = rig.Renderer }).Value;

    // Options that use everything the shader of _usable has, or nothing.
    private static MaterialOptions2D Options(Shader2D shader, string which = "all") => new()
    {
        Kind = MaterialKind.Custom,
        Shader = shader,
        EntryPoint = "dissolve",
        Parameters = which == "all" ? [new() { Name = "edge", Max = 1f, Value = new Vector4(0.25f, 0f, 0f, 0f) }] : [],
        Textures = which == "all" ? [new() { Name = "glow" }, new() { Name = "noise" }] : [],
    };

    // A shader with many entry points, each with the shortest code.
    private static byte[] ManyModules(int count) => new ShaderPayloadBuilder
    {
        EntryPoints = [.. Enumerable.Range(0, count).Select(i => ($"e{i}", (ushort)2, (ushort)0, (ushort)0, (ushort)0, ShaderPayloadBuilder.ShortestCode))],
    }.Build();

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
