using System;

namespace BrutalEngine.Rendering2D.Internal.Planning;

/// <summary>
/// The planner's stable sort of (key, packet index) pairs: a least-significant-digit radix sort with 16-bit digits, and an
/// insertion sort for up to <see cref="InsertionSortLimit"/> pairs (docs/design/rendering2d.md, section 3, "Sprites and
/// sort keys").
/// </summary>
/// <remarks>Works only in the given spans and the scratch. Allocates nothing except the exception when it throws.</remarks>
internal static class RadixSort
{
    /// <summary>
    /// The most pairs the insertion sort takes. Each radix pass clears and sums all 65,536 counters however few the pairs
    /// are, which adds up over many small views.
    /// </summary>
    internal const int InsertionSortLimit = 64;

    private const int DigitBits = 16;
    private const int KeyBits = 64;

    /// <summary>Sorts the pairs by ascending key; pairs with equal keys keep their order.</summary>
    /// <param name="keys">The keys, sorted in place. May be the start of the scratch's <see cref="SpritePlanScratch.Keys"/>.</param>
    /// <param name="indices">
    /// One index per key, moved with it. May be the start of the scratch's <see cref="SpritePlanScratch.Indices"/>.
    /// </param>
    /// <param name="scratch">Provides the second buffers and the counters; it must have room for every key.</param>
    /// <returns>
    /// The radix passes that ran, 0 to 4: a pass whose 16 bits are equal in every key changes nothing and is skipped. 0 for
    /// up to <see cref="InsertionSortLimit"/> pairs, which leave the scratch's counters as they are.
    /// </returns>
    /// <exception cref="ObjectDisposedException"><paramref name="scratch"/> is disposed.</exception>
    /// <exception cref="ArgumentException">
    /// The spans' lengths differ, or there are more keys than <see cref="SpritePlanScratch.Capacity"/>. Nothing moved.
    /// </exception>
    internal static int SortStable(Span<ulong> keys, Span<uint> indices, SpritePlanScratch scratch)
    {
        Span<uint> counters = scratch.Counters;
        if (indices.Length != keys.Length)
        {
            throw new ArgumentException("There must be one index per key.", nameof(indices));
        }

        if (keys.Length > scratch.Capacity)
        {
            throw new ArgumentException("The scratch has no room for every key.", nameof(scratch));
        }

        if (keys.Length <= InsertionSortLimit)
        {
            InsertionSort(keys, indices);
            return 0;
        }

        // The bits that aren't the same in every key.
        ulong differing = 0;
        for (int i = 1; i < keys.Length; i++)
        {
            differing |= keys[i] ^ keys[0];
        }

        Span<ulong> fromKeys = keys;
        Span<uint> fromIndices = indices;
        Span<ulong> toKeys = scratch.KeysCopy[..keys.Length];
        Span<uint> toIndices = scratch.IndicesCopy[..keys.Length];
        int passes = 0;
        for (int shift = 0; shift < KeyBits; shift += DigitBits)
        {
            if ((ushort)(differing >> shift) == 0)
            {
                continue;
            }

            Scatter(fromKeys, fromIndices, toKeys, toIndices, counters, shift);
            passes++;

            Span<ulong> sortedKeys = toKeys;
            Span<uint> sortedIndices = toIndices;
            toKeys = fromKeys;
            toIndices = fromIndices;
            fromKeys = sortedKeys;
            fromIndices = sortedIndices;
        }

        // After an odd number of passes the result is in the scratch's copies.
        if (passes % 2 != 0)
        {
            fromKeys.CopyTo(keys);
            fromIndices.CopyTo(indices);
        }

        return passes;
    }

    private static void InsertionSort(Span<ulong> keys, Span<uint> indices)
    {
        for (int i = 1; i < keys.Length; i++)
        {
            (ulong key, uint index) = (keys[i], indices[i]);

            // Only past larger keys, so pairs with equal keys keep their order.
            int at = i;
            for (; at > 0 && keys[at - 1] > key; at--)
            {
                (keys[at], indices[at]) = (keys[at - 1], indices[at - 1]);
            }

            (keys[at], indices[at]) = (key, index);
        }
    }

    // One pass: moves every pair to its place by the 16 bits at shift. Reading and writing front to back keeps pairs with
    // equal digits in order, which makes the whole sort both correct and stable.
    private static void Scatter(
        ReadOnlySpan<ulong> fromKeys,
        ReadOnlySpan<uint> fromIndices,
        Span<ulong> toKeys,
        Span<uint> toIndices,
        Span<uint> counters,
        int shift)
    {
        counters.Clear();
        foreach (ulong key in fromKeys)
        {
            counters[(ushort)(key >> shift)]++;
        }

        // Each counter becomes the place of its digit's next pair.
        uint start = 0;
        foreach (ref uint counter in counters)
        {
            uint count = counter;
            counter = start;
            start += count;
        }

        for (int i = 0; i < fromKeys.Length; i++)
        {
            int to = (int)counters[(ushort)(fromKeys[i] >> shift)]++;
            toKeys[to] = fromKeys[i];
            toIndices[to] = fromIndices[i];
        }
    }
}
