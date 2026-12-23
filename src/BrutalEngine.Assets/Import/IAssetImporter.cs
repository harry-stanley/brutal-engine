using System;
using System.Collections.Generic;
using BrutalEngine.Core;
using BrutalEngine.Platform.Vfs;

namespace BrutalEngine.Assets;

/// <summary>
/// Gives an asset database its assets straight from source files, in development builds (docs/design/assets.md,
/// section 4). A tool or a game implements it, or wraps the implementation of another.
/// </summary>
/// <remarks>
/// <para>
/// <b>Threads.</b> An implementation is thread-safe. Several workers call it at once, and so does the owner thread of the
/// database: while it creates the database, for <see cref="AssetDatabase.LoadNow"/>, and for everything when there are no
/// workers. Calls that overlap can be for the same source: for two of its assets, for one asset whose load was cancelled
/// and asked for again while the first import still runs, or from two databases. When such calls write new ids into the
/// sidecar, in <see cref="CreateMeta"/> or <see cref="Import"/>, all of them end with the same ids. Cancelling one call
/// doesn't affect another, even if the implementation does the work of both only once.
/// </para>
/// <para>
/// <b>Failures.</b> A problem with a file is a failed result, and its message names the file. After
/// <see cref="ErrorKind.Io"/>, <see cref="ErrorKind.Unavailable"/> and <see cref="ErrorKind.OutOfMemory"/> the same call
/// can succeed although no file has changed, so a caller tries again. After every other kind it waits until a file has
/// changed.
/// </para>
/// <para>
/// An exception is a bug: of the caller when it is one that a member documents, and otherwise of the implementation or of
/// something it calls, such as an importer that a game adds or a file system. A caller has to expect those all the same:
/// it takes one for a failure of that one file, and tries again without waiting for a change. Nobody checks the results on
/// the way, so a caller that has to go on takes a <see langword="null"/>, or a list that throws, for an exception too.
/// </para>
/// <para>
/// <b>Ownership.</b> A caller may keep what a member returns for as long as it likes, and doesn't write to it. The
/// implementation never changes or reuses that memory, but it may return it again. A caller doesn't dispose an importer:
/// whoever made it does, after the last call has returned.
/// </para>
/// <para><b>Allocation.</b> Every member may allocate and read files. None is for use in a frame.</para>
/// </remarks>
public interface IAssetImporter
{
    /// <summary>Reads which assets a <c>.meta</c> sidecar declares, without reading the source or writing anything.</summary>
    /// <param name="files">Where to read.</param>
    /// <param name="metaPath">The sidecar's path: that of the source with <c>.meta</c> behind it.</param>
    /// <returns>
    /// <para>
    /// The assets, the main one first: usually one, more when several are made from one source, and none for a source that
    /// is only part of another asset, such as an image in an atlas.
    /// </para>
    /// <para>
    /// Or a failure: <see cref="ErrorKind.InvalidData"/> for a malformed sidecar, <see cref="ErrorKind.Unsupported"/> for
    /// one of a newer format, or the file system's own, such as <see cref="ErrorKind.NotFound"/>.
    /// </para>
    /// </returns>
    /// <exception cref="ArgumentException">
    /// <paramref name="files"/> is <see langword="null"/>, or <paramref name="metaPath"/> isn't the path of a sidecar.
    /// </exception>
    /// <remarks>
    /// The assets can depend on other files than the sidecar, such as the definition of an atlas for an image in it. A
    /// caller that reads only changed sidecars again doesn't notice when one of those changes.
    /// </remarks>
    public Result<IReadOnlyList<AssetSource>> ReadMeta(VirtualFileSystem files, VfsPath metaPath);

    /// <summary>Writes the sidecar that a source doesn't have yet, with default settings.</summary>
    /// <param name="files">
    /// Where to read. It can be read-only, because an implementation has its own way to write. What it writes can be read
    /// here afterwards.
    /// </param>
    /// <param name="sourcePath">The source's path.</param>
    /// <returns>
    /// <para>
    /// What <see cref="ReadMeta"/> gives for the sidecar that is there now. A sidecar that was there already is read and
    /// not replaced. When the source was moved without its sidecar, the implementation may bring that one here, with the
    /// ids it has.
    /// </para>
    /// <para>
    /// Or a failure: <see cref="ErrorKind.InvalidData"/> for a malformed sidecar that was there already,
    /// <see cref="ErrorKind.Unsupported"/> for a file that no importer handles, and from an implementation that can't write
    /// sidecars; or the file system's own.
    /// </para>
    /// </returns>
    /// <exception cref="ArgumentException">
    /// <paramref name="files"/> is <see langword="null"/>, or <paramref name="sourcePath"/> can't have a sidecar.
    /// </exception>
    public Result<IReadOnlyList<AssetSource>> CreateMeta(VirtualFileSystem files, VfsPath sourcePath);

    /// <summary>Imports one asset of a source: makes the content that a pack would hold for it.</summary>
    /// <param name="request">Which asset, and where to read.</param>
    /// <param name="readPaths">
    /// <para>
    /// Every other <c>res://</c> path that the outcome depends on, after a failure too. The source and its sidecar aren't
    /// among them. Each path is there once, in any order.
    /// </para>
    /// <para>
    /// A path stands for what the import found there, and the asset is out of date when that is no longer so: a file that
    /// was read has other bytes; a directory whose entries were listed has an entry more or less, or one of another name or
    /// kind; or there is something where nothing was. So an asset that failed because a file is missing can be imported
    /// again as soon as that file appears.
    /// </para>
    /// <para>After an exception there is no list, and a caller tries again without waiting for a change.</para>
    /// </param>
    /// <returns>
    /// The asset, which is of the kind that the request names. Or a failure, whose kind says when to try again:
    /// <list type="bullet">
    /// <item><description>
    /// <see cref="ErrorKind.Io"/>, <see cref="ErrorKind.Unavailable"/> or <see cref="ErrorKind.OutOfMemory"/>: a file couldn't
    /// be read, is in use, or changed during the import; or memory ran out. Try again without waiting for a change, because
    /// <paramref name="readPaths"/> may not have the file that failed. An implementation that can't name the file that a
    /// failure depends on gives one of the first two, whatever it got itself, so the list is complete for every other kind.
    /// </description></item>
    /// <item><description>
    /// Every other kind: wait until the source, its sidecar or one of <paramref name="readPaths"/> has changed.
    /// <see cref="ErrorKind.InvalidData"/> is a bad source or sidecar, or a sidecar that doesn't declare the asset with this
    /// kind any more. <see cref="ErrorKind.Unsupported"/> is a source or sidecar that is valid but needs something this
    /// implementation doesn't have, such as an importer or a newer version. <see cref="ErrorKind.NotFound"/> is a missing
    /// file.
    /// </description></item>
    /// <item><description>
    /// <see cref="ErrorKind.Cancelled"/>: the import stopped early because
    /// <see cref="AssetImportRequest.CancellationToken"/> was cancelled. For a caller that didn't cancel it, this is one of
    /// the other kinds.
    /// </description></item>
    /// </list>
    /// </returns>
    /// <exception cref="ArgumentException">
    /// <paramref name="request"/> or its <see cref="AssetImportRequest.Files"/> is <see langword="null"/>, or its
    /// <see cref="AssetImportRequest.MetaPath"/> isn't the path of a sidecar.
    /// </exception>
    /// <remarks>
    /// An import may write the source's sidecar, to give an id to an asset that is new in the source. The caller finds that
    /// as it finds any other change of the sidecar, and imports again. An import whose sidecar has every id it needs doesn't
    /// write it, so that comes to an end.
    /// </remarks>
    public Result<ImportedAsset> Import(AssetImportRequest request, out IReadOnlyList<VfsPath> readPaths);
}
