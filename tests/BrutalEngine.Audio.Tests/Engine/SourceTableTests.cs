using System;
using System.Linq;
using BrutalEngine.Audio.Internal;
using BrutalEngine.Audio.Streaming;
using BrutalEngine.Audio.Tests.Streaming;
using BrutalEngine.Audio.Threading;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
using BrutalEngine.Core.Memory;
using Xunit;

namespace BrutalEngine.Audio.Tests.Engine;

public sealed class SourceTableTests : IDisposable
{
    private readonly TrackingAllocator _memory = new(new HeapAllocator(), nameof(SourceTableTests));
    private readonly AudioClip _clip;
    private readonly Logger _logger = new(new LoggerOptions { Sinks = [] });
    private readonly StreamWorker _streams;

    public SourceTableTests()
    {
        _clip = AudioClip.Create([0f, 0f], new AudioFormat(48_000, 1), _memory);
        _streams = new StreamWorker(2, new ManagedRing<StreamEventEntry>(2), _logger.CreateCategory("Audio"), static _ => { });
    }

    public void Dispose()
    {
        _streams.Dispose();
        _logger.Dispose();
        _clip.Dispose();
        _memory.ThrowIfLeaks();
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(24)]
    public void Add_FillsEachPlaceOnce(int places)
    {
        using SourceTable table = new(places, _streams);
        Assert.Equal(places, table.Places);

        int[] taken = new int[places];
        for (int i = 0; i < places; i++)
        {
            Assert.True(table.HasFreePlace);
            taken[i] = Add(table, i);
        }

        Assert.False(table.HasFreePlace);
        Assert.Equal(Enumerable.Range(0, places), taken.Order());
        for (int i = 0; i < places; i++)
        {
            VoiceSource source = table[taken[i]];
            Assert.Same(_clip, source.Clip);
            Assert.Equal((i, i + 1, i + 2), (source.StartFrame, source.LoopStartFrame, source.Loops));
            Assert.Equal(new Handle((uint)i, 7), source.Voice);
            Assert.False(source.IsDone);
        }

        Assert.Equal(places, EngineRig.VoiceReferences(_clip));
    }

    [Fact]
    public void CollectDone_FreesDonePlacesOnly()
    {
        using SourceTable table = new(4, _streams);
        int[] taken = [Add(table, 0), Add(table, 1), Add(table, 2), Add(table, 3)];

        // The marks alone change nothing: the owner thread hasn't seen them.
        table.Finish(taken[0]);
        table.Finish(taken[3]);
        Assert.False(table.HasFreePlace);
        Assert.Equal(4, EngineRig.VoiceReferences(_clip));

        // The second call finds nothing to do.
        table.CollectDone();
        table.CollectDone();

        Assert.Equal(2, EngineRig.VoiceReferences(_clip));
        Assert.Equal(1, table[taken[1]].StartFrame);
        Assert.Equal(2, table[taken[2]].StartFrame);

        // The two places are the only free ones, and a new source isn't done because the last one was.
        int[] next = [Add(table, 4), Add(table, 5)];
        Assert.Equal([taken[0], taken[3]], next.Order());
        Assert.False(table.HasFreePlace);
        table.CollectDone();
        Assert.Equal(4, EngineRig.VoiceReferences(_clip));
        Assert.Equal(4, table[next[0]].StartFrame);
    }

    [Fact]
    public void Dispose_ReleasesEveryReferenceOnce()
    {
        // One place is taken, one is done, one is free again and one was never used.
        SourceTable table = new(4, _streams);
        int freed = Add(table, 0);
        table.Finish(freed);
        table.CollectDone();
        int[] taken = [Add(table, 1), Add(table, 2)];
        table.Finish(taken[1]);
        _clip.Dispose();
        Assert.Equal(2, EngineRig.VoiceReferences(_clip));

        table.Dispose();
        table.Dispose();

        Assert.Equal(0, EngineRig.VoiceReferences(_clip));
        Assert.Equal(0, _memory.LiveAllocationCount);
    }

    [Fact]
    public void StreamPlace_IsFreeOnceItsSourceIsGone()
    {
        using SourceTable table = new(3, _streams);
        ScriptedSource[] sources = [new("a", null, 10), new("b", null, 10)];
        int[] places = [AddStream(0), AddStream(1)];
        Assert.Equal(-1, table.FindStreamSlot());

        // The audio side is done with the second one. Its source is let go of, and nothing is freed before that is gone.
        table.Finish(places[1]);
        table.CollectDone();
        table.CollectDone();
        Assert.Equal((-1, 3), (table.FindStreamSlot(), _memory.LiveAllocationCount));
        Assert.NotEqual(places[1], Add(table, 7));
        Assert.False(table.HasFreePlace);

        _streams.RunOnce();
        Assert.Equal((0, 1), (sources[0].Disposals, sources[1].Disposals));
        Assert.Equal((-1, 3), (table.FindStreamSlot(), _memory.LiveAllocationCount));
        table.CollectDone();

        Assert.Equal((1, 2), (table.FindStreamSlot(), _memory.LiveAllocationCount));
        Assert.Equal(places[1], Add(table, 8));

        // Disposed with a stream that is still in use, whose worker comes first.
        _streams.Dispose();
        table.Dispose();
        Assert.Equal((1, 1), (sources[0].Disposals, _memory.LiveAllocationCount));

        int AddStream(int slot)
        {
            Assert.Equal(slot, table.FindStreamSlot());
            StreamRing ring = new(_memory);
            _streams.Add(slot, new AudioVoice(new Handle((uint)slot, 7)), _streams.Prepare(sources[slot], default, ring));
            return table.Add(new VoiceSource { Voice = new Handle((uint)slot, 7), Ring = ring, StreamSlot = slot });
        }
    }

    [Fact]
    public void StreamSlots_GoUpToTheMostStreams()
    {
        // 64 is the highest MaxStreams.
        using StreamWorker streams = new(64, new ManagedRing<StreamEventEntry>(2), _logger.CreateCategory("Audio"), static _ => { });
        using SourceTable table = new(64, streams);
        int[] places = new int[64];
        for (int slot = 0; slot < places.Length; slot++)
        {
            Assert.Equal(slot, table.FindStreamSlot());
            StreamRing ring = new(_memory);
            streams.Add(slot, default, streams.Prepare(new ScriptedSource("a", null, 0), default, ring));
            places[slot] = table.Add(new VoiceSource { Ring = ring, StreamSlot = slot });
        }

        Assert.Equal(-1, table.FindStreamSlot());

        table.Finish(places[40]);
        table.CollectDone();
        streams.RunOnce();
        table.CollectDone();

        Assert.Equal(40, table.FindStreamSlot());
        streams.Dispose();
    }

    [Fact]
    public void PlacesInUse_DoNotAllocate()
    {
        using SourceTable table = new(8, _streams);

        // Warm up the exact calls first, so first-use runtime work isn't counted.
        int rounds = Fill(table);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1_000; i++)
        {
            rounds += Fill(table);
        }

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(0, allocated);
        Assert.Equal(8 * 1_001, rounds);
        Assert.Equal(0, EngineRig.VoiceReferences(_clip));

        int Fill(SourceTable table)
        {
            int added = 0;
            while (table.HasFreePlace)
            {
                table.Finish(Add(table, added++));
            }

            table.CollectDone();
            return added;
        }
    }

    // Takes the reference first, as Play does.
    private int Add(SourceTable table, int number)
    {
        _clip.AddVoiceReference();
        return table.Add(new VoiceSource
        {
            Voice = new Handle((uint)number, 7),
            Clip = _clip,
            StartFrame = number,
            LoopStartFrame = number + 1,
            Loops = number + 2,
        });
    }
}
