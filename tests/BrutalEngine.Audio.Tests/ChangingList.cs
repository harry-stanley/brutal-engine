using System.Collections;
using System.Collections.Generic;

namespace BrutalEngine.Audio.Tests;

/// <summary>
/// A list that holds other items once it has been read: a check that reads the caller's list, not a copy of it, then sees
/// other items than the code after it.
/// </summary>
internal sealed class ChangingList<T>(T[] first, T[] later) : IReadOnlyList<T>
{
    private T[] _items = first;

    public int Count => _items.Length;

    public T this[int index]
    {
        get
        {
            T item = _items[index];
            _items = later;
            return item;
        }
    }

    public IEnumerator<T> GetEnumerator()
    {
        T[] items = _items;
        _items = later;
        foreach (T item in items)
        {
            yield return item;
        }
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
