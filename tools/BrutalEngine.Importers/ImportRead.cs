using System;
using BrutalEngine.Platform.Vfs;

namespace BrutalEngine.Importers;

/// <summary>
/// One file an import read, or looked for in vain. The import's outputs depend on it: when it changes, the source must be
/// imported again (docs/design/asset-pipeline.md, section 2).
/// </summary>
/// <param name="Path">The path, always a <c>res://</c> one.</param>
/// <param name="Kind">What was found there.</param>
/// <param name="Length">
/// The length of the file in bytes; 0 for <see cref="ImportReadKind.Absent"/>. A file that was too long to read (its
/// <paramref name="Sha256"/> is empty) has the length its stream claimed. If the stream claimed none, or too small a one,
/// it is how many bytes had been read when it was refused: one more than the import may read.
/// </param>
/// <param name="Sha256">
/// The SHA-256 of the file's bytes, 32 bytes long; empty for <see cref="ImportReadKind.Absent"/> and for a file that was
/// too long to read.
/// </param>
/// <remarks>
/// <para>
/// Values are stored as given: nothing is checked or copied here. Don't change the memory of the hash; the value is then
/// immutable and safe to use from any thread.
/// </para>
/// <para>
/// Equality is compiler-generated: <see cref="Sha256"/> compares by reference, not by content, so two reads of the same
/// bytes with their hashes in different arrays aren't equal. Compare the hashes' spans instead. No member allocates
/// except the compiler-generated <c>ToString</c>.
/// </para>
/// </remarks>
public readonly record struct ImportRead(VfsPath Path, ImportReadKind Kind, long Length, ReadOnlyMemory<byte> Sha256);
