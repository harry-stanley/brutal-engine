using System;
using System.Collections.Generic;
using BrutalEngine.Audio.Effects;
using BrutalEngine.Core;

namespace BrutalEngine.Audio.Internal;

/// <summary>
/// The engine's buses by name and by handle, and what the owner last asked for in the slots of their effects
/// (docs/design/audio.md section 1). A bus's slot is its index in the checked setup, by which the mixer knows it. Its handle
/// says nothing about that: a bus that a later setup has too keeps its handle, at whatever slot it is then.
/// </summary>
/// <remarks>
/// There is one table per setup, and the tables of an engine share the handles. Owner thread only. Only the constructor
/// allocates, and <see cref="Setup"/> when it is first read after a change.
/// </remarks>
internal sealed class BusTable
{
    private readonly HandleAllocator _handles;
    private readonly Dictionary<string, AudioBus> _buses = new(StringComparer.Ordinal);

    // The slot of the bus that has a handle, by the handle's index.
    private readonly int[] _slots = new int[AudioMixerSetup.MaxBuses];
    private AudioBus _forClips;
    private AudioBus _forStreams;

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

    /// <summary>Makes a table, which has no handles for new buses until <see cref="HandOut"/>.</summary>
    /// <param name="given">A checked setup.</param>
    /// <param name="buses">Its buses, then the built-in ones it leaves out.</param>
    /// <param name="before">The table it is to replace, which stays as it is; none for the engine's first.</param>
    internal BusTable(AudioMixerSetup given, ReadOnlySpan<ResolvedBus> buses, BusTable? before)
    {
        _given = given;
        _listed = given.Buses.Count;
        _setup = given;
        _setups = new AudioBusSetup[buses.Length];

        _handles = before?._handles ?? new HandleAllocator(AudioMixerSetup.MaxBuses, AudioMixerSetup.MaxBuses);
        _effects = new AudioEffectSettings[buses.Length * AudioMixerSetup.MaxEffects];
        Kept = new AudioEffectSettings[_effects.Length];
        CameFrom = new int[buses.Length];
        for (int slot = 0; slot < buses.Length; slot++)
        {
            AudioBusSetup bus = buses[slot].Bus;
            AudioBus handle = default;
            bool isKept = before is not null && before.TryGet(bus.Name, out handle);
            CameFrom[slot] = isKept ? before!.SlotOf(handle) : -1;
            _buses.Add(bus.Name, handle);
            _setups[slot] = slot < _listed ? given.Buses[slot] : bus;
            for (int i = 0; i < bus.Effects.Count; i++)
            {
                AudioEffectSettings settings = bus.Effects[i];
                _effects[IndexOf(slot, i)] = settings;
                if (isKept && settings.Kind != AudioEffectKind.Custom && settings.Kind == before!.KindOf(CameFrom[slot], i))
                {
                    Kept[IndexOf(slot, i)] = settings;
                }
            }
        }
    }

    /// <summary>Gets the slot each bus has in the table before, or -1 for a new bus.</summary>
    internal int[] CameFrom { get; }

    /// <summary>
    /// Gets the settings of each effect that goes on from the setup before, because its bus had one of that kind in the same
    /// slot, whether or not the mixer has got to it; <see cref="AudioEffectKind.None"/> in every other slot. A custom effect is
    /// always made again: the code behind its name may be another.
    /// </summary>
    internal AudioEffectSettings[] Kept { get; }

    /// <summary>Gets the bus that feeds the output.</summary>
    internal AudioBus Master { get; private set; }

    /// <summary>
    /// Frees the handles of the buses that are gone and gives the new ones theirs. From here on this table is the one in use.
    /// Doesn't throw: there are as many handles as a setup can have buses.
    /// </summary>
    /// <param name="before">The table this one was made with.</param>
    internal void HandOut(BusTable? before)
    {
        for (int slot = 0; slot < before?._setups.Length; slot++)
        {
            string name = before._setups[slot].Name;
            if (!_buses.ContainsKey(name))
            {
                _handles.Free(before._buses[name].Value);
            }
        }

        for (int slot = 0; slot < _setups.Length; slot++)
        {
            string name = _setups[slot].Name;
            if (CameFrom[slot] < 0)
            {
                _buses[name] = new AudioBus(_handles.Allocate());
            }

            _slots[_buses[name].Value.Index] = slot;
        }

        Master = _buses["master"];
        _forClips = _buses["sfx"];
        _forStreams = _buses["music"];
    }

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

    /// <summary>Gets the slot of the bus a stream's voice feeds.</summary>
    /// <param name="bus">The bus the play options name; none for <c>music</c>.</param>
    /// <exception cref="StaleHandleException">The handle names no bus of the table.</exception>
    internal int SlotForStream(AudioBus bus) => SlotOf(bus.IsNone ? _forStreams : bus);

    /// <summary>Gets the slot of a bus.</summary>
    /// <param name="bus">The bus.</param>
    /// <exception cref="StaleHandleException">The handle names no bus of the table; <c>default</c> never does.</exception>
    internal int SlotOf(AudioBus bus) => _handles.IsValid(bus.Value) ? _slots[bus.Value.Index] : throw new StaleHandleException(bus.Value);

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
