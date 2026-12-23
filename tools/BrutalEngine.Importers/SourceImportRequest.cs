using System.Threading;
using BrutalEngine.Platform.Vfs;

namespace BrutalEngine.Importers;

/// <summary>What <see cref="SourceImport.Run"/> imports: which source, from which files, with which importers and limits.</summary>
/// <remarks>
/// An object initialiser checks nothing: <see cref="SourceImport.Run"/> does. Immutable and safe to use from any thread.
/// Equality is compiler-generated: the file system and the registry compare by reference.
/// </remarks>
public sealed record SourceImportRequest
{
    /// <summary>Gets where files are read from.</summary>
    /// <value>A virtual file system with the sources mounted at <c>res://</c>. Nothing is written to it.</value>
    public required VirtualFileSystem Files { get; init; }

    /// <summary>Gets the path of the source's sidecar.</summary>
    /// <value>
    /// The source's own path and <c>.meta</c>, in lower case and under <c>res://</c>, for example <c>res://hero.png.meta</c>.
    /// </value>
    public required VfsPath MetaPath { get; init; }

    /// <summary>Gets the importers, one of which the sidecar names.</summary>
    /// <value>A frozen registry.</value>
    public required ImporterRegistry Registry { get; init; }

    /// <summary>Gets how much the import may read and produce.</summary>
    /// <value>Limits that are each inside their range; the defaults of <see cref="ImportLimits"/> when not set.</value>
    public ImportLimits Limits { get; init; } = new();

    /// <summary>Gets whether an output that the sidecar doesn't list gets a new id.</summary>
    /// <value>
    /// <see langword="false"/> by default: such an output fails the import. <see langword="true"/> only for a caller that then
    /// writes <see cref="SourceImportResult.Meta"/> to the sidecar. The new ids are random, so without that the next import
    /// gives others.
    /// </value>
    public bool AllowNewOutputs { get; init; }

    /// <summary>Gets the token to cancel when the result is no longer wanted.</summary>
    /// <value>Also given to the importer, as <see cref="ImportContext.CancellationToken"/>.</value>
    public CancellationToken CancellationToken { get; init; }
}
