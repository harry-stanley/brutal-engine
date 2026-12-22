using System;
using System.Diagnostics;

namespace BrutalEngine.Rendering2D.Internal.Planning;

/// <summary>
/// The 2D renderer's planner: pure CPU work over unmanaged scratch, with no device call (docs/design/rendering2d.md,
/// sections 3 and 4). It culls a packet's entries against a view, puts those the view keeps in draw order and cuts them
/// into batches.
/// </summary>
internal static class SpritePlanner
{
    /// <summary>
    /// Plans one view of a packet: <see cref="Cull"/>, then <see cref="Sort"/>, then the batches. A batch is a run of
    /// entries with the same texture view and the same material, compared as handles and never as slots, so textures that
    /// share the last slot still get batches of their own. A change of layer or order alone doesn't end a batch.
    /// </summary>
    /// <param name="sprites">The packet's entries.</param>
    /// <param name="visibleBounds">The view's <see cref="CameraView2D.VisibleBounds"/>.</param>
    /// <param name="pixelsPerUnit">The virtual pixels per world unit, or 0 for no snapping: see <see cref="Cull"/>.</param>
    /// <param name="layerModes">Each layer's sort mode, by <see cref="RenderLayer.Value"/>: 64 modes.</param>
    /// <param name="scratch">
    /// The working memory, grown to fit. The caller calls <see cref="SpritePlanScratch.BeginFrame"/> once per frame, before
    /// the first view.
    /// </param>
    /// <param name="layers">The render layers to draw, as <see cref="Cull"/> takes them.</param>
    /// <returns>
    /// The plan. It lives in the scratch, so the next plan on the same scratch replaces it, also when that one throws.
    /// </returns>
    /// <remarks>Allocates no managed memory, growth included, except the exception when it throws.</remarks>
    /// <exception cref="ObjectDisposedException"><paramref name="scratch"/> is disposed.</exception>
    /// <exception cref="ArgumentException"><paramref name="layerModes"/> doesn't hold 64 modes.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A kept entry's layer has an undefined mode.</exception>
    /// <exception cref="OutOfMemoryException">The scratch can't grow. It can still plan again.</exception>
    internal static SpritePlan Plan(
        ReadOnlySpan<Sprite2D> sprites,
        scoped in Rect2D visibleBounds,
        double pixelsPerUnit,
        ReadOnlySpan<LayerSortMode> layerModes,
        SpritePlanScratch scratch,
        ulong layers = 0)
    {
        ReadOnlySpan<uint> visible = Cull(sprites, visibleBounds, pixelsPerUnit, scratch, layers);
        ReadOnlySpan<uint> order = Sort(sprites, visible, layerModes, scratch);
        CutBatches(sprites, order, scratch);
        return new SpritePlan(sprites, order, scratch.Batches, pixelsPerUnit);
    }

    /// <summary>
    /// Finds the entries a view keeps: those on a layer it draws whose quad, flipped and transformed, has axis-aligned
    /// bounds that overlap the view's (<see cref="Rect2D.Intersects"/>: touching an edge isn't enough).
    /// </summary>
    /// <param name="sprites">The packet's entries.</param>
    /// <param name="visibleBounds">
    /// The view's <see cref="CameraView2D.VisibleBounds"/>. A view that shows nothing, with empty bounds, keeps nothing.
    /// </param>
    /// <param name="pixelsPerUnit">
    /// In <see cref="CameraScaling.PixelPerfect"/>, the virtual pixels per world unit: <see cref="Camera2D.PixelsPerUnit"/>
    /// times <see cref="Camera2D.Zoom"/>, multiplied as <see cref="double"/>, finite and above 0. The view's bounds then
    /// count as one virtual pixel larger on each side, because snapping can move a sprite half a pixel into the view: an
    /// entry kept only for that draws its edge or nothing. 0 in the other modes, which test the bounds as they are.
    /// </param>
    /// <param name="scratch">The working memory, grown to fit every entry of the packet before anything is written.</param>
    /// <param name="layers">
    /// The view's <see cref="RenderView2D.Layers"/>: bit n keeps the entries of layer n, and 0, the default, those of every
    /// layer.
    /// </param>
    /// <returns>
    /// The packet indices of the kept entries, ascending: the start of the scratch's
    /// <see cref="SpritePlanScratch.Indices"/>, as <see cref="Sort"/> takes them.
    /// </returns>
    /// <remarks>
    /// A NaN or an infinity in an entry's transform or quad culls it, and so does a transform so large that the bounds
    /// overflow, so no such value reaches a sort key or a drawn position. Allocates no managed memory, growth included,
    /// except the exception when it throws.
    /// </remarks>
    /// <exception cref="ObjectDisposedException"><paramref name="scratch"/> is disposed.</exception>
    /// <exception cref="OutOfMemoryException">The scratch can't grow; it is unchanged.</exception>
    internal static ReadOnlySpan<uint> Cull(
        ReadOnlySpan<Sprite2D> sprites, scoped in Rect2D visibleBounds, double pixelsPerUnit, SpritePlanScratch scratch, ulong layers = 0)
    {
        Debug.Assert(pixelsPerUnit >= 0 && double.IsFinite(pixelsPerUnit), "The camera's validated scale, or 0.");
        scratch.EnsureCapacity(sprites.Length);
        Rect2D view = CullingBounds(visibleBounds, pixelsPerUnit);
        ulong drawn = layers == 0 ? ulong.MaxValue : layers;
        Span<uint> kept = scratch.Indices;
        int count = 0;
        for (int i = 0; i < sprites.Length; i++)
        {
            ref readonly Sprite2D sprite = ref sprites[i];
            if (((drawn >> sprite.Layer.Value) & 1) == 0)
            {
                continue;
            }

            var bounds = Rect2D.Transform(FlippedQuad(sprite), sprite.Transform);

            // Intersects is false for NaN, but not when only the far edge overflowed to infinity.
            if (bounds.Intersects(view) && float.IsFinite(bounds.Width) && float.IsFinite(bounds.Height))
            {
                kept[count] = (uint)i;
                count++;
            }
        }

        return kept[..count];
    }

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

    /// <summary>Mirrors an entry's quad about its pivot by the entry's flips: section 4's <c>Q * F</c>.</summary>
    /// <param name="sprite">The entry.</param>
    /// <returns>
    /// The quad. A mirrored side has a negative size and starts at the edge the quad's left or top went to, so the rectangle
    /// still starts at the corner the texture's top-left is drawn at.
    /// </returns>
    internal static Rect2D FlippedQuad(in Sprite2D sprite)
    {
        Rect2D quad = sprite.Quad;
        if ((sprite.Flags & SpriteFlags.FlipX) != 0)
        {
            quad = quad with { X = -quad.X, Width = -quad.Width };
        }

        if ((sprite.Flags & SpriteFlags.FlipY) != 0)
        {
            quad = quad with { Y = -quad.Y, Height = -quad.Height };
        }

        return quad;
    }

    // Snapping moves a sprite by at most half a virtual pixel; the other half covers float rounding. Empty bounds stay
    // empty: growing them would show sprites in a view that shows nothing.
    private static Rect2D CullingBounds(in Rect2D visibleBounds, double pixelsPerUnit)
    {
        if (pixelsPerUnit == 0 || visibleBounds.IsEmpty)
        {
            return visibleBounds;
        }

        double pixel = 1.0 / pixelsPerUnit;
        return new Rect2D(
            (float)(visibleBounds.X - pixel),
            (float)(visibleBounds.Y - pixel),
            (float)(visibleBounds.Width + (2.0 * pixel)),
            (float)(visibleBounds.Height + (2.0 * pixel)));
    }

    private static void CutBatches(ReadOnlySpan<Sprite2D> sprites, ReadOnlySpan<uint> order, SpritePlanScratch scratch)
    {
        scratch.ClearBatches();
        int first = 0;
        while (first < order.Length)
        {
            ref readonly Sprite2D start = ref sprites[(int)order[first]];
            int end = first + 1;
            while (end < order.Length && SharesBatch(start, sprites[(int)order[end]]))
            {
                end++;
            }

            scratch.AddBatch(new SpriteBatch(first, end - first, start.Texture, start.Material, BatchKind.Sprites));
            first = end;
        }
    }

    // What breaks a batch between two entries (section 4): another texture view or another material. The section also names
    // a retained draw and a render hook, which no packet can hold yet: their breaks belong here, with a BatchKind.
    private static bool SharesBatch(in Sprite2D a, in Sprite2D b) => a.Texture == b.Texture && a.Material == b.Material;
}
