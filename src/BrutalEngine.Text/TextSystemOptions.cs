using System;
using System.Numerics;
using BrutalEngine.Core.Logging;
using BrutalEngine.Core.Memory;

namespace BrutalEngine.Text;

/// <summary>
/// The settings of a text system: where its unmanaged memory comes from, where it logs, and the limits on its glyph
/// atlases and fonts (docs/design/text.md, section 1).
/// </summary>
/// <remarks>
/// <para>
/// An immutable record, safe to share between threads. Setting a property checks nothing: the ranges in the property
/// docs are checked when a text system is created from these options.
/// </para>
/// <para>
/// The text system loads no fonts and has no atlases yet, so <see cref="AtlasPageSize"/>,
/// <see cref="MaxDynamicPages"/>, <see cref="MaxCachedGlyphs"/> and <see cref="MaxFontBytes"/> are checked and kept,
/// but limit nothing so far.
/// </para>
/// </remarks>
public sealed record TextSystemOptions
{
    private const int SmallestAtlasPageSize = 256;
    private const int LargestAtlasPageSize = 4096;
    private const int LargestMaxDynamicPages = 64;
    private const int SmallestMaxCachedGlyphs = 256;
    private const int LargestMaxCachedGlyphs = 1 << 20;
    private const long LargestMaxFontBytes = 256L * 1024 * 1024;

    /// <summary>
    /// The allocator the text system's unmanaged memory comes from, everything FreeType allocates included. Not owned:
    /// it must outlive the text system.
    /// </summary>
    /// <value>Must not be <see langword="null"/>.</value>
    public required INativeAllocator Allocator { get; init; }

    /// <summary>The logger the text system logs to, under the category <c>Text</c>. Not owned.</summary>
    /// <value><see langword="null"/> by default, which logs nothing.</value>
    public Logger? Logger { get; init; }

    /// <summary>The width and height of one glyph atlas page, in texels.</summary>
    /// <value>1,024 by default; a power of two from 256 to 4,096.</value>
    public int AtlasPageSize { get; init; } = 1024;

    /// <summary>The number of pages each dynamic glyph atlas may have.</summary>
    /// <value>4 by default; from 1 to 64.</value>
    public int MaxDynamicPages { get; init; } = 4;

    /// <summary>The number of glyphs each atlas, and the glyph metrics cache, may hold.</summary>
    /// <value>16,384 by default; from 256 to 1,048,576.</value>
    public int MaxCachedGlyphs { get; init; } = 16384;

    /// <summary>The size of the largest font the text system accepts, in bytes.</summary>
    /// <value>67,108,864 (64 MiB) by default; from 1 to 268,435,456 (256 MiB).</value>
    public long MaxFontBytes { get; init; } = 64L * 1024 * 1024;

    /// <summary>
    /// Throws if an option is outside its documented range; returns normally otherwise. The checks run in the order
    /// <see cref="Allocator"/>, <see cref="AtlasPageSize"/>, <see cref="MaxDynamicPages"/>,
    /// <see cref="MaxCachedGlyphs"/>, <see cref="MaxFontBytes"/>, so the first one broken is named.
    /// </summary>
    /// <remarks>Allocates only when it throws. Safe to call from any thread.</remarks>
    /// <exception cref="ArgumentNullException"><see cref="Allocator"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// Another option is outside its range. The message names the option and
    /// <see cref="ArgumentOutOfRangeException.ActualValue"/> is its value.
    /// </exception>
    internal void Validate()
    {
        const string Parameter = "options";
        if (Allocator is null)
        {
            throw new ArgumentNullException(Parameter, "TextSystemOptions.Allocator must not be null.");
        }

        if (AtlasPageSize is < SmallestAtlasPageSize or > LargestAtlasPageSize || !BitOperations.IsPow2(AtlasPageSize))
        {
            throw new ArgumentOutOfRangeException(
                Parameter, AtlasPageSize, "TextSystemOptions.AtlasPageSize must be a power of two from 256 to 4,096.");
        }

        if (MaxDynamicPages is < 1 or > LargestMaxDynamicPages)
        {
            throw new ArgumentOutOfRangeException(
                Parameter, MaxDynamicPages, "TextSystemOptions.MaxDynamicPages must be from 1 to 64.");
        }

        if (MaxCachedGlyphs is < SmallestMaxCachedGlyphs or > LargestMaxCachedGlyphs)
        {
            throw new ArgumentOutOfRangeException(
                Parameter, MaxCachedGlyphs, "TextSystemOptions.MaxCachedGlyphs must be from 256 to 1,048,576.");
        }

        if (MaxFontBytes is < 1 or > LargestMaxFontBytes)
        {
            throw new ArgumentOutOfRangeException(
                Parameter, MaxFontBytes, "TextSystemOptions.MaxFontBytes must be from 1 to 268,435,456 (256 MiB).");
        }
    }
}
