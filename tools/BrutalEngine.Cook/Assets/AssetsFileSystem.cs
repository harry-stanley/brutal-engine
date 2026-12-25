using System;
using System.Collections.Generic;
using System.IO;
using BrutalEngine.Core;
using BrutalEngine.Platform.Vfs;

namespace BrutalEngine.Cook.Assets;

/// <summary>
/// The assets folder on the disk. It doesn't list a link to a folder, so a walk never gets behind one: two links back to
/// a folder above them would make a tree without a practical end, and one would give every file many times. And it tells a
/// link that leads nowhere from a file. It doesn't write to a file that is a link. The rest is the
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
    /// <remarks>
    /// A link is what it leads to, through any chain of links. One whose target is missing or can't be reached is
    /// <see cref="VfsEntryKind.None"/>, although <see cref="List"/> has it as a file.
    /// </remarks>
    public Result<VfsEntryKind> GetEntryKind(string relativePath)
    {
        Result<VfsEntryKind> kind = folder.GetEntryKind(relativePath);
        return kind.TryGetValue(out VfsEntryKind value) && value == VfsEntryKind.File && LeadsNowhere(new FileInfo(Path.Join(root, relativePath)))
            ? VfsEntryKind.None
            : kind;
    }

    /// <inheritdoc/>
    public Result<byte[]> ReadAllBytes(string relativePath) => folder.ReadAllBytes(relativePath);

    /// <inheritdoc/>
    public Result<Stream> OpenRead(string relativePath) => folder.OpenRead(relativePath);

    /// <inheritdoc/>
    /// <remarks>
    /// A path that is a link, wherever it leads, is <see cref="ErrorKind.Unsupported"/>. The write would replace the link and
    /// leave its target as it was, so what is written would be in this folder only.
    /// </remarks>
    public Result WriteAllBytes(string relativePath, ReadOnlySpan<byte> contents) =>
        relativePath is { Length: > 0 } && new FileInfo(Path.Join(root, relativePath)).LinkTarget is not null
            ? new EngineError(ErrorKind.Unsupported, "it is a link, and writing would replace it")
            : folder.WriteAllBytes(relativePath, contents);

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

    /// <summary>Whether a file is a link without a file at its end.</summary>
    internal static bool LeadsNowhere(FileInfo file)
    {
        try
        {
            return file.LinkTarget is not null && file.ResolveLinkTarget(returnFinalTarget: true) is not { Exists: true };
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // The links can't be followed to an end, as those of a loop.
            return true;
        }
    }
}
