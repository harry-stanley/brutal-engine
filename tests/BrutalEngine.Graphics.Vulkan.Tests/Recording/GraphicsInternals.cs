using System;
using System.Runtime.CompilerServices;
using BrutalEngine.Core;
using BrutalEngine.Core.Memory;
using BrutalEngine.Graphics.Backend;

namespace BrutalEngine.Graphics.Vulkan.Tests.Recording;

/// <summary>
/// The internal Graphics members these tests need to stand in for the front end, reached with
/// <see cref="UnsafeAccessorAttribute"/>: Graphics grants internals only to its own tests and conformance suite. The
/// command writer is the front end's own, so a plan built here has exactly the layout the encoders write. Each accessor
/// binds by name and signature when first called, so a renamed member fails the test that uses it with
/// <see cref="MissingMethodException"/>.
/// </summary>
internal static class GraphicsInternals
{
    private const string Writer = "BrutalEngine.Graphics.Recording.CommandWriter, BrutalEngine.Graphics";

    /// <summary><c>CommandWriter(INativeAllocator allocator, int initialCapacity)</c>.</summary>
    [UnsafeAccessor(UnsafeAccessorKind.Constructor)]
    [return: UnsafeAccessorType(Writer)]
    public static extern object NewWriter(INativeAllocator allocator, int initialCapacity);

    /// <summary><c>CommandWriter.Append&lt;T&gt;(CommandKind kind, in T payload)</c>.</summary>
    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "Append")]
    public static extern void Append<T>([UnsafeAccessorType(Writer)] object writer, CommandKind kind, in T payload)
        where T : unmanaged;

    /// <summary><c>CommandWriter.Append&lt;T, TTrailing&gt;(CommandKind kind, in T payload, ReadOnlySpan&lt;TTrailing&gt; trailing)</c>.</summary>
    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "Append")]
    public static extern void Append<T, TTrailing>([UnsafeAccessorType(Writer)] object writer, CommandKind kind, in T payload, ReadOnlySpan<TTrailing> trailing)
        where T : unmanaged
        where TTrailing : unmanaged;

    /// <summary><c>CommandWriter.Written</c>.</summary>
    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "get_Written")]
    public static extern ReadOnlySpan<byte> Written([UnsafeAccessorType(Writer)] object writer);

    /// <summary><c>FramePlan(int frameSlot, long frameNumber, ReadOnlySpan&lt;byte&gt; commands, ReadOnlySpan&lt;SwapchainImageUse&gt; acquired)</c>.</summary>
    [UnsafeAccessor(UnsafeAccessorKind.Constructor)]
    public static extern FramePlan NewFramePlan(int frameSlot, long frameNumber, ReadOnlySpan<byte> commands, ReadOnlySpan<SwapchainImageUse> acquired);

    /// <summary><c>TextureHandle(Handle value)</c>.</summary>
    [UnsafeAccessor(UnsafeAccessorKind.Constructor)]
    public static extern TextureHandle NewTextureHandle(Handle value);

    /// <summary><c>BackendObjectTable.Set(BackendObjectKind kind, Handle handle, ulong id)</c>.</summary>
    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "Set")]
    public static extern void SetEntry(BackendObjectTable table, BackendObjectKind kind, Handle handle, ulong id);

    /// <summary><c>DebugLabel(Handle value)</c>.</summary>
    [UnsafeAccessor(UnsafeAccessorKind.Constructor)]
    public static extern DebugLabel NewDebugLabel(Handle value);

    /// <summary><c>BackendObjectTable.SetLabel(DebugLabel label, string name)</c>.</summary>
    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "SetLabel")]
    public static extern void SetLabel(BackendObjectTable table, DebugLabel label, string name);

    /// <summary>Interns a label in a handle table at a slot of its own, as the front end does.</summary>
    public static DebugLabel AddLabel(BackendObjectTable table, uint slot, string name)
    {
        DebugLabel label = NewDebugLabel(new Handle(slot, 1));
        SetLabel(table, label, name);
        return label;
    }
}
