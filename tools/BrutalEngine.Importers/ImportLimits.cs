using System;
using BrutalEngine.Importers.Meta;

namespace BrutalEngine.Importers;

/// <summary>
/// How much one import may read and produce, so that a crafted source can't exhaust the machine
/// (docs/design/asset-pipeline.md, sections 2 and 6). Each importer has further limits for its own format.
/// </summary>
/// <remarks>
/// An object initialiser checks nothing: a value outside its range is refused when an import's
/// <see cref="ImportContext"/> is created. Immutable and safe to use from any thread.
/// </remarks>
public sealed record ImportLimits
{
    /// <summary>Gets the largest source, in bytes.</summary>
    /// <value>1 to <see cref="Array.MaxLength"/>, because a source is held in one array; 256 MiB by default.</value>
    public long MaxSourceBytes { get; init; } = 256L << 20;

    /// <summary>Gets how many reads of other files, sidecars and directories one import may make, all together.</summary>
    /// <value>At least 1; 16,384 by default.</value>
    public int MaxReadFiles { get; init; } = 16_384;

    /// <summary>Gets how many bytes one import may read, its source and every other file together.</summary>
    /// <value>At least 1; 1 GiB by default.</value>
    public long MaxReadBytes { get; init; } = 1L << 30;

    /// <summary>Gets how many outputs one import may produce, the main asset included.</summary>
    /// <value>1 to 1,024, the most assets a <c>.meta</c> sidecar lists; 1,024 by default.</value>
    public int MaxOutputs { get; init; } = 1024;

    /// <summary>Gets the largest <see cref="ImportOutput.Data"/> of one output, in bytes.</summary>
    /// <value>
    /// 1 to <see cref="Array.MaxLength"/>, because an output is held in one array; 1 GiB by default, which is below the
    /// largest asset an asset database loads by default (1.5 GiB).
    /// </value>
    public long MaxOutputBytes { get; init; } = 1L << 30;

    /// <summary>Checks that every limit is inside its range.</summary>
    /// <exception cref="ArgumentOutOfRangeException">A limit isn't. The exception names its property.</exception>
    internal void Validate()
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(MaxSourceBytes, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(MaxSourceBytes, Array.MaxLength);
        ArgumentOutOfRangeException.ThrowIfLessThan(MaxReadFiles, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(MaxReadBytes, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(MaxOutputs, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(MaxOutputs, AssetMeta.MaxAssets);
        ArgumentOutOfRangeException.ThrowIfLessThan(MaxOutputBytes, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(MaxOutputBytes, Array.MaxLength);
    }
}
