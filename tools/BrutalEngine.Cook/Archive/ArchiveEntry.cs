using System;
using System.IO;

namespace BrutalEngine.Cook.Archive;

/// <summary>One archive entry: a directory, or a file and the path it is read from.</summary>
/// <param name="Path">The <c>/</c>-separated path relative to the archived folder; empty for the folder itself.</param>
/// <param name="Source">The file to read, or null for a directory.</param>
/// <param name="Mode">The mode the archive records.</param>
internal readonly record struct ArchiveEntry(string Path, string? Source, UnixFileMode Mode)
{
    /// <summary>0755: directories and executables.</summary>
    public const UnixFileMode ExecutableMode = (UnixFileMode)0x1ED;

    /// <summary>0644: every other file, whatever mode it has on disk.</summary>
    public const UnixFileMode RegularMode = (UnixFileMode)0x1A4;

    /// <summary>Gets whether the entry is a directory.</summary>
    public bool IsDirectory => Source is null;

    /// <summary>The entry's name in the archive.</summary>
    /// <param name="root">The top-level folder name.</param>
    /// <returns><c>&lt;root&gt;/&lt;path&gt;</c>, with a trailing <c>/</c> for a directory.</returns>
    public string Name(string root) =>
        Path.Length == 0 ? $"{root}/" : IsDirectory ? $"{root}/{Path}/" : $"{root}/{Path}";

    /// <summary>Opens the file for reading.</summary>
    /// <returns>The open file; the caller disposes it.</returns>
    /// <exception cref="ArchiveInputException">The file can't be opened.</exception>
    public FileStream OpenSource()
    {
        try
        {
            return File.OpenRead(Source!);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new ArchiveInputException($"can't read '{Source}': {e.Message}", e);
        }
    }
}
