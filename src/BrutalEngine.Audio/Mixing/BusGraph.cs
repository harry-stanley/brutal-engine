using System;
using System.Collections.Generic;
using BrutalEngine.Audio.Effects;
using BrutalEngine.Audio.Internal;
using BrutalEngine.Core.Memory;

namespace BrutalEngine.Audio.Mixing;

/// <summary>
/// The buses the voices play on: a stereo block for each, which goes into the bus it feeds and so up to <c>master</c> and
/// the output (docs/design/audio.md section 3, "Bus graph and evaluation order").
/// </summary>
/// <remarks>
/// <para>
/// In every block the voices are added to their buses first (<see cref="Open"/>), then the buses to each other
/// (<see cref="MixInto"/>). A bus without effects that nothing was added to is left out of that block.
/// </para>
/// <para>
/// The effects of a bus run in the order of its slots, on all that was added to it and before its volume, balance, mute and
/// solo. They run in every block, on silence too, and on a bus that isn't heard, so that a tail goes on.
/// </para>
/// <para>
/// While any bus is soloed, a bus is audible only if it is soloed itself, or is on the way from a soloed one to
/// <c>master</c>, or has a soloed one on its own way there. A muted bus is silent whatever is soloed.
/// </para>
/// <para>
/// Threading: the owner thread makes the graph with the effects of its setup, and disposes it with the effects that are in the
/// slots by then, once the mixer can't use them any more. Everything else runs on the audio thread, which puts other effects
/// into the slots and never disposes one: the owner thread does that with those it takes out (<see cref="EffectTable"/>).
/// </para>
/// <para>
/// Memory: one 64-byte aligned block from the allocator: a block of samples and a <see cref="MixBus"/> per bus, and the
/// order; and what the effects hold. Only the constructor allocates.
/// </para>
/// </remarks>
internal sealed unsafe class BusGraph : IDisposable
{
    private const nuint BlockAlignment = 64;

    private readonly INativeAllocator _allocator;
    private readonly int _count;

    // MaxEffects places for each bus, one bus after the other; null for a slot in which nothing runs.
    private readonly BusEffect?[] _effects;
    private float* _memory;

    /// <summary>Makes the graph of a checked setup.</summary>
    /// <param name="buses">The buses, at most 64. A bus's index is its slot.</param>
    /// <param name="allocator">Where the memory comes from; it must outlive the graph.</param>
    /// <param name="effects">
    /// Makes the effect for the settings of a slot, which the graph then configures and owns, or returns
    /// <see langword="null"/> for a kind that doesn't run; <see langword="null"/> itself when no kind does. Whatever it throws,
    /// the graph frees all it has made so far.
    /// </param>
    /// <exception cref="OutOfMemoryException">The allocator failed.</exception>
    internal BusGraph(ReadOnlySpan<ResolvedBus> buses, INativeAllocator allocator, Func<AudioEffectSettings, BusEffect?>? effects = null)
    {
        _allocator = allocator;
        _count = buses.Length;
        _effects = new BusEffect?[_count * AudioMixerSetup.MaxEffects];

        // Sound: the size is one block of samples, one record and one place in the order per bus, and Allocate never returns
        // null. Every record and place is written below, and a block of samples is cleared before it's read.
        int bytesPerBus = (Mixer.BlockSamples * sizeof(float)) + sizeof(MixBus) + sizeof(int);
        _memory = (float*)allocator.Allocate((nuint)(_count * bytesPerBus), BlockAlignment);

        // How many buses that feed this one still have to come before it; -1 once it has its own place.
        Span<int> waitsFor = stackalloc int[_count];
        waitsFor.Clear();
        for (int i = 0; i < _count; i++)
        {
            int parent = buses[i].ParentIndex;
            AudioBusSetup bus = buses[i].Bus;
            (float left, float right) = Mixer.Balance(bus.Pan);
            Buses[i] = new MixBus { Parent = parent, Left = bus.Volume * left, Right = bus.Volume * right, IsSilent = bus.Mute };
            if (parent >= 0)
            {
                waitsFor[parent]++;
            }
        }

        Solo(buses);

        // Without a cycle, one that waits for none is always left. All lead to master, so it comes last.
        foreach (ref int place in Order)
        {
            place = waitsFor.IndexOf(0);
            waitsFor[place] = -1;
            int parent = Buses[place].Parent;
            if (parent >= 0)
            {
                waitsFor[parent]--;
            }
        }

        try
        {
            if (effects is not null)
            {
                AddEffects(buses, effects);
            }
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    /// <summary>
    /// Gets the slots in the order the buses are added to each other: a bus comes behind all that feed it, and of those that
    /// could come next, the first of the setup does. So <c>master</c> is the last.
    /// </summary>
    internal Span<int> Order => new((int*)((MixBus*)(_memory + (_count * Mixer.BlockSamples)) + _count), _count);

    // Sound, both and Order: _memory is live until Dispose, after which no member is used, and holds _count blocks of
    // samples, then _count records, then _count places. All three types are made of 4-byte fields at most.
    private Span<MixBus> Buses => new(_memory + (_count * Mixer.BlockSamples), _count);

    private Span<float> Samples => new(_memory, _count * Mixer.BlockSamples);

    /// <summary>Gets a bus's samples in the block at hand, to add to. They are 0 before the first addition.</summary>
    /// <param name="slot">The bus's slot.</param>
    /// <returns><see cref="Mixer.BlockFrames"/> stereo frames.</returns>
    internal Span<float> Open(int slot)
    {
        ref MixBus bus = ref Buses[slot];
        Span<float> samples = SamplesOf(slot);
        if (!bus.HasSound)
        {
            bus.HasSound = true;
            samples.Clear();
        }

        return samples;
    }

    /// <summary>Gives the effect in a slot other settings of its kind, between two blocks.</summary>
    /// <param name="bus">The bus's slot.</param>
    /// <param name="slot">The effect's slot, from 0 to 3.</param>
    /// <param name="settings">Checked settings of the effect's kind.</param>
    internal void Configure(int bus, int slot, in AudioEffectSettings settings) => EffectsOf(bus)[slot]?.Configure(in settings);

    /// <summary>Exchanges what is in a slot, between two blocks. The bus's other effects keep what they remember.</summary>
    /// <param name="bus">The bus's slot.</param>
    /// <param name="slot">The effect's slot, from 0 to 3.</param>
    /// <param name="effect">
    /// The configured effect to put in, or <see langword="null"/> for none; afterwards what was in the slot.
    /// </param>
    internal void Replace(int bus, int slot, ref BusEffect? effect)
    {
        Span<BusEffect?> effects = EffectsOf(bus);
        (effects[slot], effect) = (effect, effects[slot]);
        bool any = false;
        foreach (BusEffect? each in effects)
        {
            any |= each is not null;
        }

        Buses[bus].HasEffects = any;
    }

    /// <summary>Ends the block: adds every bus to the one it feeds, and <c>master</c> to the output, at its volume and balance.</summary>
    /// <param name="output"><see cref="Mixer.BlockFrames"/> stereo frames.</param>
    internal void MixInto(Span<float> output)
    {
        foreach (int slot in Order)
        {
            ref MixBus bus = ref Buses[slot];
            if (bus.HasEffects)
            {
                Span<float> block = Open(slot);
                foreach (BusEffect? effect in EffectsOf(slot))
                {
                    effect?.Process(block);
                }
            }

            if (!bus.HasSound)
            {
                continue;
            }

            bus.HasSound = false;
            if (bus.IsSilent)
            {
                continue;
            }

            ReadOnlySpan<float> samples = SamplesOf(slot);
            Span<float> fed = bus.Parent < 0 ? output : Open(bus.Parent);
            (float left, float right) = (bus.Left, bus.Right);
            for (int i = 0; i < samples.Length; i += 2)
            {
                fed[i] += samples[i] * left;
                fed[i + 1] += samples[i + 1] * right;
            }
        }
    }

    /// <summary>Disposes the effects in the slots and frees the graph's memory. The mixer must not use it any more.</summary>
    public void Dispose()
    {
        foreach (ref BusEffect? effect in _effects.AsSpan())
        {
            effect?.Dispose();
            effect = null;
        }

        // Sound: the memory came from this allocator; Free ignores the null left by an earlier Dispose.
        _allocator.Free(_memory);
        _memory = null;
    }

    private void AddEffects(ReadOnlySpan<ResolvedBus> buses, Func<AudioEffectSettings, BusEffect?> effects)
    {
        for (int slot = 0; slot < _count; slot++)
        {
            IReadOnlyList<AudioEffectSettings> settings = buses[slot].Bus.Effects;
            for (int i = 0; i < settings.Count; i++)
            {
                if (effects(settings[i]) is { } effect)
                {
                    // Kept first, so that Dispose finds it when its configuration fails.
                    EffectsOf(slot)[i] = effect;
                    effect.Configure(settings[i]);
                    Buses[slot].HasEffects = true;
                }
            }
        }
    }

    private void Solo(ReadOnlySpan<ResolvedBus> buses)
    {
        Span<bool> audible = stackalloc bool[_count];
        audible.Clear();
        bool any = false;
        for (int i = 0; i < _count; i++)
        {
            // The way from a bus to master: a soloed bus on it makes this one audible, and if this one is soloed, all of them.
            for (int at = i; at >= 0; at = buses[at].ParentIndex)
            {
                audible[i] |= buses[at].Bus.Solo;
                audible[at] |= buses[i].Bus.Solo;
            }

            any |= buses[i].Bus.Solo;
        }

        for (int i = 0; any && i < _count; i++)
        {
            Buses[i].IsSilent |= !audible[i];
        }
    }

    private Span<BusEffect?> EffectsOf(int slot) => _effects.AsSpan(slot * AudioMixerSetup.MaxEffects, AudioMixerSetup.MaxEffects);

    private Span<float> SamplesOf(int slot) => Samples.Slice(slot * Mixer.BlockSamples, Mixer.BlockSamples);
}
