using System.Collections.Generic;
using BrutalEngine.Assets;

namespace BrutalEngine.Importers;

/// <summary>
/// What an <see cref="IImporter"/> declares about itself: its id and versions, the files it claims and the kind of
/// asset it makes (docs/design/asset-pipeline.md, section 2).
/// </summary>
/// <remarks>
/// <para>
/// An object initialiser checks nothing. The rules in the properties' descriptions are checked where a declaration is
/// used, as by <see cref="Meta.AssetMeta.CreateNew"/>.
/// </para>
/// <para>
/// Immutable and safe to use from any thread, as long as nothing changes the list given as <see cref="Extensions"/>.
/// Equality is compiler-generated: <see cref="Extensions"/> compares by reference, not by content.
/// </para>
/// </remarks>
public sealed record ImporterInfo
{
    /// <summary>Gets the importer's id, which a source's <c>.meta</c> sidecar names it by.</summary>
    /// <value>
    /// A lower-case ASCII letter, then at most 31 lower-case ASCII letters, digits or <c>-</c>, for example
    /// <c>image</c>.
    /// </value>
    public required string Id { get; init; }

    /// <summary>Gets the version of the importer's code. Raise it whenever the output bytes can change.</summary>
    /// <value>At least 1.</value>
    public required int Version { get; init; }

    /// <summary>
    /// Gets the version of the importer's settings, as a sidecar records it. Raise it when older settings need to be
    /// migrated, which <see cref="IImporter.NormalizeSettings"/> does.
    /// </summary>
    /// <value>At least 1.</value>
    public required int SettingsVersion { get; init; }

    /// <summary>Gets the file name extensions the importer claims.</summary>
    /// <value>
    /// 1 to 32 extensions, no two the same. Each is 2 to 32 characters: one or more parts of <c>.</c> followed by
    /// lower-case ASCII letters, digits, <c>_</c> or <c>-</c>, for example <c>.png</c> or <c>.atlas.json</c>. None ends
    /// in <c>.meta</c>, the extension of sidecars.
    /// </value>
    public required IReadOnlyList<string> Extensions { get; init; }

    /// <summary>Gets the kind of the main asset of every source, the output named <c>""</c>.</summary>
    /// <value>Any kind but <see langword="default"/>.</value>
    public required AssetKind MainKind { get; init; }

    /// <summary>Gets whether a source without a sidecar may be given one with default settings.</summary>
    /// <value>
    /// <see langword="true"/> by default. <see langword="false"/> for an importer that can't choose defaults, such as
    /// one for shaders, whose entry points have to be named.
    /// </value>
    public bool CreatesMetaAutomatically { get; init; } = true;

    /// <summary>
    /// Gets the versions of anything outside the importer's own code that its output depends on, such as a native
    /// compiler's build tag. A change has the same effect as a change of <see cref="Version"/>.
    /// </summary>
    /// <value>At most 256 characters, none of them a control character; <c>""</c>, the default, when there is nothing.</value>
    public string Fingerprint { get; init; } = "";
}
