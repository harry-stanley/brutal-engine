using System;
using System.Collections.Generic;
using BrutalEngine.Core;

namespace BrutalEngine.Audio.Internal;

/// <summary>
/// The engine's buses by name and by handle (docs/design/audio.md section 1). A bus's slot is its index in the checked
/// setup, by which the mixer knows it.
/// </summary>
/// <remarks>Owner thread only. Only the constructor allocates.</remarks>
internal sealed class BusTable
{
    private readonly HandleAllocator _handles;
    private readonly Dictionary<string, AudioBus> _buses = new(StringComparer.Ordinal);
    private readonly AudioBus _forClips;

    /// <summary>Gives every bus of a setup a handle.</summary>
    /// <param name="buses">The buses of a checked setup, the built-in ones among them.</param>
    internal BusTable(ReadOnlySpan<ResolvedBus> buses)
    {
        // A new allocator hands out its slots in order.
        _handles = new HandleAllocator(buses.Length, buses.Length);
        foreach (ResolvedBus bus in buses)
        {
            _buses.Add(bus.Bus.Name, new AudioBus(_handles.Allocate()));
        }

        Master = _buses["master"];
        _forClips = _buses["sfx"];
    }

    /// <summary>Gets the bus that feeds the output.</summary>
    internal AudioBus Master { get; }

    /// <summary>Finds a bus by its name, compared ordinally.</summary>
    /// <param name="name">The name.</param>
    /// <param name="bus">The bus; <see langword="default"/> when there is none.</param>
    /// <returns>Whether there is one.</returns>
    internal bool TryGet(string name, out AudioBus bus) => _buses.TryGetValue(name, out bus);

    /// <summary>Gets the slot of the bus a clip's voice feeds.</summary>
    /// <param name="bus">The bus the play options name; none for <c>sfx</c>.</param>
    /// <exception cref="StaleHandleException">The handle names no bus of the table.</exception>
    internal int SlotForClip(AudioBus bus)
    {
        Handle handle = bus.IsNone ? _forClips.Value : bus.Value;
        return _handles.IsValid(handle) ? (int)handle.Index : throw new StaleHandleException(handle);
    }
}
