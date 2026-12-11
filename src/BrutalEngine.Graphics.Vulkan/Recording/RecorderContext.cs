using BrutalEngine.Graphics.Backend;
using BrutalEngine.Graphics.Vulkan.Descriptors;
using BrutalEngine.Graphics.Vulkan.Pipelines;
using BrutalEngine.Graphics.Vulkan.Resources;

namespace BrutalEngine.Graphics.Vulkan.Recording;

/// <summary>
/// The device's tables a frame's command stream resolves its backend ids in (docs/design/graphics-vulkan.md section 6,
/// "The resource tracker and leak report"), for <see cref="FrameRecorder.Record"/>: one lookup per id a record names.
/// </summary>
/// <param name="Objects">
/// The front end's handle table, read only for debug-group labels (a pass's or group's <c>DebugLabel</c> to its UTF-8
/// name). Attachment sizes don't use it: a view keeps its texture's id from creation
/// (<see cref="ViewFactory.Entry.Texture"/>).
/// </param>
/// <param name="Textures">The live textures, by id.</param>
/// <param name="Views">The live texture views, by id: a pass's attachments.</param>
/// <param name="Buffers">The live buffers, by id: vertex and index buffers.</param>
/// <param name="GraphicsPipelines">The live graphics pipelines, by id, each with its layout.</param>
/// <param name="ComputePipelines">The live compute pipelines, by id, each with its layout.</param>
/// <param name="BindGroups">The live bind groups, by id: each one's descriptor set and the pool it came from.</param>
/// <remarks>
/// The tables are the device's own, not copies: a lookup sees every object created or destroyed before the call. Immutable;
/// used on the device's owner thread, like the tables. Recording passes it by reference and allocates nothing for it.
/// </remarks>
internal readonly record struct RecorderContext(
    BackendObjectTable Objects,
    ObjectTable<TextureFactory.Entry> Textures,
    ObjectTable<ViewFactory.Entry> Views,
    ObjectTable<BufferFactory.Entry> Buffers,
    ObjectTable<PipelineCache.Entry> GraphicsPipelines,
    ObjectTable<PipelineCache.Entry> ComputePipelines,
    ObjectTable<PersistentPools.PooledSet> BindGroups);
