using System;
using System.Collections.Generic;
using BrutalEngine.Audio.Effects;
using BrutalEngine.Core;

namespace BrutalEngine.Audio.Internal;

/// <summary>
/// The engine's buses by name and by handle, and what the owner last asked for in the slots of their effects
/// (docs/design/audio.md section 1). A bus's slot is its index in the checked setup, by which the mixer knows it.
/// </summary>
/// <remarks>Owner thread only. Only the constructor allocates, and <see cref="Setup"/> when it is first read after a change.</remarks>
internal sealed class BusTable
{
    private readonly HandleAllocator _handles;
    private readonly Dictionary<string, AudioBus> _buses = new(StringComparer.Ordinal);
    private readonly AudioBus _forClips;

    // The setup's buses as it lists them, then the built-in ones it leaves out; and MaxEffects slots for each, one bus after
    // the other.
    private readonly AudioBusSetup[] _setups;
    private readonly AudioEffectSettings[] _effects;

    // The setup, and how many buses it lists.
    private readonly AudioMixerSetup _given;
    private readonly int _listed;

    // A bit for each bus an effect of which has changed: a setup has at most 64.
    private ulong _changed;

    // Null from a change until it is read.
    private AudioMixerSetup? _setup;

    /// <summary>Gives every bus of a setup a handle.</summary>
    /// <param name="given">A checked setup.</param>
    /// <param name="buses">Its buses, then the built-in ones it leaves out.</param>
    internal BusTable(AudioMixerSetup given, ReadOnlySpan<ResolvedBus> buses)
    {
        _given = given;
        _listed = given.Buses.Count;
        _setup = given;
        _setups = new AudioBusSetup[buses.Length];

        // A new allocator hands out its slots in order.
        _handles = new HandleAllocator(buses.Length, buses.Length);
        _effects = new AudioEffectSettings[buses.Length * AudioMixerSetup.MaxEffects];
        foreach (ResolvedBus bus in buses)
        {
            Handle handle = _handles.Allocate();
            _buses.Add(bus.Bus.Name, new AudioBus(handle));
            int slot = (int)handle.Index;
            _setups[slot] = slot < _listed ? given.Buses[slot] : bus.Bus;
            for (int i = 0; i < bus.Bus.Effects.Count; i++)
            {
                _effects[IndexOf(slot, i)] = bus.Bus.Effects[i];
            }
        }

        Master = _buses["master"];
        _forClips = _buses["sfx"];
    }

    /// <summary>Gets the bus that feeds the output.</summary>
    internal AudioBus Master { get; }

    /// <summary>
    /// Gets the setup with every change of <see cref="SetEffect"/>: the given one until there is any. Then it is a new one, in
    /// which each changed bus has its new effects. A built-in bus the given one leaves out is added when it has changed, behind
    /// the others, in the order of the slots, so the setup doesn't depend on when it is read.
    /// </summary>
    internal AudioMixerSetup Setup => _setup ??= Apply();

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

    /// <summary>Gets the kind the owner last asked for in a slot of a bus, whether or not the mixer has got to it.</summary>
    /// <param name="bus">The bus's slot.</param>
    /// <param name="slot">The slot of the effect, from 0 to 3.</param>
    internal AudioEffectKind KindOf(int bus, int slot) => _effects[IndexOf(bus, slot)].Kind;

    /// <summary>Notes what the owner asks for in a slot of a bus, once the change is queued.</summary>
    /// <param name="bus">The bus's slot.</param>
    /// <param name="slot">The slot of the effect, from 0 to 3.</param>
    /// <param name="settings">Checked settings. Those that are there already change nothing.</param>
    internal void SetEffect(int bus, int slot, in AudioEffectSettings settings)
    {
        ref AudioEffectSettings held = ref _effects[IndexOf(bus, slot)];
        if (settings != held)
        {
            held = settings;
            _changed |= 1ul << bus;
            _setup = null;
        }
    }

    private static int IndexOf(int bus, int slot) => (bus * AudioMixerSetup.MaxEffects) + slot;

    private AudioMixerSetup Apply()
    {
        List<AudioBusSetup> buses = [];
        for (int bus = 0; bus < _setups.Length; bus++)
        {
            if ((_changed & (1ul << bus)) != 0)
            {
                // Empty slots before an effect stay, so that every effect keeps its slot; those behind the last one go.
                ReadOnlySpan<AudioEffectSettings> slots = _effects.AsSpan(IndexOf(bus, 0), AudioMixerSetup.MaxEffects);
                buses.Add(_setups[bus] with { Effects = [.. slots.TrimEnd(default(AudioEffectSettings))] });
            }
            else if (bus < _listed)
            {
                buses.Add(_setups[bus]);
            }
        }

        return _given with { Buses = [.. buses] };
    }
}
