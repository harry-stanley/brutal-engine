using System;

namespace BrutalEngine.Rendering2D.Internal.Planning;

/// <summary>
/// The 2D renderer's planner: pure CPU work over unmanaged scratch, with no device call (docs/design/rendering2d.md,
/// sections 3 and 4). It puts the packet entries a view keeps in draw order.
/// </summary>
internal static class SpritePlanner
{
    /// <summary>
    /// Builds the sort key of every entry a view keeps and sorts the entries by it. Entries with equal keys keep their
    /// order in <paramref name="visible"/>, so the same input always gives the same order.
    /// </summary>
    /// <param name="sprites">The packet's entries.</param>
    /// <param name="visible">
    /// The packet indices of the entries the view keeps, ascending, with NaN entries already culled. May be the start of
    /// the scratch's <see cref="SpritePlanScratch.Indices"/>.
    /// </param>
    /// <param name="layerModes">Each layer's sort mode, by <see cref="RenderLayer.Value"/>: 64 modes.</param>
    /// <param name="scratch">
    /// The working memory, grown to fit. Every visible entry's texture and material get their slots here, whatever its
    /// layer's mode, and later views of the frame see the same slots: the caller calls
    /// <see cref="SpritePlanScratch.BeginFrame"/> once per frame, before the first view.
    /// </param>
    /// <returns>The packet indices in draw order, in the scratch: valid until its next use.</returns>
    /// <remarks>Allocates no managed memory, growth included, except the exception when it throws.</remarks>
    /// <exception cref="ObjectDisposedException"><paramref name="scratch"/> is disposed.</exception>
    /// <exception cref="ArgumentException"><paramref name="layerModes"/> doesn't hold 64 modes.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A visible entry's layer has an undefined mode.</exception>
    /// <exception cref="IndexOutOfRangeException">An index in <paramref name="visible"/> is outside <paramref name="sprites"/>.</exception>
    /// <exception cref="OutOfMemoryException">The scratch can't grow.</exception>
    internal static ReadOnlySpan<uint> Sort(
        ReadOnlySpan<Sprite2D> sprites,
        ReadOnlySpan<uint> visible,
        ReadOnlySpan<LayerSortMode> layerModes,
        SpritePlanScratch scratch)
    {
        scratch.EnsureCapacity(visible.Length);
        if (layerModes.Length != RenderLayer.Count)
        {
            throw new ArgumentException("There must be one sort mode per render layer (64).", nameof(layerModes));
        }

        Span<ulong> keys = scratch.Keys[..visible.Length];
        Span<uint> indices = scratch.Indices[..visible.Length];
        for (int i = 0; i < visible.Length; i++)
        {
            uint index = visible[i];
            ref readonly Sprite2D sprite = ref sprites[(int)index];
            keys[i] = SortKeys.Build(
                sprite,
                layerModes[sprite.Layer.Value],
                scratch.AssignTextureSlot(sprite.Texture),
                scratch.AssignMaterialSlot(sprite.Material));
            indices[i] = index;
        }

        _ = RadixSort.SortStable(keys, indices, scratch);
        return indices;
    }
}
