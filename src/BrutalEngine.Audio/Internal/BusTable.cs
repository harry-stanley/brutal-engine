using System;
using System.Collections.Generic;
using BrutalEngine.Audio.Effects;
using BrutalEngine.Core;

namespace BrutalEngine.Audio.Internal;

/// <summary>
/// The engine's buses by name and by handle, and what the owner last asked for in the slots of their effects
/// (docs/design/audio.md section 1). A bus's slot is its index in the checked setup, by which the mixer knows it.
/// </summary>
/// <remarks>Owner thread only. Only the constructor allocates.</remarks>
internal sealed class BusTable
{
    private readonly HandleAllocator _handles;
    private readonly Dictionary<string, AudioBus> _buses = new(StringComparer.Ordinal);
    private readonly AudioBus _forClips;

    // MaxEffects slots for each bus, one bus after the other.
    private readonly AudioEffectSettings[] _effects;

    /// <summary>Gives every bus of a setup a handle.</summary>
    /// <param name="buses">The buses of a checked setup, the built-in ones among them.</param>
    internal BusTable(ReadOnlySpan<ResolvedBus> buses)
    {
        // A new allocator hands out its slots in order.
        _handles = new HandleAllocator(buses.Length, buses.Length);
        _effects = new AudioEffectSettings[buses.Length * AudioMixerSetup.MaxEffects];
        foreach (ResolvedBus bus in buses)
        {
            Handle handle = _handles.Allocate();
            _buses.Add(bus.Bus.Name, new AudioBus(handle));
            for (int i = 0; i < bus.Bus.Effects.Count; i++)
            {
                EffectOf((int)handle.Index, i) = bus.Bus.Effects[i];
            }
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
    internal int SlotForClip(AudioBus bus) => SlotOf(bus.IsNone ? _forClips : bus);

    /// <summary>Gets the slot of a bus.</summary>
    /// <param name="bus">The bus.</param>
    /// <exception cref="StaleHandleException">The handle names no bus of the table; <c>default</c> never does.</exception>
    internal int SlotOf(AudioBus bus) => _handles.IsValid(bus.Value) ? (int)bus.Value.Index : throw new StaleHandleException(bus.Value);

    /// <summary>
    /// Gets the settings the owner last asked for in a slot of a bus, whether or not the mixer has got to them. The caller
    /// replaces them once the change is queued.
    /// </summary>
    /// <param name="bus">The bus's slot.</param>
    /// <param name="slot">The slot of the effect, from 0 to 3.</param>
    internal ref AudioEffectSettings EffectOf(int bus, int slot) => ref _effects[(bus * AudioMixerSetup.MaxEffects) + slot];
}
