using System.Runtime.CompilerServices;
using BrutalEngine.Core;
using BrutalEngine.Graphics.Backend;

namespace BrutalEngine.Graphics.Vulkan.Tests;

/// <summary>
/// Stands in for the front end's handle bookkeeping: makes the handles a description carries and records each one's
/// backend id in a <see cref="BackendObjectTable"/>, as <c>GraphicsDevice</c> does before it calls the backend. The handle
/// constructors and the table's <c>Set</c> are internal to Graphics, which grants internals only to its own tests, so they
/// are reached with <see cref="UnsafeAccessorAttribute"/>: a renamed member fails the test that uses it with
/// <see cref="System.MissingMethodException"/>, not the build.
/// </summary>
/// <remarks>
/// The device tests live in this namespace, not <c>...Tests.Device</c> after their folder: a namespace segment named
/// <c>Device</c> would hide BRUTAL's <c>Device</c> class from every other test namespace under <c>...Tests</c>.
/// </remarks>
internal sealed class FrontEndHandles(BackendObjectTable table)
{
    private uint _next;

    public BackendObjectTable Table { get; } = table;

    public BufferHandle Buffer(ulong id) => NewBuffer(Record(BackendObjectKind.Buffer, id));

    public TextureHandle Texture(ulong id) => NewTexture(Record(BackendObjectKind.Texture, id));

    public TextureViewHandle View(ulong id) => NewView(Record(BackendObjectKind.TextureView, id));

    public SamplerHandle Sampler(ulong id) => NewSampler(Record(BackendObjectKind.Sampler, id));

    public ShaderModuleHandle Module(ulong id) => NewModule(Record(BackendObjectKind.ShaderModule, id));

    public BindGroupLayoutHandle GroupLayout(ulong id) => NewGroupLayout(Record(BackendObjectKind.BindGroupLayout, id));

    public PipelineLayoutHandle PipelineLayout(ulong id) => NewPipelineLayout(Record(BackendObjectKind.PipelineLayout, id));

    public BindGroupHandle BindGroup(ulong id) => NewBindGroup(Record(BackendObjectKind.BindGroup, id));

    [UnsafeAccessor(UnsafeAccessorKind.Constructor)]
    private static extern BufferHandle NewBuffer(Handle value);

    [UnsafeAccessor(UnsafeAccessorKind.Constructor)]
    private static extern TextureHandle NewTexture(Handle value);

    [UnsafeAccessor(UnsafeAccessorKind.Constructor)]
    private static extern TextureViewHandle NewView(Handle value);

    [UnsafeAccessor(UnsafeAccessorKind.Constructor)]
    private static extern SamplerHandle NewSampler(Handle value);

    [UnsafeAccessor(UnsafeAccessorKind.Constructor)]
    private static extern ShaderModuleHandle NewModule(Handle value);

    [UnsafeAccessor(UnsafeAccessorKind.Constructor)]
    private static extern BindGroupLayoutHandle NewGroupLayout(Handle value);

    [UnsafeAccessor(UnsafeAccessorKind.Constructor)]
    private static extern PipelineLayoutHandle NewPipelineLayout(Handle value);

    [UnsafeAccessor(UnsafeAccessorKind.Constructor)]
    private static extern BindGroupHandle NewBindGroup(Handle value);

    /// <summary><c>BackendObjectTable.Set(BackendObjectKind kind, Handle handle, ulong id)</c>.</summary>
    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "Set")]
    private static extern void Set(BackendObjectTable table, BackendObjectKind kind, Handle handle, ulong id);

    // Each handle gets a slot of its own, generation 1, so no two handles of a kind collide.
    private Handle Record(BackendObjectKind kind, ulong id)
    {
        Handle handle = new(++_next, 1);
        Set(Table, kind, handle, id);
        return handle;
    }
}
