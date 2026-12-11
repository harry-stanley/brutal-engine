using System;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Vma;
using BrutalEngine.Core;

namespace BrutalEngine.Graphics.Vulkan.Memory;

/// <summary>
/// Binds, when an allocator is created, the VMA imports that the backend calls from members documented as allocating
/// nothing (docs/design/graphics-vulkan.md section 6, "Imports bound at creation").
/// </summary>
/// <remarks>
/// <para>
/// BRUTAL declares each VMA function as a <c>[LibraryImport("vma")]</c> that compiles to a plain <c>DllImport</c>
/// (<c>Brutal.Vulkan.Vma/Generated/Vma.gen.cs</c>). On the JIT the runtime binds such an import on its first call, and
/// that binding allocates: the runtime's library resolution (<c>NativeLibrary.LoadLibraryCallbackStub</c>) makes a
/// managed copy of the library name, 32 bytes per import. <c>Marshal.PrelinkAll</c> doesn't run that step, so the
/// binding calls each import once, in a form VMA documents as doing nothing: <c>vmaDestroyBuffer</c> and
/// <c>vmaDestroyImage</c> with a null buffer or image and a null allocation (<c>vk_mem_alloc.h</c> 3.3.0: "It is safe to
/// pass null as buffer and/or allocation", and the same for images). NativeAOT also binds these imports lazily, on their
/// first call (nothing configures <c>DirectPInvoke</c>), so the calls bind them at creation there too; the managed cost
/// was measured on the JIT only.
/// </para>
/// <para>
/// Those two are every VMA function the backend reaches from an allocation-free member: each <c>Destroy</c> of a buffer
/// or texture, and the deletion queue that <c>BeginFrame</c> drains. The backend's other VMA calls run where the work
/// allocates anyway: device creation and disposal (<c>vmaCreateAllocator</c>, <c>vmaDestroyAllocator</c>, the leak check's
/// <c>vmaCalculateStatistics</c>), object creation (<c>vmaCreateBuffer</c>, <c>vmaCreateImage</c>,
/// <c>vmaSetAllocationName</c>) and a failed creation's out-of-memory log (<c>vmaGetMemoryProperties</c>,
/// <c>vmaGetHeapBudgets</c>).
/// </para>
/// <para>Stateless; called on the device's owner thread at device creation.</para>
/// </remarks>
internal static class VmaImports
{
    /// <summary>Binds the imports by calling each once with null handles on a live allocator.</summary>
    /// <typeparam name="TNative">Makes the native calls; the real one is a struct, so nothing is boxed.</typeparam>
    /// <param name="native">Makes the native calls.</param>
    /// <param name="allocator">The allocator <c>vmaCreateAllocator</c> just returned; VMA requires a live one.</param>
    /// <returns>
    /// Success; or, when the library or an entry point can't be bound (<see cref="DllNotFoundException"/>,
    /// <see cref="EntryPointNotFoundException"/>), an <see cref="ErrorKind.Unavailable"/> error whose message is
    /// "VMA library missing: " and the runtime's message, as for a missing Vulkan loader. The calls after a failed one
    /// aren't made. Allocates only the failure, plus the runtime's first-call binding on the JIT.
    /// </returns>
    internal static Result Bind<TNative>(TNative native, VmaAllocatorHandle allocator)
        where TNative : INative
    {
        try
        {
            native.DestroyBuffer(allocator, default, default);
            native.DestroyImage(allocator, default, default);
        }
        catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException)
        {
            return new EngineError(ErrorKind.Unavailable, "VMA library missing: " + exception.Message);
        }

        return Result.Success;
    }

    /// <summary>Makes the native calls of the binding and of the factory's rollback, so tests can observe or fail them.</summary>
    internal interface INative
    {
        /// <summary>Calls <c>vmaDestroyBuffer</c> (<c>Brutal.Vulkan.Vma/Generated/Vma.gen.cs:384-389</c>).</summary>
        /// <param name="allocator">The allocator.</param>
        /// <param name="buffer">The buffer; null in the binding.</param>
        /// <param name="allocation">Its allocation; null in the binding.</param>
        public void DestroyBuffer(VmaAllocatorHandle allocator, VkBuffer buffer, VmaAllocation allocation);

        /// <summary>Calls <c>vmaDestroyImage</c> (<c>Brutal.Vulkan.Vma/Generated/Vma.gen.cs:429-434</c>).</summary>
        /// <param name="allocator">The allocator.</param>
        /// <param name="image">The image; null in the binding.</param>
        /// <param name="allocation">Its allocation; null in the binding.</param>
        public void DestroyImage(VmaAllocatorHandle allocator, VkImage image, VmaAllocation allocation);

        /// <summary>Calls <c>vmaDestroyAllocator</c> (<c>Brutal.Vulkan.Vma/Generated/Vma.gen.cs:13-14</c>).</summary>
        /// <param name="allocator">The allocator, destroyed once.</param>
        public void DestroyAllocator(VmaAllocatorHandle allocator);
    }

    /// <summary>The real calls: BRUTAL's generated bindings.</summary>
    internal readonly struct NativeVma : INative
    {
        /// <inheritdoc/>
        public void DestroyBuffer(VmaAllocatorHandle allocator, VkBuffer buffer, VmaAllocation allocation) =>
            Vma.PInvoke.vmaDestroyBuffer(allocator, buffer, allocation);

        /// <inheritdoc/>
        public void DestroyImage(VmaAllocatorHandle allocator, VkImage image, VmaAllocation allocation) =>
            Vma.PInvoke.vmaDestroyImage(allocator, image, allocation);

        /// <inheritdoc/>
        public void DestroyAllocator(VmaAllocatorHandle allocator) => Vma.PInvoke.vmaDestroyAllocator(allocator);
    }
}
