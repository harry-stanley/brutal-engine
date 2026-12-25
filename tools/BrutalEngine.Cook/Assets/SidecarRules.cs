using System;
using System.Buffers;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using BrutalEngine.Importers;
using BrutalEngine.Platform.Vfs;

namespace BrutalEngine.Cook.Assets;

/// <summary>What the scan and the <c>meta</c> verb both say about names and sidecars.</summary>
internal static class SidecarRules
{
    /// <summary>What follows a file's name in that of its sidecar.</summary>
    public const string Ending = ".meta";

    /// <summary>Says that a file can't have a sidecar, because of the length of its name or its path.</summary>
    public const string TooLong = "its name or path is too long for a .meta sidecar beside it";

    /// <summary>Says that a folder is where a sidecar would be.</summary>
    public const string FolderInPlace = "a folder has the name of this sidecar: rename it";

    // The limits that VfsPath documents, in UTF-8.
    private const int MaxNameBytes = 255;
    private const int MaxPathBytes = 1024;

    private static readonly SearchValues<char> _hexadecimal = SearchValues.Create("0123456789abcdef");

    /// <summary>Gives the path of an entry, or null when its name or the path breaks a rule of <see cref="VfsPath"/>.</summary>
    /// <param name="folder">The folder that it is in.</param>
    /// <param name="name">Its name.</param>
    public static VfsPath? PathIn(VfsPath folder, string name)
    {
        // The parser would take a name such as "." or "a/b" for something else.
        return VfsPath.TryParse(StartOf(folder) + name, out VfsPath path) && string.Equals(path.Name, name, StringComparison.Ordinal) ? path : null;
    }

    /// <summary>Says why <see cref="PathIn"/> gave no path.</summary>
    /// <param name="folder">The folder that the entry is in.</param>
    /// <param name="name">Its name.</param>
    /// <param name="shown">What the message calls it.</param>
    public static string DescribeName(VfsPath folder, string name, string shown)
    {
        int bytes = Encoding.UTF8.GetByteCount(name);
        bool isTooLong = bytes > MaxNameBytes || Encoding.UTF8.GetByteCount(StartOf(folder)) + bytes > MaxPathBytes;
        return $"'{shown}' can't be part of a path: {(isTooLong ? "its name or path is too long" : "rename it")}";
    }

    /// <summary>Says why a sidecar belongs to no file.</summary>
    /// <param name="name">Its name, which has the ending in whatever letters.</param>
    /// <param name="siblings">What is in its folder, by name, letter by letter.</param>
    /// <returns>The reason; or null when it has its file.</returns>
    public static string? DescribeOrphan(string name, IReadOnlyDictionary<string, VfsEntryKind> siblings)
    {
        string source = name[..^Ending.Length];
        return !name.EndsWith(Ending, StringComparison.Ordinal) ? "a sidecar's name ends in .meta in lower case: rename it"
            : IsSidecar(source) ? $"'{source}' is a sidecar itself and can't have one: delete it"
            : siblings.GetValueOrDefault(source) != VfsEntryKind.File || IsTemporary(source) ? $"there is no file '{source}' beside it: move it to its file, or delete it"
            : null;
    }

    /// <summary>Says that an importer isn't registered, and which ones are.</summary>
    /// <param name="registry">The registry.</param>
    /// <param name="id">The id that it doesn't have. It can be any text.</param>
    public static string DescribeUnknown(ImporterRegistry registry, string id)
    {
        string known = string.Join(", ", registry.Ids.Select(k => $"'{k}'"));
        return $"the importer {AssetsArguments.Quote(id)} isn't registered; {(known.Length == 0 ? "no importer is" : $"registered are {known}")}";
    }

    /// <summary>Whether a name has a sidecar's ending, in whatever letters.</summary>
    public static bool IsSidecar(string name) => name.EndsWith(Ending, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Whether a name is one that <see cref="DirectoryFileSystem"/> gives a file until it is written: a dot, 16
    /// hexadecimal digits in lower case and <c>.betmp</c>.
    /// </summary>
    public static bool IsTemporary(string name) =>
        name.Length == 23
        && name[0] == '.'
        && !name.AsSpan(1, 16).ContainsAnyExcept(_hexadecimal)
        && name.EndsWith(".betmp", StringComparison.Ordinal);

    /// <summary>Gives what stands in front of a name in a folder.</summary>
    private static string StartOf(VfsPath folder) => folder.RelativePath.Length == 0 ? "res://" : $"{folder}/";
}
