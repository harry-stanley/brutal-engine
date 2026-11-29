using System;
using Brutal;
using Brutal.VulkanApi;
using BrutalEngine.Core;
using BrutalEngine.Graphics.Vulkan.Devices;
using BrutalEngine.Graphics.Vulkan.Pipelines;
using BrutalEngine.Graphics.Vulkan.Resources;

namespace BrutalEngine.Graphics.Vulkan.Descriptors;

/// <summary>
/// Writes a bind group's resources into its descriptor set with one <c>vkUpdateDescriptorSets</c> call
/// (docs/design/graphics-vulkan.md section 8, "Writes").
/// </summary>
/// <remarks>
/// <para>
/// Each entry becomes one write of one descriptor at its binding and array element, of the type its layout binding maps to
/// (<see cref="BindingTypeMapping.Map"/>). A buffer entry is written as its buffer, offset and size (0 meaning
/// <c>VK_WHOLE_SIZE</c>), so a transient entry, which reads as the ring's alias buffer and offset, needs no dynamic offset.
/// A texture entry is written in <c>SHADER_READ_ONLY_OPTIMAL</c> for a sampled binding and <c>GENERAL</c> for a storage
/// binding, the layouts section 10 guarantees at use; a sampler entry as its sampler.
/// </para>
/// <para>
/// The front end has already checked the description against the layout and resolved its handles to backend ids, so an
/// entry whose binding isn't in the layout, whose kind doesn't fit the binding's type, or whose id isn't live in its table
/// is a backend bug: it returns an <see cref="ErrorKind.Native"/> error (<see cref="Mismatch"/> or
/// <see cref="StaleResource"/>) with no write, because every entry is resolved before the one call.
/// </para>
/// <para>
/// The writes and their buffer and image infos are built on the stack for up to <see cref="StackEntries"/> entries. That is
/// the writer's own stack bound, not a limit on layouts, which have none; a bigger group builds them in arrays on the
/// managed heap, which allocates. Not thread-safe: the
/// device's owner thread uses it. <see cref="Write"/> allocates no managed memory for up to <see cref="StackEntries"/>
/// entries, on success and on failure.
/// </para>
/// </remarks>
internal sealed unsafe class BindGroupWriter
{
    /// <summary>The most entries whose writes are built on the stack; a bigger group falls back to heap arrays.</summary>
    internal const int StackEntries = 32;

    /// <summary>The message for an entry whose id isn't live in its table.</summary>
    internal const string StaleResource = "bind group entry names no live resource of this device";

    /// <summary>The message for an entry whose binding isn't in the layout, or whose kind doesn't fit the binding's type.</summary>
    internal const string Mismatch = "bind group entry doesn't match a binding of its layout";

    private readonly INative _native;

    /// <summary>Creates the writer of a live device.</summary>
    /// <param name="core">The device; it outlives the writer.</param>
    /// <exception cref="ArgumentNullException"><paramref name="core"/> is <see langword="null"/>.</exception>
    /// <exception cref="ObjectDisposedException"><paramref name="core"/> is disposed.</exception>
    public BindGroupWriter(VulkanDeviceCore core)
        : this(new NativeWrites((core ?? throw new ArgumentNullException(nameof(core))).Device))
    {
    }

    /// <summary>Creates a writer over a given native seam, so tests can count and observe the call.</summary>
    /// <param name="native">Makes the native call.</param>
    /// <exception cref="ArgumentNullException"><paramref name="native"/> is <see langword="null"/>.</exception>
    internal BindGroupWriter(INative native) => _native = native ?? throw new ArgumentNullException(nameof(native));

    /// <summary>Writes a group's entries into its set, as the remarks give it.</summary>
    /// <param name="set">The group's set, allocated with the layout and not in use by the GPU.</param>
    /// <param name="layout">The layout's bindings.</param>
    /// <param name="entries">The group's entries, each with its resource's backend id.</param>
    /// <param name="tables">The tables the ids resolve in.</param>
    /// <returns>Success after the one call, or the internal error with no call.</returns>
    public Result Write(VkDescriptorSet set, ReadOnlySpan<BindGroupLayoutEntry> layout, ReadOnlySpan<Resource> entries, in Tables tables)
    {
        int count = entries.Length;
        bool stack = count <= StackEntries;

        // Sound: each span is a stack local of this frame or a new array, sized for every entry, and the arrays are pinned
        // below for the whole call, which reads them only during the call. An entry's info pointer points into them.
        Span<VkWriteDescriptorSet> writes = stack ? stackalloc VkWriteDescriptorSet[StackEntries] : new VkWriteDescriptorSet[count];
        Span<VkDescriptorBufferInfo> buffers = stack ? stackalloc VkDescriptorBufferInfo[StackEntries] : new VkDescriptorBufferInfo[count];
        Span<VkDescriptorImageInfo> images = stack ? stackalloc VkDescriptorImageInfo[StackEntries] : new VkDescriptorImageInfo[count];
        fixed (VkWriteDescriptorSet* firstWrite = writes)
        fixed (VkDescriptorBufferInfo* firstBuffer = buffers)
        fixed (VkDescriptorImageInfo* firstImage = images)
        {
            for (int i = 0; i < count; i++)
            {
                Resource entry = entries[i];
                BindingType type = default;
                bool found = false;
                for (int j = 0; j < layout.Length && !found; j++)
                {
                    found = layout[j].Binding == entry.Binding;
                    type = layout[j].Type;
                }

                if (!found || entry.Kind != KindOf(type))
                {
                    return new EngineError(ErrorKind.Native, Mismatch);
                }

                if (!Describe(entry, type, tables, firstBuffer + i, firstImage + i))
                {
                    return new EngineError(ErrorKind.Native, StaleResource);
                }

                writes[i] = new VkWriteDescriptorSet
                {
                    DstSet = set,
                    DstBinding = entry.Binding,
                    DstArrayElement = entry.ArrayElement,
                    DescriptorCount = 1,
                    DescriptorType = BindingTypeMapping.Map(type),
                    BufferInfo = entry.Kind == BindGroupEntryKind.Buffer ? firstBuffer + i : null,
                    ImageInfo = entry.Kind == BindGroupEntryKind.Buffer ? null : firstImage + i,
                };
            }

            _native.Update(count, firstWrite);
        }

        return Result.Success;
    }

    // The entry kind a binding type takes.
    private static BindGroupEntryKind KindOf(BindingType type) => type switch
    {
        BindingType.SampledTexture or BindingType.StorageTexture => BindGroupEntryKind.Texture,
        BindingType.Sampler => BindGroupEntryKind.Sampler,
        _ => BindGroupEntryKind.Buffer,
    };

    // Fills the entry's buffer or image info from its table; false when the id isn't live.
    private static bool Describe(in Resource entry, BindingType type, in Tables tables, VkDescriptorBufferInfo* buffer, VkDescriptorImageInfo* image)
    {
        switch (entry.Kind)
        {
            case BindGroupEntryKind.Buffer when tables.Buffers.TryGet(entry.Id, out BufferFactory.Entry live):
                // VK_WHOLE_SIZE is ~0ULL.
                *buffer = new VkDescriptorBufferInfo { Buffer = live.Buffer, Offset = new ByteSize64((ulong)entry.Offset), Range = new ByteSize64(entry.Size == 0 ? ulong.MaxValue : (ulong)entry.Size) };
                return true;
            case BindGroupEntryKind.Texture when tables.Views.TryGet(entry.Id, out ViewFactory.Entry live):
                *image = new VkDescriptorImageInfo { ImageView = live.View, ImageLayout = type == BindingType.StorageTexture ? VkImageLayout.General : VkImageLayout.ShaderReadOnlyOptimal };
                return true;
            case BindGroupEntryKind.Sampler when tables.Samplers.TryGet(entry.Id, out SamplerFactory.Entry live):
                *image = new VkDescriptorImageInfo { Sampler = live.Sampler };
                return true;
            default:
                return false;
        }
    }

    /// <summary>One entry of a group, with its resource resolved to a backend id.</summary>
    /// <param name="Kind">The kind of resource, which names the table <paramref name="Id"/> is in.</param>
    /// <param name="Binding">The binding number in the layout.</param>
    /// <param name="ArrayElement">The element of an array binding.</param>
    /// <param name="Id">The resource's backend id.</param>
    /// <param name="Offset">A buffer entry's first byte; 0 otherwise.</param>
    /// <param name="Size">A buffer entry's bytes, 0 for the rest of the buffer; 0 otherwise.</param>
    internal readonly record struct Resource(BindGroupEntryKind Kind, int Binding, int ArrayElement, ulong Id, long Offset = 0, long Size = 0);

    /// <summary>The device's tables that entries' ids resolve in.</summary>
    /// <param name="Buffers">The buffers.</param>
    /// <param name="Views">The texture views.</param>
    /// <param name="Samplers">The samplers.</param>
    internal readonly record struct Tables(ObjectTable<BufferFactory.Entry> Buffers, ObjectTable<ViewFactory.Entry> Views, ObjectTable<SamplerFactory.Entry> Samplers);

    /// <summary>Makes the native call, so tests can count and observe it.</summary>
    internal interface INative
    {
        /// <summary>Calls <c>vkUpdateDescriptorSets</c> with no copies.</summary>
        /// <param name="count">The number of writes.</param>
        /// <param name="writes">The writes, with their infos; valid during the call only.</param>
        public void Update(int count, VkWriteDescriptorSet* writes);
    }

    /// <summary>The real call, through the device's raw function table (<c>Brutal.Vulkan/Generated/Handles/VkDevice.gen.cs:122</c>).</summary>
    /// <param name="device">The live device.</param>
    internal sealed class NativeWrites(Device device) : INative
    {
        /// <inheritdoc/>
        /// <remarks>
        /// Sound: <paramref name="writes"/> holds <paramref name="count"/> writes whose infos the caller keeps valid and
        /// pinned for the call, which reads them only during the call; no copies, so the copy pointer is null.
        /// </remarks>
        public void Update(int count, VkWriteDescriptorSet* writes) =>
            device.PInvoke.vkUpdateDescriptorSets.Invoke(device.Handle, count, writes, 0, null);
    }
}
