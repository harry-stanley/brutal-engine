using System;
using System.Collections.Generic;
using System.IO;

namespace BrutalEngine.Cook.Archive;

/// <summary>Lists the entries of the archived folder, in archive order, with their modes.</summary>
internal static class ArchiveEntries
{
    /// <summary>Walks <see cref="ArchiveOptions.Directory"/>.</summary>
    /// <param name="options">The command line.</param>
    /// <param name="entries">
    /// The folder itself (path empty), then every file and directory under it, hidden ones included, sorted by path in
    /// ordinal order (so a directory comes before its contents). Directories and each executable get 0755, every other
    /// file 0644.
    /// </param>
    /// <param name="error">On failure, one sentence naming the problem; otherwise null.</param>
    /// <returns>
    /// <see cref="CookExitCode.Success"/>; <see cref="CookExitCode.InputNotFound"/> when the folder is missing or
    /// isn't a folder, holds a symbolic link (the first one found is named) or can't be listed; or
    /// <see cref="CookExitCode.Usage"/> when an executable names no file under the folder.
    /// </returns>
    public static CookExitCode Collect(ArchiveOptions options, out List<ArchiveEntry> entries, out string? error)
    {
        entries = [new ArchiveEntry(string.Empty, null, ArchiveEntry.ExecutableMode)];
        if (!Directory.Exists(options.Directory))
        {
            error = $"folder '{options.Directory}' not found.";
            return CookExitCode.InputNotFound;
        }

        // Every entry, hidden and system ones included, and a listing failure reported rather than skipped.
        var enumeration = new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = false };
        var executables = new HashSet<string>(options.Executables, StringComparer.Ordinal);
        try
        {
            error = Walk(new DirectoryInfo(options.Directory), string.Empty, executables, enumeration, entries);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            error = $"can't list '{options.Directory}': {e.Message}";
        }

        if (error is not null)
        {
            return CookExitCode.InputNotFound;
        }

        foreach (string executable in options.Executables)
        {
            if (!entries.Exists(entry => !entry.IsDirectory && entry.Path == executable))
            {
                error = $"--executable '{executable}' names no file under '{options.Directory}' (paths are relative and '/'-separated).";
                return CookExitCode.Usage;
            }
        }

        entries.Sort(static (a, b) => string.CompareOrdinal(a.Path, b.Path));
        return CookExitCode.Success;
    }

    // Adds every entry under `directory`, its paths starting with `prefix`. Returns an error naming the first link.
    private static string? Walk(
        DirectoryInfo directory, string prefix, HashSet<string> executables, EnumerationOptions enumeration, List<ArchiveEntry> entries)
    {
        foreach (FileSystemInfo info in directory.EnumerateFileSystemInfos("*", enumeration))
        {
            string path = prefix + info.Name;
            if (info.LinkTarget is not null)
            {
                return $"'{info.FullName}' is a symbolic link; the folder must hold only files and directories.";
            }

            if (info is DirectoryInfo child)
            {
                entries.Add(new ArchiveEntry(path, null, ArchiveEntry.ExecutableMode));
                string? error = Walk(child, path + "/", executables, enumeration, entries);
                if (error is not null)
                {
                    return error;
                }
            }
            else
            {
                entries.Add(new ArchiveEntry(path, info.FullName, executables.Contains(path) ? ArchiveEntry.ExecutableMode : ArchiveEntry.RegularMode));
            }
        }

        return null;
    }
}
