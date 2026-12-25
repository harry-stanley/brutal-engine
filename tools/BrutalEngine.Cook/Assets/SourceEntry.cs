using BrutalEngine.Importers;
using BrutalEngine.Importers.Meta;
using BrutalEngine.Platform.Vfs;

namespace BrutalEngine.Cook.Assets;

/// <summary>A source that a scan found, and what is known about it.</summary>
/// <param name="Path">Its path.</param>
/// <param name="MetaPath">The path of its sidecar, whether there is one or not.</param>
/// <param name="State">Whether it can be imported or needs a sidecar first.</param>
/// <param name="Importer">
/// The importer that its sidecar names, which needn't be the one that claims its extension. Without a sidecar, the one that
/// does.
/// </param>
/// <param name="Meta">The sidecar, or null when it needs one.</param>
/// <param name="MetaBytes">The sidecar's bytes as they were read, or null when it needs one.</param>
internal sealed record SourceEntry(VfsPath Path, VfsPath MetaPath, SourceState State, IImporter Importer, AssetMeta? Meta, byte[]? MetaBytes);
