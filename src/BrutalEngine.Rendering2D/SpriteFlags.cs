using System;
using System.Diagnostics.CodeAnalysis;

namespace BrutalEngine.Rendering2D;

/// <summary>Per-sprite drawing flags.</summary>
/// <remarks>
/// <para>
/// Backed by a <see langword="byte"/>, so a sprite can hold its flags in one byte. <see cref="None"/> is
/// <c>default(SpriteFlags)</c>. The flags combine: <see cref="FlipX"/> | <see cref="FlipY"/> mirrors both ways.
/// The 2D renderer's planner reads them to cull sprites and to write their instances.
/// </para>
/// <para>The values are fixed: new flags are only ever added, never renumbered.</para>
/// </remarks>
[Flags]
[SuppressMessage(
    "Naming",
    "CA1711:Identifiers should not have incorrect suffix",
    Justification = "The design note's name (docs/design/rendering2d.md section 1), as .NET's own BindingFlags: a set of per-sprite flags.")]
public enum SpriteFlags : byte
{
    /// <summary>No flag (value 0), the default: the sprite draws unmirrored.</summary>
    None = 0,

    /// <summary>Mirrors the sprite's quad horizontally about its pivot.</summary>
    FlipX = 1,

    /// <summary>Mirrors the sprite's quad vertically about its pivot.</summary>
    FlipY = 2,
}
