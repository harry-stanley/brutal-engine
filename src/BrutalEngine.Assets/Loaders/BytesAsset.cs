using System;

namespace BrutalEngine.Assets.Loaders;

/// <summary>
/// A loaded asset that is just bytes, such as a data file only the game can read: what <see cref="BytesLoader"/> makes
/// of a <c>BLOB</c> asset (docs/design/assets.md section 4).
/// </summary>
/// <remarks>This type is immutable and thread-safe, and owns nothing to free. No member allocates.</remarks>
public sealed class BytesAsset
{
    /// <summary>Creates the asset over an array it takes over: nothing else may write to it.</summary>
    /// <param name="data">The asset's bytes.</param>
    internal BytesAsset(byte[] data) => Data = data;

    /// <summary>The asset's bytes; empty for an asset with no content.</summary>
    public ReadOnlyMemory<byte> Data { get; }
}
