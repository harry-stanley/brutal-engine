using System;
using System.Diagnostics;
using System.Numerics;

namespace BrutalEngine.Rendering2D.Internal.Planning;

/// <summary>
/// The 2D renderer's planner: pure CPU work over unmanaged scratch, with no device call (docs/design/rendering2d.md,
/// sections 3, 4 and 8). It culls a packet's entries against a view, puts those the view keeps in draw order and cuts them
/// into batches.
/// </summary>
/// <remarks>
/// A packet's sprites and its retained draws are planned as one list, in the order they were added. While it is sorted, an
/// entry is one number: a sprite's index in the packet, or a retained draw's with <see cref="RetainedBit"/> set. A packet
/// holds at most 16,777,216 entries, so no sprite's index reaches that bit.
/// </remarks>
internal static class SpritePlanner
{
    /// <summary>What marks the number of an entry as a retained draw's index.</summary>
    internal const uint RetainedBit = 0x8000_0000;

    /// <summary>
    /// Plans one view of a packet: <see cref="Cull"/>, then <see cref="Sort"/>, then the batches. A batch is a run of
    /// sprites with the same texture view and the same material, compared as handles and never as slots, so textures that
    /// share the last slot still get batches of their own. A change of layer or order alone doesn't end a batch. A retained
    /// draw is a batch of its own, whatever stands beside it.
    /// </summary>
    /// <param name="sprites">The packet's sprites.</param>
    /// <param name="visibleBounds">The view's <see cref="CameraView2D.VisibleBounds"/>.</param>
    /// <param name="pixelsPerUnit">The virtual pixels per world unit, or 0 for no snapping: see <see cref="Cull"/>.</param>
    /// <param name="layerModes">Each layer's sort mode, by <see cref="RenderLayer.Value"/>: 64 modes.</param>
    /// <param name="scratch">
    /// The working memory, grown to fit. The caller calls <see cref="SpritePlanScratch.BeginFrame"/> once per frame, before
    /// the first view.
    /// </param>
    /// <param name="layers">The render layers to draw, as <see cref="Cull"/> takes them.</param>
    /// <param name="retained">The packet's retained draws, as <see cref="Cull"/> takes them.</param>
    /// <returns>
    /// The plan. It lives in the scratch, so the next plan on the same scratch replaces it, also when that one throws.
    /// </returns>
    /// <remarks>Allocates no managed memory, growth included, except the exception when it throws.</remarks>
    /// <exception cref="ObjectDisposedException">
    /// <paramref name="scratch"/> is disposed, or the batch of a retained draw on a drawn layer is.
    /// </exception>
    /// <exception cref="ArgumentException"><paramref name="layerModes"/> doesn't hold 64 modes.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A kept entry's layer has an undefined mode.</exception>
    /// <exception cref="OutOfMemoryException">The scratch can't grow. It can still plan again.</exception>
    internal static SpritePlan Plan(
        ReadOnlySpan<Sprite2D> sprites,
        scoped in Rect2D visibleBounds,
        double pixelsPerUnit,
        ReadOnlySpan<LayerSortMode> layerModes,
        SpritePlanScratch scratch,
        ulong layers = 0,
        ReadOnlySpan<RetainedEntry> retained = default)
    {
        ReadOnlySpan<uint> visible = Cull(sprites, visibleBounds, pixelsPerUnit, scratch, layers, retained);
        Span<uint> entries = Sort(sprites, visible, layerModes, scratch, retained);
        ReadOnlySpan<uint> order = CutBatches(sprites, entries, scratch, retained);
        return new SpritePlan(sprites, order, scratch.Batches, pixelsPerUnit);
    }

    /// <summary>
    /// Finds the entries a view keeps: those on a layer it draws whose quad, flipped and transformed, has axis-aligned
    /// bounds that overlap the view's (<see cref="Rect2D.Intersects"/>: touching an edge isn't enough). For a retained draw the
    /// quad is its batch's <see cref="RetainedBatch2D.LocalBounds"/>, so one without instances is never kept.
    /// </summary>
    /// <param name="sprites">The packet's sprites.</param>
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
    /// <param name="retained">
    /// The packet's retained draws in the order they were added, each with the number of sprites before it.
    /// </param>
    /// <returns>
    /// The numbers of the kept entries, in the order they were added: the start of the scratch's
    /// <see cref="SpritePlanScratch.Indices"/>, as <see cref="Sort"/> takes them.
    /// </returns>
    /// <remarks>
    /// A NaN or an infinity in an entry's transform or quad culls it, and so does a transform so large that the bounds
    /// overflow, so no such value reaches a sort key or a drawn position. Allocates no managed memory, growth included,
    /// except the exception when it throws.
    /// </remarks>
    /// <exception cref="ObjectDisposedException">
    /// <paramref name="scratch"/> is disposed, or the batch of a retained draw on a drawn layer is.
    /// </exception>
    /// <exception cref="OutOfMemoryException">The scratch can't grow; it is unchanged.</exception>
    internal static ReadOnlySpan<uint> Cull(
        ReadOnlySpan<Sprite2D> sprites,
        scoped in Rect2D visibleBounds,
        double pixelsPerUnit,
        SpritePlanScratch scratch,
        ulong layers = 0,
        ReadOnlySpan<RetainedEntry> retained = default)
    {
        Debug.Assert(pixelsPerUnit >= 0 && double.IsFinite(pixelsPerUnit), "The camera's validated scale, or 0.");
        scratch.EnsureCapacity(sprites.Length + retained.Length);
        Rect2D view = CullingBounds(visibleBounds, pixelsPerUnit);
        ulong drawn = layers == 0 ? ulong.MaxValue : layers;
        Span<uint> kept = scratch.Indices;
        int count = 0;
        int next = 0;
        for (int i = 0; i <= retained.Length; i++)
        {
            // The sprites added before this retained draw, or after the last one.
            int end = i < retained.Length ? retained[i].SpritesBefore : sprites.Length;
            for (; next < end; next++)
            {
                ref readonly Sprite2D sprite = ref sprites[next];
                if (IsDrawn(sprite.Layer) && Shows(FlippedQuad(sprite), sprite.Transform, view))
                {
                    kept[count] = (uint)next;
                    count++;
                }
            }

            // The layer first: the bounds of a batch may have to be worked out.
            if (i < retained.Length && IsDrawn(retained[i].Draw.Layer) && Shows(retained[i].Batch.LocalBounds, retained[i].Draw.Transform, view))
            {
                kept[count] = (uint)i | RetainedBit;
                count++;
            }
        }

        return kept[..count];

        bool IsDrawn(RenderLayer layer) => ((drawn >> layer.Value) & 1) != 0;
    }

    /// <summary>
    /// Builds the sort key of every entry a view keeps and sorts the entries by it. Entries with equal keys keep their
    /// order in <paramref name="visible"/>, so the same input always gives the same order.
    /// </summary>
    /// <param name="sprites">The packet's sprites.</param>
    /// <param name="visible">
    /// The numbers of the entries the view keeps, in the order they were added, with NaN entries already culled. May be the
    /// start of the scratch's <see cref="SpritePlanScratch.Indices"/>.
    /// </param>
    /// <param name="layerModes">Each layer's sort mode, by <see cref="RenderLayer.Value"/>: 64 modes.</param>
    /// <param name="scratch">
    /// The working memory, grown to fit. Every visible entry's texture and material get their slots here, whatever its
    /// layer's mode, and later views of the frame see the same slots: the caller calls
    /// <see cref="SpritePlanScratch.BeginFrame"/> once per frame, before the first view.
    /// </param>
    /// <param name="retained">The packet's retained draws.</param>
    /// <returns>The entries' numbers in draw order, in the scratch: valid until its next use.</returns>
    /// <remarks>Allocates no managed memory, growth included, except the exception when it throws.</remarks>
    /// <exception cref="ObjectDisposedException"><paramref name="scratch"/> is disposed.</exception>
    /// <exception cref="ArgumentException"><paramref name="layerModes"/> doesn't hold 64 modes.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A visible entry's layer has an undefined mode.</exception>
    /// <exception cref="IndexOutOfRangeException">
    /// An index in <paramref name="visible"/> is outside <paramref name="sprites"/> or <paramref name="retained"/>.
    /// </exception>
    /// <exception cref="OutOfMemoryException">The scratch can't grow.</exception>
    internal static Span<uint> Sort(
        ReadOnlySpan<Sprite2D> sprites,
        ReadOnlySpan<uint> visible,
        ReadOnlySpan<LayerSortMode> layerModes,
        SpritePlanScratch scratch,
        ReadOnlySpan<RetainedEntry> retained = default)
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
            uint entry = visible[i];
            if (IsRetained(entry))
            {
                RetainedDraw2D draw = retained[RetainedIndex(entry)].Draw;
                keys[i] = SortKeys.Build(
                    draw,
                    layerModes[draw.Layer.Value],
                    scratch.AssignTextureSlot(draw.Texture),
                    scratch.AssignMaterialSlot(draw.Material));
            }
            else
            {
                ref readonly Sprite2D sprite = ref sprites[(int)entry];
                keys[i] = SortKeys.Build(
                    sprite,
                    layerModes[sprite.Layer.Value],
                    scratch.AssignTextureSlot(sprite.Texture),
                    scratch.AssignMaterialSlot(sprite.Material));
            }

            indices[i] = entry;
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

    // Adds the batches of the sorted entries to the scratch. Moves the sprites among them together at the start, over the
    // retained draws, and returns them: a batch's first instance counts sprites only.
    private static ReadOnlySpan<uint> CutBatches(
        ReadOnlySpan<Sprite2D> sprites, Span<uint> entries, SpritePlanScratch scratch, ReadOnlySpan<RetainedEntry> retained)
    {
        scratch.ClearBatches();
        int count = 0;
        int next = 0;
        while (next < entries.Length)
        {
            if (IsRetained(entries[next]))
            {
                int index = RetainedIndex(entries[next]);
                RetainedDraw2D draw = retained[index].Draw;
                scratch.AddBatch(new SpriteBatch(index, 0, draw.Texture, draw.Material, BatchKind.Retained));
                next++;
                continue;
            }

            ref readonly Sprite2D start = ref sprites[(int)entries[next]];
            int first = count;
            do
            {
                // Never past next, so no entry is overwritten before it's read.
                entries[count] = entries[next];
                count++;
                next++;
            }
            while (next < entries.Length && !IsRetained(entries[next]) && SharesBatch(start, sprites[(int)entries[next]]));

            scratch.AddBatch(new SpriteBatch(first, count - first, start.Texture, start.Material, BatchKind.Sprites));
        }

        return entries[..count];
    }

    // What breaks a batch between two sprites (section 4): another texture view or another material. The section also names a
    // render hook, which no view can have yet: its break belongs beside a retained draw's, with a BatchKind.
    private static bool SharesBatch(in Sprite2D a, in Sprite2D b) => a.Texture == b.Texture && a.Material == b.Material;

    private static bool IsRetained(uint entry) => (entry & RetainedBit) != 0;

    private static int RetainedIndex(uint entry) => (int)(entry & ~RetainedBit);

    // Whether a rectangle, transformed into the world, overlaps the view.
    private static bool Shows(in Rect2D local, in Matrix3x2 transform, in Rect2D view)
    {
        var bounds = Rect2D.Transform(local, transform);

        // Intersects is false for NaN, but not when only the far edge overflowed to infinity.
        return bounds.Intersects(view) && float.IsFinite(bounds.Width) && float.IsFinite(bounds.Height);
    }
}
