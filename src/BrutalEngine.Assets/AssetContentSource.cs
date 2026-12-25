using System;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using BrutalEngine.Assets.Packs;
using BrutalEngine.Core;

namespace BrutalEngine.Assets;

/// <summary>
/// An asset's content for a loader that reads it piece by piece while the asset is in use, such as long audio. A loader
/// in <see cref="AssetContentMode.Stream"/> mode gets one for each load (<see cref="AssetLoadContext.Content"/>), keeps
/// it, and opens streams from it (docs/design/assets.md section 4).
/// </summary>
/// <remarks>
/// <para>
/// Only the asset database creates sources, one for each load (<see cref="AssetDatabase.LoadNow"/>). It owns them: a source
/// stays usable while its asset is loaded. It ends when the asset is unloaded (<see cref="AssetDatabase.ProcessCompletions"/>),
/// when the database is disposed, or when the load fails. Nothing disposes a source.
/// </para>
/// <para>
/// Thread-safe: any thread may use any member, also while the database unloads the asset. Each stream belongs to one
/// reader at a time, but several can be read at once.
/// </para>
/// </remarks>
public sealed class AssetContentSource
{
    private readonly AssetId _id;

    // Opens a stream over the content. Null once released.
    private volatile Func<Result<Stream>>? _open;

    /// <summary>Creates the source of one entry's content. It reads nothing.</summary>
    /// <param name="pack">The pack that holds the entry. The source doesn't own it.</param>
    /// <param name="index">The entry's index, from 0 to <see cref="AssetPack.EntryCount"/> - 1.</param>
    /// <exception cref="ArgumentNullException"><paramref name="pack"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="index"/> is negative, or <see cref="AssetPack.EntryCount"/> or more.
    /// </exception>
    /// <exception cref="ArgumentException">The entry is compressed, so it can't be read as a stream.</exception>
    internal AssetContentSource(AssetPack pack, int index)
    {
        ArgumentNullException.ThrowIfNull(pack);
        AssetPackEntry entry = pack.GetEntry(index);
        if (entry.Compression != PackCompression.None)
        {
            throw new ArgumentException(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"{pack.Name}: entry {index} Compression {entry.Compression}, but only an uncompressed entry can be read as a stream"),
                nameof(index));
        }

        _id = entry.Id;
        _open = () => pack.OpenContent(index);
        Length = entry.Length;
    }

    /// <summary>Creates the source of content that is in memory.</summary>
    /// <param name="id">The asset's id.</param>
    /// <param name="data">The content, which nobody changes. It's copied only when it isn't an array's.</param>
    internal AssetContentSource(AssetId id, ReadOnlyMemory<byte> data)
    {
        if (!MemoryMarshal.TryGetArray(data, out ArraySegment<byte> bytes))
        {
            bytes = new ArraySegment<byte>(data.ToArray());
        }

        _id = id;
        _open = () => new MemoryStream(bytes.Array!, bytes.Offset, bytes.Count, writable: false);
        Length = data.Length;
    }

    /// <summary>The content's size in bytes. It stays readable after the asset is unloaded.</summary>
    public long Length { get; }

    /// <summary>Opens a new stream over the content, from its start.</summary>
    /// <returns>
    /// The stream, at position 0, which the caller disposes; or <see cref="ErrorKind.Unavailable"/>, naming the asset,
    /// when the asset was unloaded or its pack disposed.
    /// </returns>
    /// <remarks>
    /// <para>
    /// The stream is read-only and seekable, and has a position of its own. It reads as the streams of
    /// <see cref="AssetPack.OpenContent"/> do: at most 256 KiB per read, without checking the bytes against the pack's
    /// checksum, and a read that fails throws. The content of a source (<see cref="AssetDatabaseOptions.Importer"/>) is in
    /// memory: a read of it gives as much as there is, and neither fails nor ends with a pack.
    /// </para>
    /// <para>
    /// Unloading the asset doesn't end the streams that are already open. They work until the pack is disposed; their
    /// reads then throw <see cref="ObjectDisposedException"/>.
    /// </para>
    /// <para>
    /// Opening reads nothing. It allocates the stream; or, when it fails, the error's message, and the pack's exception
    /// too unless the asset was unloaded before the call.
    /// </para>
    /// </remarks>
    public Result<Stream> OpenRead()
    {
        // Read once: another thread may release the source after the check.
        Func<Result<Stream>>? open = _open;
        if (open is not null)
        {
            try
            {
                return open();
            }
            catch (ObjectDisposedException)
            {
                // The game may dispose the pack as soon as the asset is released, so right after the read above too.
            }
        }

        return new EngineError(
            ErrorKind.Unavailable,
            $"asset {_id}: its content can't be opened, because the asset was unloaded or its pack disposed");
    }

    /// <summary>
    /// Ends the source, when its asset is unloaded or its load fails: every later <see cref="OpenRead"/> returns
    /// <see cref="ErrorKind.Unavailable"/>, and the streams that are open keep working. Calling it again does nothing.
    /// </summary>
    internal void Release() => _open = null;
}
