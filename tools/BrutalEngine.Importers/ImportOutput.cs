using System;
using System.Collections.Generic;
using BrutalEngine.Assets;

namespace BrutalEngine.Importers;

/// <summary>One cooked asset an import produces (docs/design/asset-pipeline.md, section 2).</summary>
/// <param name="Name">
/// The output's name within its source: <c>""</c> for the main asset, otherwise the name its <c>.meta</c> sidecar lists
/// it by.
/// </param>
/// <param name="Kind">The kind of the asset, which picks its loader.</param>
/// <param name="Data">The cooked bytes, uncompressed.</param>
/// <param name="Dependencies">The ids of the assets that must be loaded before this one; empty when there are none.</param>
/// <remarks>
/// <para>
/// Values are stored as given: nothing is checked or copied here. Don't change the memory or the list afterwards; the
/// value is then immutable and safe to use from any thread.
/// </para>
/// <para>
/// Equality is compiler-generated: <see cref="Data"/> and <see cref="Dependencies"/> compare by reference, not by
/// content, so two outputs with equal bytes in different arrays aren't equal. No member allocates except the
/// compiler-generated <c>ToString</c>. <c>default(ImportOutput)</c> has a <see langword="null"/> name and list.
/// </para>
/// </remarks>
public readonly record struct ImportOutput(string Name, AssetKind Kind, ReadOnlyMemory<byte> Data, IReadOnlyList<AssetId> Dependencies);
