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
/// A graph takes over from the one before it between two blocks (<see cref="TakeOver"/>). A bus that both have goes on: its
/// gains ramp to the new ones over a block, and an effect that has the same kind in the same slot moves to the new graph.
/// </para>
/// <para>
/// Threading: the owner thread makes the graph with the effects of its setup that don't come from the graph before, and
/// disposes it with the effects that are in the slots by then, once the mixer can't use them any more. Everything else runs on
/// the audio thread, which puts other effects into the slots and never disposes one: the owner thread does that with those it
/// takes out (<see cref="EffectTable"/>).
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

    // The slot each bus has in the graph before, or -1; and the settings of the effects that come from there, None elsewhere.
    private readonly int[] _cameFrom;
    private readonly AudioEffectSettings[] _kept;
    private float* _memory;

    /// <summary>Makes the graph of a checked setup.</summary>
    /// <param name="buses">The buses, at most 64. A bus's index is its slot.</param>
    /// <param name="table">The same buses, with what they take over from the graph before.</param>
    /// <param name="allocator">Where the memory comes from; it must outlive the graph.</param>
    /// <param name="effects">
    /// Makes the effect for a slot of a bus, which the graph then configures and owns, or returns <see langword="null"/> when
    /// nothing runs there. It isn't asked for an effect that comes from the graph before.
    /// Whatever it throws, the graph frees all it has made so far.
    /// </param>
    /// <exception cref="OutOfMemoryException">The allocator failed.</exception>
    internal BusGraph(ReadOnlySpan<ResolvedBus> buses, BusTable table, INativeAllocator allocator, Func<AudioBusSetup, int, BusEffect?> effects)
    {
        _allocator = allocator;
        _count = buses.Length;
        _effects = new BusEffect?[_count * AudioMixerSetup.MaxEffects];
        _cameFrom = table.CameFrom;
        _kept = table.Kept;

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
            Buses[i] = new MixBus { Parent = parent, Left = new(bus.Volume * left), Right = new(bus.Volume * right), IsSilent = bus.Mute };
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
            AddEffects(buses, effects);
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

    /// <summary>
    /// Takes over from the graph before, between two blocks: its gains, from which this graph's ramp, and the effects that go
    /// on, which are then only here. They get their new settings, and forget the past if their bus feeds another one now.
    /// </summary>
    /// <param name="before">The graph the mixer has used so far, with the buses this one's table was made from.</param>
    internal void TakeOver(BusGraph before)
    {
        for (int slot = 0; slot < _count; slot++)
        {
            int old = _cameFrom[slot];
            if (old < 0)
            {
                continue;
            }

            ref MixBus bus = ref Buses[slot];
            ref MixBus was = ref before.Buses[old];
            bus.Left = was.Left.To(bus.Left.Current, Mixer.BlockFrames);
            bus.Right = was.Right.To(bus.Right.Current, Mixer.BlockFrames);
            bool feedsAnother = bus.Parent >= 0 && _cameFrom[bus.Parent] != was.Parent;
            for (int i = 0; i < AudioMixerSetup.MaxEffects; i++)
            {
                ref readonly AudioEffectSettings settings = ref _kept[(slot * AudioMixerSetup.MaxEffects) + i];
                ref BusEffect? place = ref before.EffectsOf(old)[i];
                if (settings.Kind != AudioEffectKind.None && place is { } effect)
                {
                    // Moved, not copied: the graph before is disposed with what is left in it.
                    place = null;
                    EffectsOf(slot)[i] = effect;
                    bus.HasEffects = true;
                    if (feedsAnother)
                    {
                        effect.Reset();
                    }

                    effect.Configure(in settings);
                }
            }
        }
    }

    /// <summary>Finds the slot of a bus of the graph before, for the voices on it.</summary>
    /// <param name="old">The slot it has there.</param>
    /// <returns>Its slot here, or that of <c>master</c> when this graph hasn't got it.</returns>
    internal int SlotOf(int old)
    {
        int slot = _cameFrom.AsSpan().IndexOf(old);
        return slot >= 0 ? slot : Order[^1];
    }

    /// <summary>Gets whether nothing runs in a slot. Owner thread, before the mixer has the graph.</summary>
    /// <param name="bus">The bus's slot.</param>
    /// <param name="slot">The effect's slot, from 0 to 3.</param>
    internal bool IsEmpty(int bus, int slot) => EffectsOf(bus)[slot] is null;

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

            // A ramp lasts this one block, whether or not the bus sounds in it.
            (GainRamp left, GainRamp right) = (bus.Left, bus.Right);
            bus.Left.Advance(Mixer.BlockFrames);
            bus.Right.Advance(Mixer.BlockFrames);
            if (!bus.HasSound)
            {
                continue;
            }

            bus.HasSound = false;

            // Left out rather than added at a gain of 0, which NaN and infinity get through. What it had in the block before
            // decides: a bus that ramps down to silence is still heard.
            if (bus.IsSilent && left.Current == 0f && right.Current == 0f)
            {
                continue;
            }

            ReadOnlySpan<float> samples = SamplesOf(slot);
            Span<float> fed = bus.Parent < 0 ? output : Open(bus.Parent);
            for (int i = 0; i < Mixer.BlockFrames; i++)
            {
                fed[i * 2] += samples[i * 2] * left.At(i);
                fed[(i * 2) + 1] += samples[(i * 2) + 1] * right.At(i);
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

    private void AddEffects(ReadOnlySpan<ResolvedBus> buses, Func<AudioBusSetup, int, BusEffect?> effects)
    {
        for (int slot = 0; slot < _count; slot++)
        {
            IReadOnlyList<AudioEffectSettings> settings = buses[slot].Bus.Effects;
            for (int i = 0; i < settings.Count; i++)
            {
                bool isKept = _kept[(slot * AudioMixerSetup.MaxEffects) + i].Kind != AudioEffectKind.None;
                if (!isKept && effects(buses[slot].Bus, i) is { } effect)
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

        for (int i = 0; i < _count; i++)
        {
            ref MixBus bus = ref Buses[i];
            bus.IsSilent |= any && !audible[i];
            if (bus.IsSilent)
            {
                (bus.Left, bus.Right) = (new(0f), new(0f));
            }
        }
    }

    private Span<BusEffect?> EffectsOf(int slot) => _effects.AsSpan(slot * AudioMixerSetup.MaxEffects, AudioMixerSetup.MaxEffects);

    private Span<float> SamplesOf(int slot) => Samples.Slice(slot * Mixer.BlockSamples, Mixer.BlockSamples);
}
