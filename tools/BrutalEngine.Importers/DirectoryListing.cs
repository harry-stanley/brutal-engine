using System;
using System.Buffers;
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
    /// <summary>Sorts a directory's entries by name, then by kind.</summary>
    /// <param name="entries">The entries as a file system gave them. Not changed.</param>
    /// <returns>
    /// A new array in ordinal order of the names, with a file before a directory of the same name. File systems promise the
    /// order of the names too, but anyone can write one, and the hash and an importer's output depend on it.
    /// </returns>
    public static VfsEntry[] Sort(IReadOnlyList<VfsEntry> entries)
    {
        VfsEntry[] sorted = [.. entries];
        Array.Sort(sorted, static (x, y) =>
        {
            int byName = string.CompareOrdinal(x.Name, y.Name);
            return byName != 0 ? byName : x.Kind.CompareTo(y.Kind);
        });
        return sorted;
    }

    /// <summary>Hashes a directory's entries: their names and kinds, not their lengths.</summary>
    /// <param name="sorted">The entries as <see cref="Sort"/> gives them.</param>
    /// <returns>
    /// The SHA-256 over, for each entry, its name in UTF-8, one zero byte and its <see cref="VfsEntryKind"/> as one byte. A
    /// surrogate without its pair, which Windows allows in a file name, is the three bytes its code point would have.
    /// </returns>
    /// <remarks>
    /// Entries that differ in a name or a kind never give the same bytes. The zero byte ends the name: no file name on
    /// Windows or Linux has one, and no <see cref="VfsPath"/>. A lone surrogate's bytes, <c>ED A0 80</c> to
    /// <c>ED BF BF</c>, are never part of valid UTF-8, where an encoder would write U+FFFD for each of them.
    /// </remarks>
    public static byte[] Hash(ReadOnlySpan<VfsEntry> sorted)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (VfsEntry entry in sorted)
        {
            hash.AppendData(NameBytes(entry.Name));
            hash.AppendData([0, (byte)entry.Kind]);
        }

        return hash.GetHashAndReset();
    }

    /// <summary>Gives a name in UTF-8, with a lone surrogate as the three bytes its code point would have.</summary>
    private static ReadOnlySpan<byte> NameBytes(string name)
    {
        // Three bytes are the most that one UTF-16 unit comes to.
        byte[] bytes = new byte[name.Length * 3];
        int count = 0;
        for (int i = 0; i < name.Length;)
        {
            if (Rune.DecodeFromUtf16(name.AsSpan(i), out Rune rune, out int used) == OperationStatus.Done)
            {
                count += rune.EncodeToUtf8(bytes.AsSpan(count));
            }
            else
            {
                bytes[count++] = 0xED;
                bytes[count++] = (byte)(0x80 | ((name[i] >> 6) & 0x3F));
                bytes[count++] = (byte)(0x80 | (name[i] & 0x3F));
            }

            i += used;
        }

        return bytes.AsSpan(0, count);
    }
}
