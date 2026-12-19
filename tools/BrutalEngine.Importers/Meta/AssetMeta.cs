using System;
using System.Collections.Generic;

namespace BrutalEngine.Importers.Meta;

/// <summary>
/// A source asset's <c>.meta</c> sidecar (<c>hero.png.meta</c> beside <c>hero.png</c>): the importer that cooks the
/// source, that importer's settings, and the ids of the assets the source cooks to.
/// </summary>
/// <remarks>
/// <para>
/// The sidecar format is described in <c>docs/design/asset-pipeline.md</c>, section 1. Sidecars are committed source
/// files, written only by the importer library.
/// </para>
/// <para>
/// This type is immutable once created, and safe to read from any thread. Equality is the compiler-generated record
/// equality: <see cref="Settings"/> and <see cref="Assets"/> compare by reference, not by content.
/// </para>
/// </remarks>
public sealed record AssetMeta
{
    /// <summary>Gets the id of the importer that cooks the source, for example <c>aseprite</c>.</summary>
    /// <value>The <c>importer</c> property of the sidecar.</value>
    public required string Importer { get; init; }

    /// <summary>Gets the version of the importer's settings schema that <see cref="Settings"/> follows.</summary>
    /// <value>The <c>settingsVersion</c> property of the sidecar.</value>
    public required int SettingsVersion { get; init; }

    /// <summary>Gets the importer's settings: the sidecar's <c>settings</c> object as UTF-8 JSON.</summary>
    /// <value>The settings object's JSON text as it was read. The memory is owned by this instance and never changed.</value>
    public required ReadOnlyMemory<byte> Settings { get; init; }

    /// <summary>Gets the assets the source cooks to.</summary>
    /// <value>The <c>assets</c> list of the sidecar, the main asset (name <c>""</c>) first.</value>
    public required IReadOnlyList<AssetMetaEntry> Assets { get; init; }
}
