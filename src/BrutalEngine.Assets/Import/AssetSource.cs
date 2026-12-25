using BrutalEngine.Platform.Vfs;

namespace BrutalEngine.Assets;

/// <summary>
/// One asset that a source file's <c>.meta</c> sidecar declares (docs/design/assets.md, section 4), or one of a database's
/// catalogue, which can come from a pack too (<see cref="AssetDatabase.GetCatalogue"/>).
/// </summary>
/// <param name="Id">The asset's id, which it keeps when the source is moved together with its sidecar.</param>
/// <param name="Kind">The asset's kind, which picks its loader.</param>
/// <param name="SourcePath">
/// The path of the source, without the sidecar's <c>.meta</c>. The assets of one source all have the same. In a catalogue it's
/// the default one for an asset that a pack has without a path.
/// </param>
/// <remarks>
/// An immutable value, safe to use from any thread. Values are stored as given: nothing is checked here. Two are equal when
/// all three values are. <c>default(AssetSource)</c> names no asset: its id, kind and path are the default ones. No member
/// allocates, except the compiler-generated <c>ToString</c>.
/// </remarks>
public readonly record struct AssetSource(AssetId Id, AssetKind Kind, VfsPath SourcePath);
