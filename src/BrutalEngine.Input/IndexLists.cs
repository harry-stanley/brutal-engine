using System;
using System.Collections.Generic;
using System.Linq;

namespace BrutalEngine.Input;

/// <summary>
/// Lists of indices, one after another in one array. Reading a list allocates nothing, and the garbage collector has two
/// arrays without references to look at, however many lists there are.
/// </summary>
internal readonly struct IndexLists
{
    // List i is _items from _starts[i] up to _starts[i + 1].
    private readonly int[] _starts;
    private readonly int[] _items;

    /// <summary>Creates the lists. Allocates.</summary>
    /// <param name="count">The number of lists.</param>
    /// <param name="pairs">Every item with its list, below <paramref name="count"/>. A list keeps the order they are in.</param>
    public IndexLists(int count, IReadOnlyCollection<(int List, int Item)> pairs)
    {
        _starts = new int[count + 1];
        foreach ((int list, _) in pairs)
        {
            _starts[list + 1]++;
        }

        for (int i = 0; i < count; i++)
        {
            _starts[i + 1] += _starts[i];
        }

        _items = [.. pairs.OrderBy(pair => pair.List).Select(pair => pair.Item)];
    }

    /// <summary>The items of a list, in the order they were given.</summary>
    /// <param name="list">The list's index.</param>
    public ReadOnlySpan<int> this[int list] => _items.AsSpan(_starts[list].._starts[list + 1]);
}
