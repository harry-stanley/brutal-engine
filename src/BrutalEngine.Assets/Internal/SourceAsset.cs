using BrutalEngine.Platform.Vfs;

namespace BrutalEngine.Assets.Internal;

/// <summary>One asset that a sidecar at <c>res://</c> declares.</summary>
/// <param name="Kind">Its kind. When several sidecars declare its id, that of the first one.</param>
/// <param name="Path">The source file it is made from. When several sidecars declare its id, that of the first one.</param>
/// <param name="Clash">
/// When its id is declared more than once, how often and where, as in "is declared 2 times: in ...". It can't be loaded then.
/// </param>
internal sealed record SourceAsset(AssetKind Kind, VfsPath Path, string? Clash);
