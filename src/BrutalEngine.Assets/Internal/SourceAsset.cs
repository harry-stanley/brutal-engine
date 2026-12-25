using System.Collections.Generic;
using BrutalEngine.Platform.Vfs;

namespace BrutalEngine.Assets.Internal;

/// <summary>One asset that a sidecar at <c>res://</c> declares.</summary>
/// <param name="Kind">Its kind. When several sidecars declare its id, that of the first one.</param>
/// <param name="Path">The source file it is made from. When several sidecars declare its id, that of the first one.</param>
/// <param name="Clash">
/// When its id is declared more than once, how often and where, as in "is declared 2 times: in ...". It can't be loaded then.
/// </param>
internal sealed record SourceAsset(AssetKind Kind, VfsPath Path, string? Clash);

/// <summary>What the sidecars at <c>res://</c> declare.</summary>
/// <param name="Assets">Every asset, by its id.</param>
/// <param name="FirstIds">
/// The id of the first asset that each sidecar declares, by the path of its source relative to <c>res://</c>. One that declares
/// nothing isn't here. The text is the key and not the path, whose first lookup would allocate a comparer.
/// </param>
internal sealed record SourceCatalogue(Dictionary<AssetId, SourceAsset> Assets, Dictionary<string, AssetId> FirstIds);
