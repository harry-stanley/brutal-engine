using System;
using System.Text.Json;
using System.Threading;
using BrutalEngine.Assets;
using BrutalEngine.Platform.Vfs;

namespace BrutalEngine.Importers;

/// <summary>
/// What an importer is given for one import: which source it imports, with which settings and within which limits
/// (docs/design/asset-pipeline.md, section 2).
/// </summary>
/// <remarks>
/// Only this library creates contexts, one per import. An importer uses its context only during the
/// <see cref="IImporter.Import"/> call it is passed to, on the thread of that call: a context isn't thread-safe. No
/// member allocates.
/// </remarks>
public sealed class ImportContext
{
    /// <summary>Creates the context of one import.</summary>
    /// <param name="sourcePath">The source's path.</param>
    /// <param name="id">The id of the source's main asset.</param>
    /// <param name="settings">The settings as <see cref="IImporter.NormalizeSettings"/> gave them.</param>
    /// <param name="limits">The limits, checked here.</param>
    /// <param name="cancellationToken">Cancelled when the import's result is no longer wanted.</param>
    /// <exception cref="ArgumentOutOfRangeException">A limit is outside its range. The exception names its property.</exception>
    internal ImportContext(VfsPath sourcePath, AssetId id, JsonElement settings, ImportLimits limits, CancellationToken cancellationToken)
    {
        limits.Validate();
        SourcePath = sourcePath;
        Id = id;
        Settings = settings;
        Limits = limits;
        CancellationToken = cancellationToken;
    }

    /// <summary>Gets the path of the source being imported.</summary>
    /// <value>A <c>res://</c> path.</value>
    public VfsPath SourcePath { get; }

    /// <summary>Gets the id of the source's main asset, the output named <c>""</c>.</summary>
    /// <value>The id in the source's <c>.meta</c> sidecar.</value>
    public AssetId Id { get; }

    /// <summary>Gets the importer's settings for this source.</summary>
    /// <value>
    /// A JSON object in the canonical form <see cref="IImporter.NormalizeSettings"/> gives, at the importer's current
    /// <see cref="ImporterInfo.SettingsVersion"/>. A setting that has its default value is left out.
    /// </value>
    public JsonElement Settings { get; }

    /// <summary>Gets the limits of this import.</summary>
    /// <value>Limits that are each inside their range.</value>
    public ImportLimits Limits { get; }

    /// <summary>
    /// Gets the token that is cancelled when the import's result is no longer wanted. An importer with long work checks
    /// it, and stops early with <see cref="Core.ErrorKind.Cancelled"/>.
    /// </summary>
    public CancellationToken CancellationToken { get; }
}
