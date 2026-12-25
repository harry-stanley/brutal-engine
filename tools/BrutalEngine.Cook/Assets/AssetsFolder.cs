using System;
using System.IO;
using BrutalEngine.Core;
using BrutalEngine.Platform.Vfs;

namespace BrutalEngine.Cook.Assets;

/// <summary>Opens the folder that an asset verb is given (docs/design/asset-pipeline.md, section 4, "Steps").</summary>
internal static class AssetsFolder
{
    /// <summary>Mounts a folder at <c>res://</c>, read-only.</summary>
    /// <param name="directory">The folder, relative to the working directory or absolute. It can be a link to a folder.</param>
    /// <param name="verifyCase">
    /// Whether each name must be spelled as on the disk, on every system. That lists the folders on the way again for each
    /// call, so a scan, which only uses names it was just given, leaves it off. An import has it on, because the paths in
    /// a source are typed by people.
    /// </param>
    /// <returns>
    /// A virtual file system with that one mount, an <see cref="AssetsFileSystem"/>. Or <see cref="ErrorKind.NotFound"/>
    /// when there is no folder, or a file in its place, with the sentence to print as <c>BEC0005</c>: the run has a
    /// <see cref="CookFindings.MissingInput"/> then, and ends without a summary.
    /// </returns>
    /// <exception cref="ArgumentException"><paramref name="directory"/> is empty or has a null character, which no command line lets through.</exception>
    public static Result<VirtualFileSystem> Mount(string directory, bool verifyCase)
    {
        Result<IFileSystem> opened = Open(directory, isReadOnly: true, verifyCase);
        if (!opened.TryGetValue(out IFileSystem? folder))
        {
            return opened.Error;
        }

        VirtualFileSystem files = new();
        files.Mount("res", folder);
        return files;
    }

    /// <summary>Opens a folder to write sidecars into, with <see cref="MetaWriter"/>.</summary>
    /// <param name="directory">As for <see cref="Mount"/>.</param>
    /// <returns>
    /// An <see cref="AssetsFileSystem"/>, or the failure of <see cref="Mount"/>. It doesn't check letter case, because it is
    /// for names that a scan has just given.
    /// </returns>
    /// <exception cref="ArgumentException">As for <see cref="Mount"/>.</exception>
    public static Result<IFileSystem> OpenForWriting(string directory) => Open(directory, isReadOnly: false, verifyCase: false);

    private static Result<IFileSystem> Open(string directory, bool isReadOnly, bool verifyCase)
    {
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
        try
        {
            DirectoryFileSystem folder = new(new DirectoryFileSystemOptions { RootDirectory = root, IsReadOnly = isReadOnly, VerifyCase = verifyCase });
            return new AssetsFileSystem(folder, root);
        }
        catch (DirectoryNotFoundException)
        {
            string name = AssetsArguments.Quote(directory);

            // A link is never called a file, because on Linux one that leads nowhere exists as a file too.
            bool isFile = File.Exists(root) && new FileInfo(root).LinkTarget is null;
            return new EngineError(ErrorKind.NotFound, isFile ? $"{name} is a file, not a folder" : $"the folder {name} wasn't found");
        }
    }
}
