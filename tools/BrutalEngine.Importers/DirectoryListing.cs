using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using BrutalEngine.Platform.Vfs;

namespace BrutalEngine.Importers;

/// <summary>
/// The form a directory's entries have in an import: their order, and the hash that stands for them in an
/// <see cref="ImportRead"/> (docs/design/asset-pipeline.md, section 2). Stateless and thread-safe.
/// </summary>
internal static class DirectoryListing
{
    /// <summary>Sorts a directory's entries by name.</summary>
    /// <param name="entries">The entries as a file system gave them. Not changed.</param>
    /// <returns>
    /// A new array in ordinal order of the names. File systems promise that order too, but anyone can write one, and the
    /// hash and an importer's output depend on it.
    /// </returns>
    public static VfsEntry[] Sort(IReadOnlyList<VfsEntry> entries)
    {
        VfsEntry[] sorted = [.. entries];
        Array.Sort(sorted, static (x, y) => string.CompareOrdinal(x.Name, y.Name));
        return sorted;
    }

    /// <summary>Hashes a directory's entries: their names and kinds, not their lengths.</summary>
    /// <param name="sorted">The entries as <see cref="Sort"/> gives them.</param>
    /// <returns>
    /// The SHA-256 over, for each entry, its name in UTF-8, one zero byte and its <see cref="VfsEntryKind"/> as one byte.
    /// The zero byte ends the name: a <see cref="VfsPath"/> can't contain one, and neither can a file name on Windows or
    /// Linux, so two different directories never give the same bytes.
    /// </returns>
    public static byte[] Hash(ReadOnlySpan<VfsEntry> sorted)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (VfsEntry entry in sorted)
        {
            hash.AppendData(Encoding.UTF8.GetBytes(entry.Name));
            hash.AppendData([0, (byte)entry.Kind]);
        }

        return hash.GetHashAndReset();
    }
}
