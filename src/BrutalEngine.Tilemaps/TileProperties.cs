using System;

namespace BrutalEngine.Tilemaps;

/// <summary>
/// A view of one owner's custom properties (a map's, a tileset's, a tile's, a layer's, an object's or a level's),
/// sorted by name, with lookups by name (docs/design/tilemaps.md section 8).
/// </summary>
/// <remarks>
/// <para>
/// The properties are sorted by name in ordinal order (UTF-16 code units, as <see cref="string.CompareOrdinal(string, string)"/>
/// compares), whatever the current culture. Properties with one name, such as the elements of an LDtk array field,
/// are consecutive and keep their source order; <see cref="FindAll"/> gives the run, <see cref="TryFind"/> its first.
/// </para>
/// <para>
/// <c>default(TileProperties)</c> is empty: <see cref="Count"/> is 0 and every lookup finds nothing.
/// </para>
/// <para>
/// The tilemap loader makes views over the properties of a loaded asset. A plain value: immutable and safe to use from
/// any thread. No member allocates; only the indexer's exception for an index out of range does.
/// </para>
/// </remarks>
public readonly struct TileProperties
{
    private readonly TileProperty[]? _store;
    private readonly int _first;
    private readonly int _count;

    // For the loader and the tests: a view of store[first..first+count], which the caller has sorted by name
    // (ordinal; equal names in source order). The view doesn't copy the store, so the caller never changes it.
    internal TileProperties(TileProperty[] store, int first, int count)
    {
        ArgumentNullException.ThrowIfNull(store);

        // The uint casts send negative values above the limits too, so one comparison checks each range.
        if ((uint)first > (uint)store.Length)
        {
            throw new ArgumentOutOfRangeException(nameof(first), first, "The first property must be within the store.");
        }

        if ((uint)count > (uint)(store.Length - first))
        {
            throw new ArgumentOutOfRangeException(nameof(count), count, "The properties must end within the store.");
        }

        _store = store;
        _first = first;
        _count = count;
    }

    /// <summary>Gets the number of properties.</summary>
    /// <value>0 or more; 0 for <c>default(TileProperties)</c>.</value>
    public int Count => _count;

    /// <summary>Gets a property by its position in name order.</summary>
    /// <param name="index">The position, 0 to <see cref="Count"/> - 1.</param>
    /// <returns>The property.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="index"/> is outside 0 to <see cref="Count"/> - 1.</exception>
    public TileProperty this[int index]
    {
        get
        {
            if ((uint)index >= (uint)_count)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(index),
                    index,
                    "The index must be 0 or more and less than the number of properties.");
            }

            return _store![_first + index];
        }
    }

    /// <summary>Finds the first property with a name: a binary search comparing names ordinally.</summary>
    /// <param name="name">The name to find, compared ordinally (case-sensitive, whatever the current culture).</param>
    /// <param name="property">
    /// When this returns <see langword="true"/>, the first property with that name in source order; otherwise
    /// <c>default(TileProperty)</c>.
    /// </param>
    /// <returns><see langword="true"/> if a property has the name.</returns>
    public bool TryFind(ReadOnlySpan<char> name, out TileProperty property)
    {
        int index = Bound(name, upper: false);
        if (index < _count && Compare(index, name) == 0)
        {
            property = _store![_first + index];
            return true;
        }

        property = default;
        return false;
    }

    /// <summary>
    /// Finds every property with a name, such as the elements of an array field: two binary searches comparing names
    /// ordinally.
    /// </summary>
    /// <param name="name">The name to find, compared ordinally (case-sensitive, whatever the current culture).</param>
    /// <param name="first">
    /// When this returns more than 0, the index (for this view's indexer) of the first property with that name; the
    /// rest follow it in source order. Otherwise -1.
    /// </param>
    /// <returns>The number of properties with the name; 0 if none has it.</returns>
    public int FindAll(ReadOnlySpan<char> name, out int first)
    {
        int start = Bound(name, upper: false);
        int end = Bound(name, upper: true);
        first = end > start ? start : -1;
        return end - start;
    }

    // The view index of the first property whose name is ordinally greater than the one given (upper), or not less
    // than it (lower); Count if none is.
    private int Bound(ReadOnlySpan<char> name, bool upper)
    {
        int low = 0;
        int high = _count;
        while (low < high)
        {
            int middle = low + ((high - low) >> 1);
            int order = Compare(middle, name);
            if (order < 0 || (upper && order == 0))
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }

        return low;
    }

    // Compares the name of the property at a view index with a name, ordinally.
    private int Compare(int index, ReadOnlySpan<char> name) =>
        _store![_first + index].Name.AsSpan().CompareTo(name, StringComparison.Ordinal);
}
