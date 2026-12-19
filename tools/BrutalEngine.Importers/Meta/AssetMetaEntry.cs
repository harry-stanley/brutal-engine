using BrutalEngine.Assets;

namespace BrutalEngine.Importers.Meta;

/// <summary>
/// One asset a source cooks to, as its <c>.meta</c> sidecar declares it: an entry of the sidecar's <c>assets</c>
/// list.
/// </summary>
/// <param name="Name">
/// The output's name within its source: <c>""</c> for the main asset, which comes first in the list.
/// </param>
/// <param name="Id">The asset's stable id, which every reference to the asset uses.</param>
/// <param name="Kind">The kind of the cooked asset, which picks its loader.</param>
/// <remarks>
/// An immutable value: every member is safe to call from any thread, and none allocates except the
/// compiler-generated <c>ToString</c>. Values are stored as given; nothing is validated here.
/// </remarks>
public readonly record struct AssetMetaEntry(string Name, AssetId Id, AssetKind Kind);
