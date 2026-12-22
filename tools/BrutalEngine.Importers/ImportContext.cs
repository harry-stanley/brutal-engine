using System;
using System.IO;
using System.Text.Json;
using System.Threading;
using BrutalEngine.Assets;
using BrutalEngine.Core;
using BrutalEngine.Platform.Vfs;

namespace BrutalEngine.Importers;

/// <summary>
/// What an importer is given for one import: which source it imports, with which settings and within which limits, and
/// the files it may read (docs/design/asset-pipeline.md, section 2).
/// </summary>
/// <remarks>
/// <para>
/// Only this library creates contexts, one per import. An importer uses its context only during the
/// <see cref="IImporter.Import"/> call it is passed to, on the thread of that call: a context isn't thread-safe.
/// </para>
/// <para>
/// <b>Reads.</b> <see cref="ReadSource"/> and <see cref="ReadFile"/> read a whole file into new memory, which belongs to
/// the caller: the context keeps no file contents. Each file they read, and each path where they found no file, is
/// recorded as an <see cref="ImportRead"/>, once however often it is read. What is recorded is what the outputs depend
/// on. Reads aren't held to <see cref="Limits"/> yet, and don't look at <see cref="CancellationToken"/>.
/// </para>
/// <para>
/// <b>Changes.</b> A file that is read again must still be what it was. If it has other bytes, is gone or has appeared
/// since, the read fails, because the outputs would mix two versions; the record stays as it was.
/// </para>
/// <para><b>Allocation.</b> The two reads allocate; the properties don't.</para>
/// </remarks>
public sealed class ImportContext
{
    private readonly VirtualFileSystem _files;
    private readonly ReadRecorder _reads;

    /// <summary>Creates the context of one import.</summary>
    /// <param name="files">Where files are read from.</param>
    /// <param name="reads">Where they are recorded.</param>
    /// <param name="sourcePath">The source's path.</param>
    /// <param name="id">The id of the source's main asset.</param>
    /// <param name="settings">The settings as <see cref="IImporter.NormalizeSettings"/> gave them.</param>
    /// <param name="limits">The limits, checked here.</param>
    /// <param name="cancellationToken">Cancelled when the import's result is no longer wanted.</param>
    /// <exception cref="ArgumentOutOfRangeException">A limit is outside its range. The exception names its property.</exception>
    internal ImportContext(
        VirtualFileSystem files,
        ReadRecorder reads,
        VfsPath sourcePath,
        AssetId id,
        JsonElement settings,
        ImportLimits limits,
        CancellationToken cancellationToken)
    {
        limits.Validate();
        _files = files;
        _reads = reads;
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
    /// it, and stops early with <see cref="ErrorKind.Cancelled"/>.
    /// </summary>
    public CancellationToken CancellationToken { get; }

    /// <summary>Reads the source: the file at <see cref="SourcePath"/>.</summary>
    /// <returns>Its bytes, read again on every call; or a failure, as <see cref="ReadFile"/> returns it.</returns>
    public Result<ReadOnlyMemory<byte>> ReadSource() => Read(SourcePath);

    /// <summary>Reads another file the source needs, such as an image that a tileset names.</summary>
    /// <param name="path">The file's path. Only <c>res://</c> files can be read in an import.</param>
    /// <returns>
    /// The file's bytes, in memory that belongs to the caller; or a failure:
    /// <list type="bullet">
    /// <item><description>
    /// <see cref="ErrorKind.NotFound"/>, the file system's own: there is no file at the path (nothing, or a directory), or
    /// nothing is mounted at <c>res://</c>. Recorded as <see cref="ImportReadKind.Absent"/>, because the import may give
    /// something else once the file is there.
    /// </description></item>
    /// <item><description>
    /// <see cref="ErrorKind.InvalidData"/>: the path isn't a <c>res://</c> one. A failure and not an exception, because
    /// the path can come from a source. The file isn't opened, and nothing is recorded.
    /// </description></item>
    /// <item><description>
    /// <see cref="ErrorKind.Unavailable"/>, "... changed during the import": the path was read before, and what is there
    /// now isn't what was there then.
    /// </description></item>
    /// <item><description>
    /// <see cref="ErrorKind.Io"/> when reading fails part way, and any other failure to open the file as the file system
    /// gives it, such as <see cref="ErrorKind.Unavailable"/>. Nothing is recorded: it says nothing about the file.
    /// </description></item>
    /// </list>
    /// </returns>
    /// <exception cref="ArgumentException"><paramref name="path"/> is <c>default(VfsPath)</c>.</exception>
    public Result<ReadOnlyMemory<byte>> ReadFile(VfsPath path) => path.IsDefault
        ? throw new ArgumentException("The path is default(VfsPath), which is not a path.", nameof(path))
        : Read(path);

    /// <summary>Reads a file and records what was found.</summary>
    /// <param name="path">The file's path.</param>
    /// <returns>As <see cref="ReadFile"/> documents.</returns>
    private Result<ReadOnlyMemory<byte>> Read(VfsPath path)
    {
        if (!string.Equals(path.Scheme, "res", StringComparison.Ordinal))
        {
            return new EngineError(ErrorKind.InvalidData, $"'{path}' can't be read in an import: only res:// files can");
        }

        // TODO(#853): hold reads to Limits and the cancellation token.
        Result<Stream> opened = _files.OpenRead(path);
        if (!opened.TryGetValue(out Stream? stream))
        {
            return opened.Error.Kind == ErrorKind.NotFound && _reads.AddAbsent(path).TryGetError(out EngineError appeared)
                ? appeared
                : opened.Error;
        }

        Result<byte[]> read = ReadToEnd(stream, path);
        if (!read.TryGetValue(out byte[]? contents))
        {
            return read.Error;
        }

        return _reads.AddFile(path, contents).TryGetError(out EngineError changed)
            ? changed
            : new Result<ReadOnlyMemory<byte>>(contents);
    }

    /// <summary>Reads a stream to its end and disposes it, whatever happens.</summary>
    /// <param name="stream">The stream.</param>
    /// <param name="path">The file's path, for the message.</param>
    /// <returns>Its bytes in an array of their own, or <see cref="ErrorKind.Io"/>.</returns>
    private static Result<byte[]> ReadToEnd(Stream stream, VfsPath path)
    {
        try
        {
            using (stream)
            {
                using MemoryStream contents = new();
                stream.CopyTo(contents);
                return contents.ToArray();
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return new EngineError(ErrorKind.Io, $"'{path}' can't be read: {exception.Message}", exception.HResult);
        }
    }
}
