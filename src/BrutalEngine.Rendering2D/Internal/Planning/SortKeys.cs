using System;
using System.Diagnostics;

namespace BrutalEngine.Rendering2D.Internal.Planning;

/// <summary>
/// Builds the 64-bit sort key of a sprite or a retained draw (docs/design/rendering2d.md, section 3, "Sprites and sort keys").
/// </summary>
/// <remarks>
/// Drawing in ascending key order draws back to front: by layer, then by order, then by the third field, which the
/// layer's <see cref="LayerSortMode"/> chooses. Pure; allocates nothing except the exception when it throws.
/// </remarks>
internal static class SortKeys
{
    private const int LayerShift = 58;
    private const int OrderShift = 42;
    private const int ThirdShift = 10;
    private const int OrderBias = 32_768;
    private const uint SignBit = 0x8000_0000;

    /// <summary>Builds the key of a sprite.</summary>
    /// <param name="sprite">The sprite. In <see cref="LayerSortMode.YSort"/> its <c>Transform.M32</c> must not be NaN.</param>
    /// <param name="mode">The sort mode of the entry's layer.</param>
    /// <param name="textureSlot">The slot of the entry's texture in this frame; used in <see cref="LayerSortMode.Batched"/> only.</param>
    /// <param name="materialSlot">The slot of the entry's material in this frame; used in <see cref="LayerSortMode.Batched"/> only.</param>
    /// <returns>
    /// The layer in bits 63-58, the order plus 32,768 in bits 57-42 and the third field in bits 41-10: the material slot
    /// above the texture slot in <see cref="LayerSortMode.Batched"/>, <see cref="YBits"/> of the pivot's world y in
    /// <see cref="LayerSortMode.YSort"/>, 0 in <see cref="LayerSortMode.Submission"/>. Bits 9-0 are reserved and 0.
    /// </returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="mode"/> isn't a defined mode.</exception>
    internal static ulong Build(in Sprite2D sprite, LayerSortMode mode, ushort textureSlot, ushort materialSlot) =>
        Build(sprite.Layer, sprite.Order, sprite.Transform.M32, mode, textureSlot, materialSlot);

    /// <summary>Builds the key of a retained draw, by the same rule: its transform's translation stands for the pivot.</summary>
    /// <param name="draw">The draw. In <see cref="LayerSortMode.YSort"/> its <c>Transform.M32</c> must not be NaN.</param>
    /// <param name="mode">The sort mode of the draw's layer.</param>
    /// <param name="textureSlot">The slot of the draw's texture in this frame.</param>
    /// <param name="materialSlot">The slot of the draw's material in this frame.</param>
    /// <returns>The key.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="mode"/> isn't a defined mode.</exception>
    internal static ulong Build(in RetainedDraw2D draw, LayerSortMode mode, ushort textureSlot, ushort materialSlot) =>
        Build(draw.Layer, draw.Order, draw.Transform.M32, mode, textureSlot, materialSlot);

    private static ulong Build(RenderLayer layer, short orderInLayer, float y, LayerSortMode mode, ushort textureSlot, ushort materialSlot)
    {
        uint third = mode switch
        {
            LayerSortMode.Batched => ((uint)materialSlot << 16) | textureSlot,
            LayerSortMode.YSort => YBits(y),
            LayerSortMode.Submission => 0,
            _ => throw new ArgumentOutOfRangeException(nameof(mode), mode, "Not a defined LayerSortMode."),
        };

        // The bias makes the order 0 to 65,535, so negative orders sort below positive ones.
        ulong order = (ulong)(orderInLayer + OrderBias);
        return ((ulong)layer.Value << LayerShift) | (order << OrderShift) | ((ulong)third << ThirdShift);
    }

    /// <summary>Maps a float to 32 bits whose unsigned order is the float order, infinities and subnormals included.</summary>
    /// <param name="y">
    /// The value; not NaN, which has no place in the order. Culling drops NaN entries first, so this is checked in Debug
    /// builds only. A Release build doesn't throw for a NaN: it returns bits beyond the infinity of the NaN's sign.
    /// </param>
    /// <returns>The bits. -0.0 and +0.0, which compare equal, both give <c>0x8000_0000</c>.</returns>
    internal static uint YBits(float y)
    {
        Debug.Assert(!float.IsNaN(y), "NaN entries must be culled before their keys are built.");

        // -0.0 + 0.0 is +0.0, and every other value stays as it is.
        uint bits = BitConverter.SingleToUInt32Bits(y + 0f);

        // Positive floats already order by their bits, so they only move above the negative ones; a negative float's
        // bits grow with its magnitude, so all of them flip.
        return (bits & SignBit) == 0 ? bits ^ SignBit : ~bits;
    }
}
