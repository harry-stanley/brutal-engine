using Brutal.VulkanApi;
using BrutalEngine.Graphics.Vulkan.Devices;
using BrutalEngine.Graphics.Vulkan.Pipelines;
using BrutalEngine.Graphics.Vulkan.Resources;
using Xunit;

namespace BrutalEngine.Graphics.Vulkan.Tests.Pipelines;

/// <summary>
/// A pipeline cache over a scripted seam (<see cref="RecordingPipelines"/>), one native call per creation on every
/// host, with module and layout tables holding made-up live entries. Each table's first slot holds an entry that is
/// destroyed again, so no live id is a table's first, and the stale ids stay for the misuse rows.
/// </summary>
internal sealed class ScriptedPipelines
{
    public const nint LayoutHandle = 0x3100;
    public const nint VertexHandle = 0x2100;
    public const nint FragmentHandle = 0x2200;
    public const nint ComputeHandle = 0x2300;

    public ScriptedPipelines(bool naming = true, bool copies = true)
    {
        Native = new RecordingPipelines { Copies = copies };
        Gate = new VulkanCallGate { Faults = Faults };
        Cache = PipelineCache.Create(Native, new DebugNames.Naming(naming, Gate, default), Gate).Value;
        StaleLayout = Layouts.Add(new PipelineLayoutFactory.Entry(new VkPipelineLayout(0x3001), "stale"));
        StaleModule = Modules.Add(new ShaderModuleFactory.Entry(new VkShaderModule(0x2001), "stale"));
        Assert.True(Layouts.TryRemove(StaleLayout, out _) && Modules.TryRemove(StaleModule, out _));
        Layout = Layouts.Add(new PipelineLayoutFactory.Entry(new VkPipelineLayout(LayoutHandle), "layout"));
        Vertex = Modules.Add(new ShaderModuleFactory.Entry(new VkShaderModule(VertexHandle), "vertex"));
        Fragment = Modules.Add(new ShaderModuleFactory.Entry(new VkShaderModule(FragmentHandle), "fragment"));
        Compute = Modules.Add(new ShaderModuleFactory.Entry(new VkShaderModule(ComputeHandle), "compute"));
    }

    public RecordingPipelines Native { get; }

    /// <summary>Gets the gate's fault injector, armed by the rows that need it after the cache exists.</summary>
    public VulkanFaultInjector Faults { get; } = new();

    public VulkanCallGate Gate { get; }

    public PipelineCache Cache { get; }

    public ObjectTable<ShaderModuleFactory.Entry> Modules { get; } = new();

    public ObjectTable<PipelineLayoutFactory.Entry> Layouts { get; } = new();

    public ulong Layout { get; }

    public ulong Vertex { get; }

    public ulong Fragment { get; }

    public ulong Compute { get; }

    public ulong StaleLayout { get; }

    public ulong StaleModule { get; }

    public ComputePipelineFactory ComputeFactory(ObjectTable<PipelineCache.Entry>? table = null) => new(Cache, Modules, Layouts, table);

    /// <summary>Gets the ids of the layout and the vertex and fragment modules.</summary>
    public GraphicsPipelineFactory.Objects GraphicsObjects => new(Layout, Vertex, Fragment);

    public GraphicsPipelineFactory GraphicsFactory(PortabilityRestrictions? portability = null, ObjectTable<PipelineCache.Entry>? table = null) =>
        new(Cache, Modules, Layouts, portability ?? PortabilityRestrictions.None, table);
}
