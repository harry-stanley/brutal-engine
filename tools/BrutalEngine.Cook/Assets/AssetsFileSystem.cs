using System;
using System.Collections.Generic;
using System.IO;
using BrutalEngine.Core;
using BrutalEngine.Platform.Vfs;

namespace BrutalEngine.Cook.Assets;

/// <summary>
/// The assets folder on the disk. It doesn't list a link to a folder, so a walk never gets behind one: two links back to
/// a folder above them would make a tree without a practical end, and one would give every file many times. The rest is the
/// <see cref="DirectoryFileSystem"/>'s, so links to files work, and so does a root that is a link itself.
/// </summary>
/// <remarks>Safe to use from any thread, as <see cref="DirectoryFileSystem"/> is.</remarks>
/// <param name="folder">The file system over the folder.</param>
/// <param name="root">The folder's full path.</param>
internal sealed class AssetsFileSystem(DirectoryFileSystem folder, string root) : IFileSystem
{
    /// <inheritdoc/>
    public bool IsReadOnly => folder.IsReadOnly;

    /// <inheritdoc/>
    public Result<VfsEntryKind> GetEntryKind(string relativePath) => folder.GetEntryKind(relativePath);

    /// <inheritdoc/>
    public Result<byte[]> ReadAllBytes(string relativePath) => folder.ReadAllBytes(relativePath);

    /// <inheritdoc/>
    public Result<Stream> OpenRead(string relativePath) => folder.OpenRead(relativePath);

    /// <inheritdoc/>
    public Result WriteAllBytes(string relativePath, ReadOnlySpan<byte> contents) => folder.WriteAllBytes(relativePath, contents);

    /// <inheritdoc/>
    public Result Delete(string relativePath) => folder.Delete(relativePath);

    /// <inheritdoc/>
    public Result CreateDirectory(string relativePath) => folder.CreateDirectory(relativePath);

    /// <inheritdoc/>
    /// <remarks>
    /// A symbolic link to a folder, or a junction on Windows, is <see cref="ErrorKind.Unsupported"/>, and the message is a
    /// whole sentence. What counts is that there is a target: folders that a cloud service keeps in sync are reparse points
    /// on Windows too, but lead nowhere else. Only the last name of the path is looked at: a folder behind a link is listed
    /// when it is asked for by its path.
    /// </remarks>
    public Result<IReadOnlyList<VfsEntry>> List(string relativePath)
    {
        // First, because it checks the path.
        Result<IReadOnlyList<VfsEntry>> listed = folder.List(relativePath);
        return listed.IsSuccess && relativePath.Length > 0 && new DirectoryInfo(Path.Join(root, relativePath)).LinkTarget is not null
            ? new EngineError(ErrorKind.Unsupported, "it is a link to a folder, and those aren't followed")
            : listed;
    }
}
