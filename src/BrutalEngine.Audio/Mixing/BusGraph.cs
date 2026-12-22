using System;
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
/// (<see cref="MixInto"/>). A bus that nothing was added to is left out of that block.
/// </para>
/// <para>
/// While any bus is soloed, a bus is audible only if it is soloed itself, or is on the way from a soloed one to
/// <c>master</c>, or has a soloed one on its own way there. A muted bus is silent whatever is soloed.
/// </para>
/// <para>
/// Threading: the owner thread makes the graph and disposes it once the mixer can't use it any more. Everything else runs
/// on the audio thread.
/// </para>
/// <para>
/// Memory: one 64-byte aligned block from the allocator: a block of samples and a <see cref="MixBus"/> per bus, and the
/// order. Only the constructor allocates.
/// </para>
/// </remarks>
internal sealed unsafe class BusGraph : IDisposable
{
    private const nuint BlockAlignment = 64;

    private readonly INativeAllocator _allocator;
    private readonly int _count;
    private float* _memory;

    /// <summary>Makes the graph of a checked setup.</summary>
    /// <param name="buses">The buses, at most 64. A bus's index is its slot.</param>
    /// <param name="allocator">Where the memory comes from; it must outlive the graph.</param>
    /// <exception cref="OutOfMemoryException">The allocator failed.</exception>
    internal BusGraph(ReadOnlySpan<ResolvedBus> buses, INativeAllocator allocator)
    {
        _allocator = allocator;
        _count = buses.Length;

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

    /// <summary>Ends the block: adds every bus to the one it feeds, and <c>master</c> to the output, at its volume and balance.</summary>
    /// <param name="output"><see cref="Mixer.BlockFrames"/> stereo frames.</param>
    internal void MixInto(Span<float> output)
    {
        foreach (int slot in Order)
        {
            ref MixBus bus = ref Buses[slot];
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

    /// <summary>Frees the graph's memory. The mixer must not use it any more.</summary>
    public void Dispose()
    {
        // Sound: the memory came from this allocator; Free ignores the null left by an earlier Dispose.
        _allocator.Free(_memory);
        _memory = null;
    }

    private void Solo(ReadOnlySpan<ResolvedBus> buses)
    {
        Span<bool> audible = stackalloc bool[_count];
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

    private Span<float> SamplesOf(int slot) => Samples.Slice(slot * Mixer.BlockSamples, Mixer.BlockSamples);
}
